using System.Text;
using System.Text.RegularExpressions;
using ErikTerm.Ui;

namespace ErikTerm.App.Integrations.Ci;

/// <summary>
/// A failed job's (or Azure DevOps task's) log tail, or just its name and link when there is no log to read
/// (<see cref="Lines"/> empty).
/// </summary>
internal sealed record CiJobLog(string Name, IReadOnlyList<string> Lines, string? Url = null);

/// <summary>The failed jobs' logs, and a note for the user and the agent when some couldn't be read.</summary>
internal sealed record CiFailureLogs(IReadOnlyList<CiJobLog> Jobs, string? Note = null)
{
    /// <summary>Every row as a name and a link, with <paramref name="note"/> saying why.</summary>
    public static CiFailureLogs LinksOnly(IEnumerable<CiRow> rows, string? note) => new([.. rows.Select(r => new CiJobLog(r.Name, [], r.Url))], note);
}

/// <summary>Where the send of a pane's CI failures is: reading the logs, or showing the message for a yes.</summary>
internal enum CiSendStage : byte { Reading, Confirm }

/// <summary>
/// The CI failures on their way to the pane's agent ("s" in the expanded box): the rows asked for, then the message
/// built from their logs. The expanded box shows it in place of the tab (Ui/CiBox.cs) until Enter sends it or Esc drops it.
/// </summary>
internal sealed class CiSend
{
    public required CiTrack Track;
    public required IReadOnlyList<CiRow> Rows;
    /// <summary>The box tab the rows are from: 0 the PR's checks, 1 the base branch's build.</summary>
    public int Tab;
    public CiSendStage Stage;
    public string Message = "";
    public int Lines;
    public string? Note;
}

/// <summary>
/// "Send CI failures to the agent", as pure functions: which rows go, reading gh's failed-step log, cutting the logs
/// to size, and the message the agent gets.
/// </summary>
internal static partial class CiFailures
{
    /// <summary>At most this many lines of one job's log go to the agent (its tail).</summary>
    public const int MaxJobLines = 150;
    /// <summary>At most this many log lines in all, shared between the jobs.</summary>
    public const int MaxTotalLines = 400;
    /// <summary>At most this many runs' (or Azure DevOps builds') logs are read for one send.</summary>
    public const int MaxRuns = 4;
    /// <summary>How long after a send the box keeps polling quickly for the agent's push.</summary>
    public const long AwaitPushMs = 20 * 60_000;

    /// <summary>
    /// The rows <c>s</c> sends on tab <paramref name="tab"/>: the selected row when it is a failed check (or job) of that
    /// tab, else every failed one there; empty when there is none (reviews and policies are never sent).
    /// </summary>
    public static List<CiRow> Rows(CiTrack t, int tab, CiRow? selected)
    {
        IReadOnlyList<CiRow> checks = tab == 1 ? t.Base?.Rows ?? [] : t.Pr?.Checks ?? [];
        if (selected is { Mark: CiMark.Fail } && checks.Contains(selected)) return [selected];
        return [.. checks.Where(r => r.Mark == CiMark.Fail)];
    }

    /// <summary>The tab worth sending from: the PR's while it has failed checks, else the base branch's failed build; -1 when neither.</summary>
    public static int FailedTab(CiTrack t)
    {
        if (!t.Shows) return -1;
        if (t.Phase == CiPhase.Open && Rows(t, 0, null).Count > 0) return 0;
        return t.Phase == CiPhase.MainFailed && Rows(t, 1, null).Count > 0 ? 1 : -1;
    }

    /// <summary>
    /// gh's <c>run view --log-failed</c>: "job⇥step⇥time text" lines, grouped by job in the order they come, each line
    /// cleaned (<see cref="Clean"/>), trailing blank lines dropped.
    /// </summary>
    public static List<CiJobLog> ParseGhLog(string text)
    {
        var order = new List<string>();
        var byJob = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? last = null;
        foreach (var raw in text.Split('\n'))
        {
            int t1 = raw.IndexOf('\t');
            if (t1 <= 0)
            {
                if (last is not null && raw.Length > 0) last.Add(Clean(raw));
                continue;
            }
            string job = raw[..t1];
            int t2 = raw.IndexOf('\t', t1 + 1);
            string rest = t2 < 0 ? raw[(t1 + 1)..] : raw[(t2 + 1)..];
            if (!byJob.TryGetValue(job, out last))
            {
                byJob[job] = last = [];
                order.Add(job);
            }
            last.Add(Clean(rest));
        }
        return [.. order.Select(j => new CiJobLog(j, TrimBlankEnd(byJob[j])))];
    }

