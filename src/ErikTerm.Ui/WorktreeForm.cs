namespace ErikTerm.Ui;

/// <summary>A text field: text, caret and the usual editing. <paramref name="multiline"/> keeps line breaks.</summary>
public sealed class TextInput(int maxChars, bool multiline = false)
{
    public string Text { get; private set; } = "";
    public int Caret { get; private set; }

    public void Set(string text)
    {
        Text = text.Length > maxChars ? text[..maxChars] : text;
        Caret = Text.Length;
    }

    /// <summary>Types or pastes <paramref name="text"/> at the caret; line breaks become spaces, other control characters go.</summary>
    public void Insert(string text)
    {
        var clean = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (multiline && c == '\n') clean.Append(c);
            else if (multiline && c == '\r') continue;
            else if (c is '\n' or '\r' or '\t') clean.Append(' ');
            else if (!char.IsControl(c)) clean.Append(c);
        }
        int room = maxChars - Text.Length;
        if (clean.Length > room) clean.Length = Math.Max(0, room);
        Text = Text.Insert(Caret, clean.ToString());
        Caret += clean.Length;
    }

    public void Backspace(bool word)
    {
        int from = word ? WordLeft() : Step(-1);
        Text = Text.Remove(from, Caret - from);
        Caret = from;
    }

    public void Delete()
    {
        if (Caret < Text.Length) Text = Text.Remove(Caret, Step(1) - Caret);
    }

    public void Left(bool word) => Caret = word ? WordLeft() : Step(-1);
    public void Right(bool word) => Caret = word ? WordRight() : Step(1);
    public void Home() => Caret = 0;
    public void End() => Caret = Text.Length;
    public void Clear() => Set("");
    public void MoveTo(int caret) => Caret = Math.Clamp(caret, 0, Text.Length);

    /// <summary>Moves the caret up or down a line (multi-line fields), keeping its column where the line allows.</summary>
    public void MoveLine(int delta)
    {
        int start = Caret == 0 ? 0 : Text.LastIndexOf('\n', Caret - 1) + 1;
        int column = Caret - start;
        if (delta < 0)
        {
            if (start == 0) return;
            int previous = start < 2 ? 0 : Text.LastIndexOf('\n', start - 2) + 1;
            Caret = Math.Min(previous + column, start - 1);
        }
        else
        {
            int end = Text.IndexOf('\n', Caret);
            if (end < 0) return;
            int nextEnd = Text.IndexOf('\n', end + 1);
            if (nextEnd < 0) nextEnd = Text.Length;
            Caret = Math.Min(end + 1 + column, nextEnd);
        }
    }

    /// <summary>One character from the caret, keeping a surrogate pair together.</summary>
    private int Step(int direction)
    {
        if (direction < 0)
        {
            if (Caret == 0) return 0;
            return Caret >= 2 && char.IsLowSurrogate(Text[Caret - 1]) && char.IsHighSurrogate(Text[Caret - 2]) ? Caret - 2 : Caret - 1;
        }
        if (Caret >= Text.Length) return Text.Length;
        return Caret + 1 < Text.Length && char.IsHighSurrogate(Text[Caret]) && char.IsLowSurrogate(Text[Caret + 1]) ? Caret + 2 : Caret + 1;
    }

    private int WordLeft()
    {
        int i = Caret;
        while (i > 0 && Text[i - 1] is ' ' or '\n') i--;
        while (i > 0 && Text[i - 1] is not (' ' or '\n')) i--;
        return i;
    }

    private int WordRight()
    {
        int i = Caret;
        while (i < Text.Length && Text[i] is ' ' or '\n') i++;
        while (i < Text.Length && Text[i] is not (' ' or '\n')) i++;
        return i;
    }
}

/// <summary>The form's fields. Model and Effort are choices (Tab or ←/→ cycle them), shown when the agent offers any.</summary>
public enum WorktreeField { Prompt, Arguments, Branch, Base, Model, Effort }

