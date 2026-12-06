using ErikTerm.App.Agents;
using ErikTerm.App.Session;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.App.Panes;

/// <summary>
/// A pane's coding-agent bookkeeping (main thread only): which agent runs there, the state tracker, what the
/// last poll saw, usage from the status line bridge, and the badge animations. Ephemeral, except <see cref="SavedAgent"/>.
/// </summary>
internal sealed class AgentPane
{
    public AgentDefinition? Definition;
    public readonly AgentStatusTracker Tracker = new();
    public AgentUsage? Usage;
    /// <summary>The [[automation]] this pane's run is: its notifications come from the run (Automations/AutomationRunner.cs), not the transitions.</summary>
    public string? Automation;
    public string? UsageCwd;
    /// <summary>The agent the restored session had here, until it is resumed or the offer is dismissed (Agents/WindowAgentResume.cs).</summary>
    public SessionAgent? SavedAgent;

    /// <summary>The foreground process itself is the agent (not only its OSC 7501 records, which also arrive through ssh).</summary>
    public bool AgentInFront;

    // The session the agent has open, found on disk when the status line doesn't say (Agents/AgentSessionTracker.cs).
    public string? FoundSessionId;
    /// <summary>The process <see cref="FoundSessionId"/> and the running lookup are about.</summary>
    public int SessionPid;
    public long SessionCheckAt, SessionCheckedAt;
    public Task<string?>? SessionLookup;

    /// <summary>The agent's session id: the status line's, else the one found on disk for the process in front; null when unknown.</summary>
    public string? SessionId => Usage?.SessionId ?? (SessionPid == Pgid ? FoundSessionId : null);

    // Process identification: re-read /proc only when the foreground process group changes.
    public int Pgid = -2;
    public long IdentifiedAt;

    // What the last poll consumed.
    public long ContentVersion = -1;
    public int SignalVersion = -1;
    public string? Title;
    public AgentState TitleState;
    public AgentReport Heuristic;
    public int Cols, Rows;

    public long LastOutputAt, LastInputAt;
    public int BellCount = -1;

    /// <summary>
    /// When an upgrade restart handed the pane over (Upgrade/); long.MinValue otherwise. For <see cref="HandoverQuietMs"/>
    /// after that, status changes are shown but not notified: the old process already told you, and the replayed
    /// screen looks like fresh output to the tracker.
    /// </summary>
    public long HandedOverAt = long.MinValue;
    public const int HandoverQuietMs = 5000;
    public bool InHandoverQuiet(long now) => HandedOverAt != long.MinValue && now - HandedOverAt < HandoverQuietMs;

    // The prompt last answered from the overview, and the state it was answered in: not offered twice.
    public string? AnsweredPrompt;
    public long AnsweredSince;

    /// <summary>Snapshots of the working tree at each turn's start (Agents/WindowAgentTurns.cs).</summary>
    public readonly AgentTurns Turns = new();

    // Corner box, faded with the state, and the waiting glow.
    public Tween Pill = new(0);
    /// <summary>Where the corner box was last drawn (empty while hidden): a click there folds or unfolds it.</summary>
    public RectF BoxRect;
    /// <summary>This pane's box was expanded (true) or collapsed (false) by hand; null follows agent_status_box.</summary>
    public bool? BoxExpanded;
    /// <summary>The waiting glow and the box's red: their fade in and out, and what was last drawn (Ui/AgentGlow.cs).</summary>
    public ErikTerm.App.Ui.GlowState Glow;

    // Cached strings for drawing (rebuilt when the state or usage changes, never per frame).
    public string PillText = "", UsageText = "";
    /// <summary><see cref="PillText"/> in two parts, "Claude · " and "needs permission": the box colours the state.</summary>
    public string PillLead = "", PillStateText = "";
    /// <summary>The box's texts: "$1,732" (or "~$0.42", "12 req"), "46% ctx", and what the agent is doing; "" when unknown.</summary>
    public string AmountText = "", ContextText = "", DoingText = "";
    public AgentState PillState;
    public string? PillKind;
    public AgentUsage? PillUsage;
    private string? _pillMessage, _pillTitle;

    /// <summary>The longest <see cref="DoingText"/>, in characters: the box stays a corner, not a banner.</summary>
    public const int DoingMaxChars = 48;

    public AgentState State => Tracker.State;
    public bool Active => Definition is not null || Tracker.State != AgentState.None;
    public string Name => Definition?.Name ?? "Agent";

    /// <summary>Texts for the pill and the box: "Claude · waiting" (or "· needs permission"), rebuilt only on change.</summary>
    public void RefreshText()
    {
        var s = Tracker.State;
        if (s == PillState && Tracker.Kind == PillKind && ReferenceEquals(Usage, PillUsage) && ReferenceEquals(Tracker.Message, _pillMessage)
            && ReferenceEquals(Title, _pillTitle) && PillText.Length > 0) return;
        PillState = s;
        PillKind = Tracker.Kind;
        PillUsage = Usage;
        _pillMessage = Tracker.Message;
        _pillTitle = Title;
        PillLead = $"{Name} · ";
        PillStateText = AgentStateText.Describe(s, Tracker.Kind);
        PillText = PillLead + PillStateText;
        AmountText = Usage?.Amount() ?? "";
        ContextText = Usage is null ? "" : AgentUsage.Context(Usage.ContextPercent ?? Usage.ContextFraction * 100) ?? "";
        UsageText = AmountText.Length > 0 && ContextText.Length > 0 ? $"{AmountText} · {ContextText}" : AmountText + ContextText;
        DoingText = Shorten(Tracker.Message ?? (Definition is { } def ? TitleTask(Title, def) : null), DoingMaxChars);
    }

    /// <summary>
    /// The task an agent put in the terminal title, without its state glyph: "✳ Fix the parser" → "Fix the parser". Null
    /// when the title holds none (empty, "erikterm", or only the agent's own name or command).
    /// </summary>
    public static string? TitleTask(string? title, AgentDefinition def)
    {
        if (title is null or "" or "erikterm") return null;
        var t = title.AsSpan();
        if (AgentTitle.Parse(title) != AgentState.None) t = t[1..].TrimStart();
        if (t.IsEmpty || t.Equals(def.Name, StringComparison.OrdinalIgnoreCase) || t.Equals(def.Commands[0], StringComparison.Ordinal)) return null;
        return t.ToString();
    }

    /// <summary>One line of at most <paramref name="max"/> characters, cut with "…"; "" for null or blank.</summary>
    public static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= max ? line : string.Concat(line.AsSpan(0, max - 1).TrimEnd(), "…");
    }
}
