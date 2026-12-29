using System.Globalization;
using System.Text;
using ErikTerm.Config;

namespace ErikTerm.App.Automations;

/// <summary>What a step is, which decides how it looks.</summary>
internal enum AutomationStepKind { Start, Question, Held, Task, Action }

/// <summary>A step of an automation, named by <paramref name="Id"/> (<see cref="AutomationDiagram"/>'s constants).</summary>
internal sealed record AutomationStep(string Id, string Label, AutomationStepKind Kind);

/// <summary>From one step to another, with what has to be so for it ("yes"), or "".</summary>
internal sealed record AutomationLink(string From, string Label, string To);

/// <summary>An automation's steps, in the order they come, and what the agent is that does the one of kind <see cref="AutomationStepKind.Task"/>.</summary>
internal sealed record AutomationGraph(string Agent, IReadOnlyList<AutomationStep> Steps, IReadOnlyList<AutomationLink> Links);

/// <summary>
/// An <c>[[automation]]</c> as a diagram: what starts it, what can hold it back, the agent
/// with its prompt, and what happens to its work. Made from the settings alone, so it says what will run; a setting
/// that isn't there isn't drawn. The prompt is one step: what the agent does in it is up to the agent. The Automations
/// tab draws the graph itself (Rendering/AutomationsRenderer.cs); <see cref="Mermaid"/> is its text for elsewhere.
/// </summary>
internal static class AutomationDiagram
{
    /// <summary>How much of the prompt its step shows, at most.</summary>
    public const int MaxPrompt = 80;
    public const string When = "when", Budget = "budget", Limit = "limit", HeldSuffix = "_held", Work = "work", Changed = "changed", Unchanged = "unchanged", Stays = "stays";

    public static AutomationGraph Graph(AutomationSettings a)
    {
        var steps = new List<AutomationStep> { new(When, a.Enabled ? Capitalized(a.When) : Capitalized(a.When) + " (switched off)", AutomationStepKind.Start) };
        var links = new List<AutomationLink>();
        string from = When, label = "";
        string? budget = a.MaxCostMonth is { } month ? $"{Money(month)} spent this month" : null, limit = a.SkipAbove is { } most ? $"a usage limit at {most}%" : null;
        bool waits = a.WhenOver == AutomationWhenOver.Wait;
        // Two limits that both skip the run are one question; one that waits is its own.
        if (budget is not null && limit is not null && !waits) Gate(Limit, $"{budget}, or {limit}?", "Skip the run");
        else
        {
            if (budget is not null) Gate(Budget, budget + "?", "Skip the run");
            if (limit is not null) Gate(Limit, Capitalized(limit) + "?", waits ? "Wait until it is lower" : "Skip the run");
        }

        steps.Add(new(Work, PromptLine(a), AutomationStepKind.Task));
        links.Add(new(from, label, Work));
        Ends(steps, links, a);
        return new AutomationGraph(AgentLine(a), steps, links);

        // A question before the run: yes ends it there, no goes on.
        void Gate(string id, string question, string held)
        {
            steps.Add(new(id, question, AutomationStepKind.Question));
            steps.Add(new(id + HeldSuffix, held, AutomationStepKind.Held));
            links.Add(new(from, label, id));
            links.Add(new(id, "yes", id + HeldSuffix));
            (from, label) = (id, "no");
        }
    }

    /// <summary>What happens once the agent is done: one end when it is always the same, else one for work that changed something and one for none.</summary>
    private static void Ends(List<AutomationStep> steps, List<AutomationLink> links, AutomationSettings a)
    {
        const string stays = "The tab stays open for you";
        if (!a.CleanUp && a.OnChange == AutomationOnChange.None)
        {
            steps.Add(new(Stays, stays, AutomationStepKind.Action));
            links.Add(new(Work, "", Stays));
            return;
        }
        string changed = a.OnChange switch
        {
            AutomationOnChange.Push => "Commit and push the branch",
            AutomationOnChange.DraftPr => "Open a draft pull request",
            _ => stays,
        };
        steps.Add(new(Changed, changed, AutomationStepKind.Action));
        steps.Add(new(Unchanged, a.CleanUp ? "Close the tab and remove the worktree" : stays, AutomationStepKind.Action));
        links.Add(new(Work, "something changed", Changed));
        links.Add(new(Work, "nothing changed", Unchanged));
    }