/// <summary>What the form knows when it opens.</summary>
public sealed class WorktreeFormOptions
{
    public required string Cwd { get; init; }
    public required string RepoName { get; init; }
    public required string MainRoot { get; init; }
    public required string Home { get; init; }
    public required string DirTemplate { get; init; }
    public required string DefaultBase { get; init; }
    public required IReadOnlyList<WorktreeAgent> Agents { get; init; }
    public required IReadOnlyCollection<string> Branches { get; init; }
    public required Func<string, bool> PathExists { get; init; }
    public string? Setup { get; init; }
    public string? LastAgent { get; init; }
    public IReadOnlyDictionary<string, string>? RememberedArguments { get; init; }
    /// <summary>Per agent: the model and effort last launched with (a choice that is no longer offered is dropped).</summary>
    public IReadOnlyDictionary<string, string>? RememberedModels { get; init; }
    public IReadOnlyDictionary<string, string>? RememberedEfforts { get; init; }
    /// <summary>Generated branch names for launches without a prompt.</summary>
    public int NameSeed { get; init; }
    /// <summary>worktree_open_in: Enter opens the agent here, Alt+Enter in the other place.</summary>
    public WorktreePlacement Placement { get; init; } = WorktreePlacement.Tab;
}

/// <summary>A launch the user confirmed: everything is settled and visible in the overlay.</summary>
public sealed record WorktreeRequest(string Branch, string Directory, string Base, WorktreeAgent Agent, string ArgumentsText, string[] AgentArgv, string? Setup, string Cwd)
{
    /// <summary>Set: check out this pull request's head branch (fetched first) instead of creating <see cref="Branch"/> from <see cref="Base"/>.</summary>
    public PullRequestCheckout? PullRequest { get; init; }
    /// <summary>The model and effort passed (null: the agent's own default).</summary>
    public string? Model { get; init; }
    public string? Effort { get; init; }
}

/// <summary>
/// The overlay's state and rules, without drawing: which agent, what the fields hold, the suggested branch, the exact
/// command, and what is wrong. Arguments are per agent and only ever come from what the field shows.
/// </summary>
public sealed class WorktreeForm
{
    private const int PreviewPromptChars = 60;
    private static readonly WorktreeField[] FocusOrder =
        [WorktreeField.Prompt, WorktreeField.Model, WorktreeField.Effort, WorktreeField.Arguments, WorktreeField.Branch, WorktreeField.Base];

    private readonly WorktreeFormOptions _options;
    private readonly HashSet<string> _taken;
    private readonly Dictionary<string, string> _arguments = [];
    private readonly Dictionary<string, (string? Model, string? Effort)> _choices = [];
    private int _nameSeed;
    private bool _branchEdited;
    private int _lookedUp, _lookingUp;

    public TextInput Prompt { get; } = new(WorktreeLauncher.MaxPromptChars);
    public TextInput Arguments { get; } = new(4096);
    public TextInput Branch { get; } = new(200);
    public TextInput Base { get; } = new(200);
    /// <summary>What <see cref="Field"/> gives for a choice field: it takes no text.</summary>
    private readonly TextInput _noText = new(0);

    /// <summary>The model chosen; null: the agent's own default (no flag).</summary>
    public string? Model { get; private set; }
    /// <summary>The effort chosen; null: the agent's own default (no flag).</summary>
    public string? Effort { get; private set; }

    public WorktreeField Focus { get; set; } = WorktreeField.Prompt;
    public int AgentIndex { get; private set; }
    public bool Busy { get; set; }
    /// <summary>The first problem that blocks launching; a failure from git while <see cref="Busy"/> was set shows here too.</summary>
    public string? Error { get; private set; }
    public string? Warning { get; private set; }
    public string Directory { get; private set; } = "";
    public string Preview { get; private set; } = "";
    public string RepoName => _options.RepoName;
    public string Cwd => _options.Cwd;

    /// <summary>The issue or pull request the prompt was filled in from; a PR's launch checks out its branch.</summary>
    public GitHubItem? Linked { get; private set; }
    /// <summary>A <c>#123</c> is being looked up (the overlay shows a spinner).</summary>
    public bool Resolving => _lookingUp > 0;
    /// <summary>The line under the prompt: the confirmation, or why <c>#123</c> stays as typed.</summary>
    public string? LinkNote { get; private set; }
    public string? Setup => _options.Setup;
    public IReadOnlyList<WorktreeAgent> Agents => _options.Agents;
    public WorktreeAgent? Agent => _options.Agents.Count > 0 ? _options.Agents[AgentIndex] : null;
    public WorktreePlacement Placement => _options.Placement;
    /// <summary>Where this launch opens: the configured place, or the other one with Alt+Enter.</summary>
    public WorktreePlacement PlacementFor(bool alternate) => WorktreeLauncher.ChoosePlacement(_options.Placement, alternate);

