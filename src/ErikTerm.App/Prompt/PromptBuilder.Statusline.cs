using System.Globalization;
using ErikTerm.App.Ipc;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Prompt;

/// <summary>The agent status line.</summary>
internal sealed partial class PromptBuilder
{
    /// <summary>What the status line's segments are drawn from.</summary>
    private sealed record StatusContext(UsageInfo U, AgentUsage Usage, Folder Folder, StatuslineSettings S, DateTimeOffset Now);

    /// <summary>
    /// The agent status line. Without a [statusline] table, or with <c>compact</c>, the plain line erikterm always drew
    /// ("Opus 5.5 · $0.42 · 38% ctx"); else the segments in the preset (by default where the agent works as blocks and the
    /// weekly limit as text), the plain line again when none has anything to show. <paramref name="pathVar"/>: the agent's
    /// PATH (for node). <paramref name="palette"/>: the colours the pane shows, for soft blocks; null (outside erikterm)
    /// draws solid ones. <paramref name="width"/>: the columns there are, a segment that doesn't fit starts a new row; 0
    /// for one row.
    /// </summary>
    public string Statusline(UsageInfo u, StatuslineSettings s, string? pathVar, DateTimeOffset? now = null, Palette? palette = null, int width = 0)
    {
        var usage = new AgentUsage(u.Model, u.CostUsd, u.ContextPercent, u.ContextTokens, u.ContextSize, u.SessionId, u.AiCredits, u.CostEstimated == true);
        if (!s.Configured || s.Preset == PromptPreset.Compact) return usage.Line();
        var at = now ?? DateTimeOffset.Now;
        var c = new StatusContext(u, usage, new Folder(this, u.Cwd ?? "", pathVar, at.UtcDateTime, ShowsLines(s.Segments)), s, at);
        var segments = Collect(s.Segments, s.Spec, (name, spec, style) => StatusSegment(name, spec, style, c), s.Preset, statusline: true);
        if (segments.Count == 0) return usage.Line();
        var look = new PromptLook(s.Preset == PromptPreset.Full ? PromptPreset.Powerline : s.Preset, s.Caps, s.NerdGlyphs,
            Soft: s.Fill == BlockFill.Soft && palette is not null, Tints: palette is not null);
        var line = new AnsiLine(PromptShell.None) { TintColor = palette is null ? null : tint => palette.ResolveBackground(AnsiLine.TermTint(tint)) };
        foreach (var row in StatusRows(segments, look, width))
        {
            if (line.Width > 0) line.NewLine();
            PromptRender.Segments(line, row, look);
        }
        return line.ToString();
    }

    /// <summary>The segments in rows of at most <paramref name="width"/> columns; one that is wider by itself has a row of its own. One row when the width isn't known (0).</summary>
    private static List<List<Segment>> StatusRows(List<Segment> segments, PromptLook look, int width)
    {
        if (width <= 0) return [segments];
        var rows = new List<List<Segment>> { new() };
        foreach (var s in segments)
        {
            var row = rows[^1];
            row.Add(s);
            if (row.Count == 1 || PromptRender.Measure(row, look) <= width) continue;
            row.RemoveAt(row.Count - 1);
            rows.Add([s]);
        }
        return rows;
    }

    private Segment? StatusSegment(string name, SegmentSpec spec, SegmentStyle style, StatusContext c) => name switch
    {
        "model" => Model(c.U),
        "context" => Context(c.Usage, c.S.NerdGlyphs),
        "cost" => Cost(c.U, c.Usage),
        "cache" => Cache(c.U, c.S.NerdGlyphs, c.Now),
        "weekly" => Weekly(c.U, style, c.S.NerdGlyphs, c.Now),
        "limits" => Limits(c.U),
        _ => FolderSegment(name, spec, c.Folder, c.S.NerdGlyphs, 0, c.S.Preset),
    };

    /// <summary>"Opus 5.5 · medium": the model and the reasoning effort when the agent reports one.</summary>
    private static Segment? Model(UsageInfo u)
    {
        if (string.IsNullOrWhiteSpace(u.Model)) return null;
        string effort = string.IsNullOrWhiteSpace(u.Effort) ? "" : " · " + u.Effort;
        return Segment.Of("model", PromptRender.BrightWhite, true, u.Model + effort);
    }

