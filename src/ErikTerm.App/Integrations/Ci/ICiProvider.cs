using System.Globalization;

namespace ErikTerm.App.Integrations.Ci;

/// <summary>Runs a command line (<see cref="ToolRunner.Run"/>; tests hand in recorded answers).</summary>
internal delegate ToolResult CiRun(IReadOnlyList<string> argv, string? cwd, int timeoutMs);

/// <summary>What a fetch is about: the work tree, its branch and remote, and the pull request when its number is known.</summary>
internal readonly record struct CiQuery(string Root, string Branch, CiRemote Remote, int Pr = 0);

/// <summary>A fetch's answer (null unless <see cref="Outcome"/> is Ok) and how it went.</summary>
internal readonly record struct CiResult<T>(T? Value, CiOutcome Outcome) where T : class
{
    public static CiResult<T> Of(T value) => new(value, CiOutcome.Ok);
    public static CiResult<T> Not(CiOutcome outcome) => new(null, outcome);
}

/// <summary>
/// One CI host behind a command-line tool the user signed in to (gh, az): erikterm never reads a token, it only runs the
/// tool. Everything runs on a background thread, through <see cref="CiRun"/>.
/// </summary>
internal interface ICiProvider
{
    CiHost Host { get; }

    /// <summary>The tool it runs: "gh" or "az".</summary>
    string Tool { get; }

    /// <summary>What to run to sign in, for the one-time hint: "gh auth login", "az login".</summary>
    string LoginHint { get; }

    /// <summary>How the host writes a PR's number: "#44" on GitHub, "!128" on Azure DevOps.</summary>
    string PrPrefix { get; }

    /// <summary>The pull request <see cref="CiQuery.Pr"/> by number (any state), else the branch's open one, with its checks.</summary>
    CiResult<CiPr> PullRequest(in CiQuery q);

    /// <summary>
    /// A build of <paramref name="baseBranch"/>: the run(s) for <paramref name="mergeCommit"/> when given (NotFound while
    /// there are none), else its latest. <paramref name="detailed"/>: with each run's jobs or stages, else the runs as rows.
    /// </summary>
    CiResult<CiBuild> BaseBuild(in CiQuery q, string baseBranch, string? mergeCommit, bool detailed);

    /// <summary>A command that prints a row's log in a split (failed steps only when it failed), or null: the browser.</summary>
    string[]? LogCommand(CiRow row);

    /// <summary>
    /// The failed <paramref name="rows"/>' log tails, for the agent (<see cref="CiFailures"/>); a row whose log can't be
    /// read comes back as its name and link, with a note saying why.
    /// </summary>
    CiFailureLogs FailureLogs(in CiQuery q, IReadOnlyList<CiRow> rows);

    /// <summary>
    /// How a watched PR will merge, from pr_merge_method (GitHub's <c>auto</c> asks gh which methods the repository
    /// allows). Null with <paramref name="error"/> when it can't.
    /// </summary>
    CiMergeHow? MergeHow(in CiQuery q, ErikTerm.Config.PrMergeMethod setting, out string? error);

    /// <summary>
    /// The command that merges PR <paramref name="pr"/>; <paramref name="head"/>: only while that commit is its head
    /// (GitHub checks this itself; for Azure DevOps the watch compares it with the PR it just fetched).
    /// </summary>
    string[] MergeArgv(in CiQuery q, int pr, CiMergeHow how, string? head);

    /// <summary>Runs <paramref name="argv"/> (from <see cref="MergeArgv"/>): null when it merged, else why not, in a line.</summary>
    string? Merge(in CiQuery q, string[] argv);
}

/// <summary>How a watched PR merges: the host's default (Azure DevOps), squashed, with a merge commit, or rebased.</summary>
internal enum CiMergeHow : byte { Default, Squash, Merge, Rebase }

/// <summary>Reading the tools' errors and dates, for both providers.</summary>
internal static class CiText
{
    /// <summary>How long a merge may take (az completes a PR slowly).</summary>
    public const int MergeTimeoutMs = 90_000;

    /// <summary>A merge command's answer: null when it worked, else its first error line (or why it didn't run).</summary>
    public static string? MergeError(in ToolResult r)
    {
        if (r.Ok) return null;
        if (r.TimedOut) return "it didn't answer in time";
        if (r.StartError is { } start) return start;
        string line = r.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => !l.StartsWith("WARNING", StringComparison.Ordinal)) ?? "";
        if (line.Length == 0) return "it failed";
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    /// <summary>Why a command failed, from its error output: signed out, offline, rate limited, else just failed.</summary>
    public static CiOutcome Classify(in ToolResult r)
    {
        if (r.TimedOut) return CiOutcome.TimedOut;
        if (r.StartError is not null) return CiOutcome.Failed;
        string e = r.Stderr;
        if (HasAny(e, NoExtensionText)) return CiOutcome.NoExtension;
        if (HasAny(e, RateLimitText)) return CiOutcome.RateLimited;
        if (HasAny(e, SignedOutText)) return CiOutcome.SignedOut;
        return HasAny(e, OfflineText) ? CiOutcome.Offline : CiOutcome.Failed;
    }

    private static readonly string[] NoExtensionText = ["misspelled or not recognized", "not in the 'az' command group"];
    private static readonly string[] RateLimitText = ["rate limit", "HTTP 429", "secondary rate"];
    private static readonly string[] SignedOutText =
        ["gh auth login", "not logged in", "az login", "HTTP 401", "TF400813", "need to run the login command", "authentication required", "Bad credentials"];
    private static readonly string[] OfflineText =
    [
        "could not resolve host", "no such host", "network is unreachable", "connection refused", "Failed to establish a new connection",
        "Max retries exceeded", "Name or service not known", "dial tcp", "i/o timeout", "Temporary failure in name resolution",
    ];

    private static bool HasAny(string s, string[] phrases) => phrases.Any(p => s.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>An ISO 8601 time (gh: "2026-12-06T09:14:03Z"; az: "2026-12-06T09:14:03.512345+00:00"), or null.</summary>
    public static DateTimeOffset? Time(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)) return null;
        return t.Year < 2000 ? null : t; // GitHub's "0001-01-01T00:00:00Z" for a job that never started
    }

    /// <summary>A git commit id: 7 to 64 hex digits (safe to pass to git as an argument).</summary>
    public static bool IsCommit(string? s) => s is { Length: >= 7 and <= 64 } && s.All(char.IsAsciiHexDigit);

    /// <summary>"refs/heads/main" → "main"; anything else as it is.</summary>
    public static string ShortRef(string? r)
    {
        if (r is null) return "";
        return r.StartsWith("refs/heads/", StringComparison.Ordinal) ? r["refs/heads/".Length..] : r;
    }

    /// <summary>A branch name that is safe to hand to a tool as an argument's value.</summary>
    public static bool IsBranch(string? b) => b is { Length: > 0 and <= 255 } && !b.StartsWith('-') && !b.AsSpan().ContainsAny("\0\n\r\t ~^:?*[\\");
}