    public WorktreeForm(WorktreeFormOptions options)
    {
        _options = options;
        _taken = new HashSet<string>(options.Branches, StringComparer.OrdinalIgnoreCase);
        _nameSeed = options.NameSeed;
        int last = options.Agents.ToList().FindIndex(a => a.Key == options.LastAgent);
        AgentIndex = last >= 0 ? last : 0;
        Base.Set(options.DefaultBase);
        LoadArguments();
        LoadChoices();
        Recompute();
    }

    /// <summary>A text field's input; a choice field (Model, Effort) has none.</summary>
    public TextInput Field(WorktreeField field) => field switch
    {
        WorktreeField.Prompt => Prompt,
        WorktreeField.Arguments => Arguments,
        WorktreeField.Branch => Branch,
        WorktreeField.Base => Base,
        _ => _noText,
    };

    public static bool IsChoice(WorktreeField field) => field is WorktreeField.Model or WorktreeField.Effort;

    /// <summary>Whether the field is on the form: Model and Effort only when the agent offers choices.</summary>
    public bool IsShown(WorktreeField field) => field switch
    {
        WorktreeField.Model => Agent?.OffersModels == true,
        WorktreeField.Effort => Agent?.OffersEfforts == true,
        _ => true,
    };

    /// <summary>A choice field's choices: null (the agent's default) first, then the configured ones.</summary>
    public IReadOnlyList<string?> Choices(WorktreeField field)
    {
        var offered = field switch
        {
            WorktreeField.Model when IsShown(field) => Agent!.Models,
            WorktreeField.Effort when IsShown(field) => Agent!.Efforts,
            _ => [],
        };
        return offered.Count == 0 ? [] : [null, .. offered];
    }

    /// <summary>A choice field's value: <see cref="Model"/> or <see cref="Effort"/>.</summary>
    public string? Choice(WorktreeField field) => field == WorktreeField.Effort ? Effort : Model;

    /// <summary>Moves to the next (or previous) field on the form, skipping hidden ones.</summary>
    public void MoveFocus(int delta)
    {
        int at = Array.IndexOf(FocusOrder, Focus);
        for (int step = 0; step < FocusOrder.Length; step++)
        {
            at = (at + delta + FocusOrder.Length) % FocusOrder.Length;
            if (!IsShown(FocusOrder[at])) continue;
            Focus = FocusOrder[at];
            return;
        }
    }

    public void CycleAgent(int delta) => SelectAgent(AgentIndex + delta);

    public void SelectAgent(int index)
    {
        if (Agent is not { } agent) return;
        _arguments[agent.Key] = Arguments.Text;
        _choices[agent.Key] = (Model, Effort);
        AgentIndex = (index % _options.Agents.Count + _options.Agents.Count) % _options.Agents.Count;
        LoadArguments();
        LoadChoices();
        if (!IsShown(Focus)) MoveFocus(1);
        Recompute();
    }

    /// <summary>The next (or previous) choice of a choice field, wrapping round; the agent's default is one of them.</summary>
    public void CycleChoice(WorktreeField field, int delta)
    {
        var choices = Choices(field);
        if (choices.Count == 0) return;
        int at = Math.Max(0, IndexOf(choices, Choice(field)));
        SelectChoice(field, ((at + delta) % choices.Count + choices.Count) % choices.Count);
    }

    /// <summary>Picks choice <paramref name="index"/> of <see cref="Choices"/> (a click on it).</summary>
    public void SelectChoice(WorktreeField field, int index)
    {
        var choices = Choices(field);
        if (index < 0 || index >= choices.Count) return;
        SetChoice(field, choices[index]);
    }

    /// <summary>Sets a model or effort, also one that isn't offered (new-worktree --model); <see cref="Error"/> says when it can't be passed.</summary>
    public void SetChoice(WorktreeField field, string? value)
    {
        value = value is { Length: > 0 } ? value : null;
        if (field == WorktreeField.Effort) Effort = value;
        else if (field == WorktreeField.Model) Model = value;
        Recompute();
    }

    private static int IndexOf(IReadOnlyList<string?> choices, string? value)
    {
        for (int i = 0; i < choices.Count; i++)
            if (choices[i] == value) return i;
        return -1;
    }

    /// <summary>A field's text changed. Typing in the branch field stops the suggestion from following the prompt.</summary>
    public void Changed(WorktreeField field)
    {
        if (field == WorktreeField.Branch) _branchEdited = Branch.Text.Length > 0;
        if (field == WorktreeField.Prompt) PromptChanged();
        Recompute();
    }