    /// <summary>"210K/1M", a bar of <see cref="PromptRender.BarCells"/> cells and "53%", the bar and share in the level's colour.</summary>
    private static Segment? Context(AgentUsage usage, bool nerd)
    {
        if (usage.ContextFraction is not { } fraction) return null;
        int level = PromptRender.Level(fraction);
        string percent = Percent(fraction * 100);
        var runs = new List<SegmentRun>(3);
        string tokens = usage.ContextTokens is { } t && usage.ContextWindow is { } size ? Tokens(t) + "/" + Tokens(size) + " " : "";
        runs.Add(new SegmentRun((nerd ? "\uF27B " : "") + tokens));
        runs.Add(new SegmentRun("", level, Bar: fraction));
        runs.Add(new SegmentRun(" " + percent, level));
        return new Segment("context", PromptRender.BrightWhite, true, runs);
    }

    /// <summary>"62K", "1M", "1.5M", "900".</summary>
    internal static string Tokens(long n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (n / 1000).ToString(CultureInfo.InvariantCulture) + "K",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>"$3.90", Copilot's "~$0.42 · 42 credits".</summary>
    private static Segment? Cost(UsageInfo u, AgentUsage usage)
    {
        string? amount = usage.Amount();
        string? credits = AgentUsage.Credits(u.AiCredits);
        if (amount is null && credits is null) return null;
        return Segment.Of("cost", PromptRender.Yellow, true, amount is not null && credits is not null ? amount + " · " + credits : amount ?? credits!);
    }

    /// <summary>
    /// The prompt cache: "59m/1h · 99% hit", the time it has left of its lifetime and the share of the last answer's input
    /// read from it. Parts that aren't known are left out; red once it has expired.
    /// </summary>
    private static Segment? Cache(UsageInfo u, bool nerd, DateTimeOffset now)
    {
        var parts = new List<string>(2);
        bool expired = false;
        if (u.CacheTtlSeconds is { } ttl and > 0 && u.CacheAt is { } last and > 0)
        {
            long left = Math.Max(0, ttl - (now.ToUnixTimeSeconds() - last));
            expired = left == 0;
            parts.Add(Minutes(left) + "/" + Minutes(ttl));
        }
        if (u.CacheHitPercent is { } hit) parts.Add(Percent(hit) + " hit");
        if (parts.Count == 0) return null;
        return Segment.Of("cache", expired ? PromptRender.Red : PromptRender.Green, true, (nerd ? "\uF1C0 " : "cache ") + string.Join(" · ", parts));
    }

    /// <summary>"59m", "1h", "1h 5m", "0m".</summary>
    internal static string Minutes(long seconds)
    {
        long m = (seconds + 59) / 60;
        if (m < 60) return m.ToString(CultureInfo.InvariantCulture) + "m";
        return m % 60 == 0 ? (m / 60).ToString(CultureInfo.InvariantCulture) + "h" : $"{m / 60}h {m % 60}m";
    }

    /// <summary>
    /// The seven-day limit: "7d 55% · resets Fri" as text (dim), "56%" in a pill or block (in its level's colour). Not there
    /// for agents that don't report it (GitHub Copilot CLI).
    /// </summary>
    private static Segment? Weekly(UsageInfo u, SegmentStyle style, bool nerd, DateTimeOffset now)
    {
        if (u.Limits?.FirstOrDefault(l => l.Kind == "seven_day") is not { } week) return null;
        string percent = Percent(week.UsedPercent);
        string icon = nerd ? "\uF073 " : "";
        if (style != SegmentStyle.Plain) return Segment.Of("weekly", PromptRender.Level(week.UsedPercent / 100), true, icon + percent);
        string text = icon + "7d " + percent + (week.ResetsAt > 0 ? " · resets " + Resets(DateTimeOffset.FromUnixTimeSeconds(week.ResetsAt), now) : "");
        return Segment.Of("weekly", PromptRender.Gray, true, text);
    }

    /// <summary>"14:00" within a day, else the weekday ("Fri"), in local time.</summary>
    internal static string Resets(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        return at - now < TimeSpan.FromHours(24)
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("ddd", CultureInfo.InvariantCulture);
    }

    /// <summary>"55%": a share, rounded, from 0 to 100.</summary>
    internal static string Percent(double value) => Math.Round(Math.Clamp(value, 0, 100)).ToString("0", CultureInfo.InvariantCulture) + "%";

    /// <summary>"5h 42% · 7d 55%" from the agent's usage windows.</summary>
    private static Segment? Limits(UsageInfo u)
    {
        if (u.Limits is not { Count: > 0 } limits) return null;
        var parts = limits.Select(l => (l.Kind switch { "five_hour" => "5h", "seven_day" => "7d", _ => l.Period ?? "limit" })
            + " " + Percent(l.UsedPercent));
        return Segment.Of("limits", PromptRender.Yellow, true, string.Join(" · ", parts));
    }
}
