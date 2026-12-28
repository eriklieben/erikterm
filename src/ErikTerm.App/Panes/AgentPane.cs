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
    /// <summary>The scheduled run this pane was opened for, for as long as the pane lives (null: none); see Automations/AutomationOrigin.cs.</summary>
    public Automations.AutomationOrigin? AutomatedBy;
    public string? UsageCwd;
    /// <summary>The agent the restored session had here, until it is resumed or the offer is dismissed (Agents/WindowAgentResume.cs).</summary>
    public SessionAgent? SavedAgent;

    /// <summary>The foreground process itself is the agent (not only its OSC 7501 records, which also arrive through ssh).</summary>
    public bool AgentInFront;

    /// <summary>Which start of an agent this is (Agents/AgentOffers.cs, OfferTurns), and of which agent (its id).</summary>
    public int Run;
    public string? RunOf;

    // The session the agent has open, found on disk when the status line doesn't say (Agents/AgentSessionTracker.cs).
    public string? FoundSessionId;
    /// <summary>The process <see cref="FoundSessionId"/> and the running lookup are about.</summary>
    public int SessionPid;
    public long SessionCheckAt, SessionCheckedAt;
    public Task<string?>? SessionLookup;

    /// <summary>The agent's session id: the status line's, else the one found on disk for the process in front; null when unknown.</summary>
    public string? SessionId => Usage?.SessionId ?? (SessionPid == Pgid ? FoundSessionId : null);

    // The session's use per model, read from the agent's files (Agents/AgentModelTracker.cs).
    public ModelUsageSnapshot? Models;
    /// <summary>The session <see cref="Models"/> and the running read are about.</summary>
    public string? ModelSession;
    public long ModelCheckAt, ModelCheckedAt;
    public Task<ModelUsageSnapshot?>? ModelRead;
    /// <summary>The expanded box shows every model, not just the first few (a click on "+2 more"); where that line is drawn.</summary>
    public bool ModelsUnfolded;
    public RectF ModelMoreRect;
    /// <summary>What each model cost (<see cref="ModelCosts.Of"/>) and the expanded box's lines for them; rebuilt by <see cref="RefreshModelText"/>.</summary>
    public List<ModelCost> ModelCostList = [];
    public BoxModelLine[] ModelLines = [];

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

    // The box's CI part (WindowFeatures/WindowCi.cs, Ui/CiBox.cs).
    /// <summary>The pull request and builds this pane's box shows, or null: set by WindowCi's scan.</summary>
    public ErikTerm.App.Integrations.Ci.CiTrack? Ci;
    /// <summary>A box with only the CI part (no agent) fades in and out with this.</summary>
    public Tween CiAppear = new(0);
    /// <summary>The expanded box's tab chosen by hand (0 the PR, 1 the base branch); null follows CiFollow.AutoTab.</summary>
    public int? CiTab;
    /// <summary>The selected row of the expanded box's tab, or -1.</summary>
    public int CiRow = -1;
    /// <summary>CI failures on their way to this pane's agent: the expanded box shows the question instead of its tab.</summary>
    public ErikTerm.App.Integrations.Ci.CiSend? CiSending;
    /// <summary>Bumped whenever <see cref="CiSending"/> changes, so the box rebuilds its lines.</summary>
    public int CiSendVersion;

    /// <summary>Starts, moves on or drops (null) the send of CI failures; the box redraws its lines.</summary>
    public void SetCiSending(ErikTerm.App.Integrations.Ci.CiSend? send)
    {
        CiSending = send;
        CiSendVersion++;
    }
    /// <summary>The expanded box has the keyboard: its keys go to the box until Esc (Agents/WindowAgents.cs).</summary>
    public bool BoxFocused;
    /// <summary>Where the expanded box's tabs and rows were last drawn, for clicks.</summary>
    public readonly ErikTerm.App.Ui.CiBoxHits CiHits = new();

    // Cached strings for drawing (rebuilt when the state or usage changes, never per frame).
    public string PillText = "", UsageText = "";
    /// <summary><see cref="PillText"/> in two parts, "Claude · " and "needs permission": the box colours the state.</summary>
    public string PillLead = "", PillStateText = "";
    /// <summary>The box's texts: "$1,732" (or "~$0.42"), "46% ctx", and what the agent is doing; "" when unknown.</summary>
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
    /// Rebuilds <see cref="ModelCostList"/> and <see cref="ModelLines"/> from the models and the status line's total (a
    /// Claude Code session's total is split over its models); when either changed, never per frame.
    /// </summary>
    public void RefreshModelText()
    {
        ModelCostList = Models is { } m && Definition?.Id is { } agent ? ModelCosts.Of(agent, m, Usage?.CostUsd) : [];
        ModelLines = Models is { } u ? AgentModelTracker.BoxLines(ModelCostList, u.Fusion, ModelCosts.Names(u), ModelsUnfolded) : [];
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