    /// <summary>An emptied prompt drops the link; a note about another number goes.</summary>
    private void PromptChanged()
    {
        if (Linked is not null)
        {
            if (Prompt.Text.Trim().Length == 0) { Linked = null; LinkNote = null; }
            return;
        }
        if (!Resolving && IssueLink.Parse(Prompt.Text)?.Number != _lookedUp) LinkNote = null;
    }

    // ---- #123: an issue or pull request -------------------------------------------------------------

    /// <summary>The <c>#123</c> at the start of the prompt that hasn't been looked up yet, or null.</summary>
    public int? ReferenceToResolve() =>
        Linked is null && IssueLink.Parse(Prompt.Text) is { Number: var n } && n != _lookedUp && n != _lookingUp ? n : null;

    /// <summary>A lookup of #<paramref name="number"/> started; it is tried once until the number changes.</summary>
    public void BeginLookup(int number)
    {
        _lookedUp = number;
        _lookingUp = number;
        LinkNote = null;
    }

    /// <summary>
    /// The lookup of #<paramref name="number"/> came back: the item fills in the prompt (and the branch), else
    /// <paramref name="failure"/> shows quietly and the prompt stays as typed. Ignored when the prompt moved on.
    /// </summary>
    public void CompleteLookup(int number, GitHubItem? item, string? failure)
    {
        if (_lookingUp == number) _lookingUp = 0;
        if (Linked is not null || IssueLink.Parse(Prompt.Text) is not { } reference || reference.Number != number) return;
        if (item is not null) Link(item, reference.Rest);
        else LinkNote = IssueLink.FormNote(number, failure ?? IssueLink.Reason(LookupFailure.Other, number));
        Recompute();
    }

    /// <summary>Fills the prompt from <paramref name="item"/>, with <paramref name="rest"/> (what was typed after #123) at the end.</summary>
    public void Link(GitHubItem item, string rest)
    {
        Linked = item;
        _lookedUp = item.Number;
        Prompt.Set(IssueLink.Prompt(item, rest));
        LinkNote = IssueLink.Confirmation(item);
        Recompute();
    }

    private void LoadArguments()
    {
        if (Agent is not { } agent) return;
        if (_arguments.TryGetValue(agent.Key, out var edited)) Arguments.Set(edited);
        else if (_options.RememberedArguments?.TryGetValue(agent.Key, out var remembered) == true) Arguments.Set(remembered);
        else Arguments.Set(WorktreeLauncher.JoinArguments(agent.Args));
    }

    /// <summary>The agent's model and effort: as left in this form, else as last launched (if still offered), else its default.</summary>
    private void LoadChoices()
    {
        if (Agent is not { } agent) return;
        if (_choices.TryGetValue(agent.Key, out var edited))
        {
            (Model, Effort) = edited;
            return;
        }
        Model = Remembered(_options.RememberedModels, agent.Key, agent.OffersModels ? agent.Models : []);
        Effort = Remembered(_options.RememberedEfforts, agent.Key, agent.OffersEfforts ? agent.Efforts : []);
    }

    private static string? Remembered(IReadOnlyDictionary<string, string>? remembered, string key, IReadOnlyList<string> offered) =>
        remembered?.TryGetValue(key, out var value) == true && offered.Contains(value) ? value : null;

    private string DirectoryFor(string branch) =>
        WorktreeLauncher.ExpandDirectory(_options.DirTemplate, _options.RepoName, branch, _options.MainRoot, _options.Home);

    /// <summary>The memorable name for this launch, or the next free one in the unlikely case it's taken.</summary>
    private string FreeGeneratedName()
    {
        for (int i = 0; i < 100; i++)
        {
            string name = WorktreeLauncher.GeneratedName(_nameSeed + i);
            if (!IsTaken(name)) return name;
        }
        return WorktreeLauncher.GeneratedName(_nameSeed);
    }

    private bool IsTaken(string branch) => _taken.Contains(branch) || _options.PathExists(DirectoryFor(branch));