    /// <summary>The graph as the text of a Mermaid agentflow diagram.</summary>
    public static string Mermaid(AutomationSettings a)
    {
        var graph = Graph(a);
        var sb = new StringBuilder("agentflow TB\n");
        foreach (var step in graph.Steps)
        {
            bool work = step.Kind == AutomationStepKind.Task;
            if (work) sb.Append("  flow agent[\"").Append(Escaped(graph.Agent)).Append("\"]\n");
            Node(sb, step, work ? "    " : "  ");
            if (work) sb.Append("  end\n");
        }
        foreach (var link in graph.Links) Link(sb, link);
        return sb.ToString();
    }

    /// <summary>"claude (sonnet) in a new worktree of shop, at most $2".</summary>
    private static string AgentLine(AutomationSettings a)
    {
        string model = a.Model is { } m ? $" ({m})" : "", cost = a.MaxCost is { } most ? $", at most {Money(most)}" : "";
        string repo = Path.GetFileName(Path.TrimEndingDirectorySeparator(a.Repo));
        return $"{a.Agent}{model} in a new worktree of {(repo.Length > 0 ? repo : a.Repo)}{cost}";
    }

    /// <summary>The prompt's first sentence on one line, or the name of the file it comes from.</summary>
    private static string PromptLine(AutomationSettings a)
    {
        if (a.PromptFile is { } file) return "The prompt in " + Path.GetFileName(file);
        string prompt = string.Join(' ', a.Prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (prompt.IndexOf(". ", StringComparison.Ordinal) is > 0 and < MaxPrompt and var sentence) return prompt[..sentence] + "…";
        if (prompt.Length <= MaxPrompt) return prompt;
        int end = prompt.LastIndexOf(' ', MaxPrompt);
        if (end <= 0) end = char.IsHighSurrogate(prompt[MaxPrompt - 1]) ? MaxPrompt - 1 : MaxPrompt;
        return prompt[..end] + "…";
    }

    private static void Node(StringBuilder sb, AutomationStep step, string indent)
    {
        string shape = step.Kind switch
        {
            AutomationStepKind.Start => "input",
            AutomationStepKind.Question => "decision",
            AutomationStepKind.Task => "task",
            _ => "action",
        };
        sb.Append(indent).Append(step.Id).Append("[\"").Append(Escaped(step.Label)).Append("\"]@{ shape: ").Append(shape).Append(" }\n");
    }

    private static void Link(StringBuilder sb, AutomationLink link)
    {
        sb.Append("  ").Append(link.From).Append(" -->");
        if (link.Label.Length > 0) sb.Append("|\"").Append(link.Label).Append("\"|");
        sb.Append(' ').Append(link.To).Append('\n');
    }

    /// <summary>
    /// A label that can only be text: every character that isn't a letter, a digit or harmless in Mermaid is written as
    /// its code (<c>#34;</c>), so a prompt with quotes, brackets or backticks can't end the label or add to the diagram.
    /// </summary>
    internal static string Escaped(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) sb.Append(' ');
            else if (rune.Value > 127 || Rune.IsLetterOrDigit(rune) || " .,:?!$%()/'+-_…".Contains((char)rune.Value)) sb.Append(rune);
            else sb.Append(CultureInfo.InvariantCulture, $"#{rune.Value};");
        }
        return sb.ToString();
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>"$2", "$2.50".</summary>
    private static string Money(double usd) => "$" + (usd.ToString("0.00", CultureInfo.InvariantCulture) is var text && text.EndsWith(".00", StringComparison.Ordinal) ? text[..^3] : text);
}