    private static List<string> TrimBlankEnd(List<string> lines)
    {
        int n = lines.Count;
        while (n > 0 && lines[n - 1].Length == 0) n--;
        return n == lines.Count ? lines : lines.GetRange(0, n);
    }

    [GeneratedRegex(@"^\uFEFF?\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z ?", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)?|[@-Z\\-_])", RegexOptions.CultureInvariant)]
    private static partial Regex EscapeRegex();

    /// <summary>
    /// A log line as the agent should read it: no leading timestamp, no colour or other escape sequences, only what a
    /// carriage return left visible, no other control characters, no trailing spaces.
    /// </summary>
    public static string Clean(string line)
    {
        line = EscapeRegex().Replace(line.TrimEnd('\r'), "");
        int cr = line.LastIndexOf('\r');
        if (cr >= 0) line = line[(cr + 1)..];
        line = TimestampRegex().Replace(line, "");
        if (line.AsSpan().ContainsAnyInRange('\0', '\x1F')) line = string.Concat(line.Where(c => c == '\t' || !char.IsControl(c)));
        return line.TrimEnd();
    }

    /// <summary>
    /// How many lines of each job's log go: at most <paramref name="perJob"/> each and <paramref name="total"/> in all,
    /// shared fairly (a short log leaves its unused share to the longer ones).
    /// </summary>
    public static int[] Shares(IReadOnlyList<int> counts, int perJob = MaxJobLines, int total = MaxTotalLines)
    {
        int n = counts.Count;
        var share = new int[n];
        int left = total;
        var order = Enumerable.Range(0, n).OrderBy(i => counts[i]).ToList();
        for (int k = 0; k < n; k++)
        {
            int i = order[k];
            share[i] = Math.Max(0, Math.Min(Math.Min(counts[i], perJob), left / (n - k)));
            left -= share[i];
        }
        return share;
    }

    /// <summary>
    /// The message for the agent: what failed and where, "Fix it and push.", then each job's log tail in a fence (a job
    /// without a log: its link), and the note when some logs couldn't be read.
    /// </summary>
    public static string Message(CiTrack t, int tab, IReadOnlyList<CiRow> rows, CiFailureLogs logs)
    {
        var pr = t.Pr ?? new CiPr();
        string number = t.Provider.PrPrefix + pr.Number;
        string branch = pr.Head.Length > 0 ? pr.Head : t.Branch;
        string names = string.Join(", ", rows.Select(r => r.Name).Distinct());
        string baseName = pr.Base.Length > 0 ? pr.Base : "main";
        var sb = new StringBuilder();
        sb.Append(tab == 1
            ? $"The {baseName} build failed after PR {number} ({branch}) was merged: {names}. Fix it and push."
            : $"CI failed on PR {number} ({branch}): {names}. Fix it and push.");
        var shares = Shares([.. logs.Jobs.Select(j => j.Lines.Count)]);
        for (int i = 0; i < logs.Jobs.Count; i++)
        {
            var job = logs.Jobs[i];
            sb.Append("\n\n");
            if (shares[i] == 0)
            {
                sb.Append(job.Url is { } url ? $"{job.Name}: no log here, see {url}" : $"{job.Name}: no log here");
                continue;
            }
            var tail = job.Lines.Skip(job.Lines.Count - shares[i]).ToList();
            string fence = Fence(tail);
            sb.Append(shares[i] < job.Lines.Count ? $"{job.Name} (last {shares[i]} lines of the failed steps' log):" : $"{job.Name} (the failed steps' log):");
            sb.Append('\n').Append(fence).Append('\n');
            foreach (var line in tail) sb.Append(line).Append('\n');
            sb.Append(fence);
        }
        if (logs.Note is { } note) sb.Append("\n\n").Append(note);
        return sb.ToString();
    }

    /// <summary>A Markdown fence longer than any run of backticks in the lines (at least three).</summary>
    public static string Fence(IEnumerable<string> lines)
    {
        int longest = 0;
        foreach (var line in lines)
        {
            int run = 0;
            foreach (char c in line)
            {
                run = c == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
        }
        return new string('`', Math.Max(3, longest + 1));
    }

    /// <summary>The message's line count, for the confirmation.</summary>
    public static int LineCount(string message) => message.Length == 0 ? 0 : message.Count(c => c == '\n') + 1;

    /// <summary>"2 failed checks", "1 failed job": what is being sent, for the confirmation's title.</summary>
    public static string What(int tab, int rows) => Counted.Of(rows, tab == 1 ? "failed job" : "failed check");

    /// <summary>The first line of a tool's error output, trimmed, for a note (null when there is none).</summary>
    public static string? FirstLine(string stderr)
    {
        if (stderr.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is not { } l) return null;
        return l.Length > 160 ? l[..160] + "…" : l;
    }
}