    private void Recompute()
    {
        string prompt = WorktreeLauncher.SanitizePrompt(Prompt.Text);
        if (Linked is { IsPullRequest: true } pr) Branch.Set(pr.HeadBranch ?? "");
        else if (!_branchEdited) Branch.Set(SuggestedBranch(prompt));

        string branch = Branch.Text;
        Error = null;
        Warning = null;
        Directory = WorktreeLauncher.BranchProblem(branch) is null ? DirectoryFor(branch) : "";

        if (Agent is not { } agent)
        {
            Preview = "";
            Error = "No coding agent found on PATH (claude, copilot, codex, or [worktree_agents] in the config)";
            return;
        }
        bool argumentsOk = WorktreeLauncher.TryParseArguments(Arguments.Text, out var arguments, out string? argumentsError);
        string shortPrompt = prompt.Length > PreviewPromptChars ? prompt[..PreviewPromptChars] + "…" : prompt;
        Preview = argumentsOk ? WorktreeLauncher.JoinArguments(WorktreeLauncher.AgentArgv(agent, arguments, shortPrompt, Model, Effort)) : "";

        Error = argumentsError ?? ChoiceError(agent) ?? BranchError(branch) ?? WorktreeLauncher.BaseProblem(Base.Text);
        if (WorktreeLauncher.BypassesPermissions(Arguments.Text)) Warning = "These arguments turn off the agent's permission checks";
        else if (prompt.Length > 0 && !WorktreeLauncher.TakesPrompt(agent)) Warning = $"{agent.Name} takes no first prompt: this text is not passed on";
    }

    /// <summary>An issue's <c>123-title</c> (or the next free one), else the prompt's slug, else a generated name.</summary>
    private string SuggestedBranch(string prompt)
    {
        if (Linked is { } issue) return WorktreeLauncher.UniqueName(IssueLink.BranchFor(issue), IsTaken);
        string slug = WorktreeLauncher.Slug(prompt);
        return slug.Length > 0 && !IsTaken(slug) ? slug : FreeGeneratedName();
    }

    private string? ChoiceError(WorktreeAgent agent)
    {
        if (Model is { } model)
        {
            if (agent.ModelFlag is not { Length: > 0 }) return $"{agent.Name} takes no model (no model_flag in [worktree_agents.{agent.Key}])";
            if (WorktreeLauncher.ChoiceProblem("model", model) is { } problem) return problem;
        }
        if (Effort is not { } effort) return null;
        if (agent.EffortFlag is not { Length: > 0 }) return $"{agent.Name} takes no effort (no effort_flag in [worktree_agents.{agent.Key}])";
        return WorktreeLauncher.ChoiceProblem("effort", effort);
    }

    private string? BranchError(string branch)
    {
        if (WorktreeLauncher.BranchProblem(branch) is { } problem) return problem;
        if (Linked is { IsPullRequest: true }) return _options.PathExists(Directory) ? $"{Directory} already exists" : null; // the branch may well exist: it is checked out
        if (_taken.Contains(branch)) return $"Branch {branch} already exists: try {WorktreeLauncher.UniqueName(branch, IsTaken)}";
        return _options.PathExists(Directory) ? $"{Directory} already exists" : null;
    }

    /// <summary>The launch, or null when something is wrong (see <see cref="Error"/>).</summary>
    public WorktreeRequest? TrySubmit()
    {
        if (Busy || Resolving) return null;
        Recompute();
        if (Error is not null || Agent is not { } agent) return null;
        WorktreeLauncher.TryParseArguments(Arguments.Text, out var arguments, out _);
        string prompt = WorktreeLauncher.SanitizePrompt(Prompt.Text);
        return new WorktreeRequest(Branch.Text, Directory, Base.Text, agent, Arguments.Text,
            WorktreeLauncher.AgentArgv(agent, arguments, prompt, Model, Effort), _options.Setup, _options.Cwd)
        {
            PullRequest = Linked is { IsPullRequest: true, HeadBranch: { } head } pr ? new PullRequestCheckout(pr.Number, head, pr.Url) : null,
            Model = Model,
            Effort = Effort,
        };
    }

    /// <summary>After a launch in the background: the name is taken now, and the form is ready for the next one (same agent and arguments).</summary>
    public void PrepareNext(string launchedBranch)
    {
        _taken.Add(launchedBranch);
        _branchEdited = false;
        _nameSeed++;
        Prompt.Clear();
        Linked = null;
        LinkNote = null;
        _lookedUp = 0;
        Focus = WorktreeField.Prompt;
        Recompute();
    }

    /// <summary>Shows a failure that came back from git (the form stays, so nothing typed is lost).</summary>
    public void Fail(string message)
    {
        Busy = false;
        Error = message;
    }
}
