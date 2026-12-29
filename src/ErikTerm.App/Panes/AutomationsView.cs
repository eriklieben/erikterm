using ErikTerm.App.Automations;
using ErikTerm.Config;
using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>
/// What the pane of the Automations tab shows (WindowFeatures/WindowAutomations.cs): every automation of the config, and
/// the chosen one as a diagram. Rendering/AutomationsRenderer.cs draws it. Main thread.
/// </summary>
internal sealed class AutomationsView
{
    /// <summary>The pane's program, a hidden CLI command: it only waits for its terminal to go away.</summary>
    public const string PaneCommand = "automations-pane";
    public const string Title = "Automations";

    public IReadOnlyList<AutomationCard> Cards { get; private set; } = [];
    /// <summary>What is wrong in the config file, with its line; null: nothing. The automations stay as they were.</summary>
    public string? Problem { get; private set; }
    public int Selected { get; private set; }
    public AutomationCard? Card => Selected < Cards.Count ? Cards[Selected] : null;
    /// <summary>Selected once it is there: one that was just added to the file.</summary>
    public string? Wanted { get; set; }

    /// <summary>The tab's editor and, for a Neovim erikterm started, the socket it listens on.</summary>
    public int? EditorPane { get; set; }
    public string? EditorServer { get; set; }

    /// <summary>How far the diagram is scrolled, and how far it can be, as last drawn.</summary>
    public float Scroll { get; private set; }
    public float ScrollMax { get; set; }

    /// <summary>Where the rows of the list were last drawn, for clicks.</summary>
    public readonly List<(RectF Rect, int Card)> Rows = [];
    /// <summary>Where the step that runs was drawn: a click goes to its tab.</summary>
    public RectF RunAt { get; set; }

    /// <summary>A mark pulses: the selected automation runs, or another one in the list does.</summary>
    public bool Breathes => Cards.Any(c => c.Run is not null);

    private bool _filled;

    /// <summary>
    /// The automations as they are now. The one whose settings changed is selected: that is what the user just saved.
    /// One that is gone while the file has a <paramref name="problem"/> stays, as it last was. True: something changed.
    /// </summary>
    public bool Update(List<AutomationCard> cards, string? problem)
    {
        if (problem is not null)
            for (int i = 0; i < Cards.Count; i++)
                if (!cards.Exists(c => c.Settings.Name == Cards[i].Settings.Name)) cards.Insert(Math.Min(i, cards.Count), Cards[i]);
        var changed = cards.Where(c => !Cards.Any(old => Same(old.Settings, c.Settings))).ToList();
        bool same = changed.Count == 0 && problem == Problem && cards.Count == Cards.Count && cards.Zip(Cards).All(p => p.First.Line == p.Second.Line && p.First.Run == p.Second.Run && p.First.Settings.Name == p.Second.Settings.Name);
        string? name = Card?.Settings.Name;
        if (_filled && changed.Count == 1) name = changed[0].Settings.Name;
        if (Wanted is { } wanted && cards.Exists(c => c.Settings.Name == wanted)) (name, Wanted) = (wanted, null);
        (Cards, Problem) = (cards, problem);
        _filled = true;
        int at = cards.FindIndex(c => c.Settings.Name == name);
        Select(at >= 0 ? at : Math.Min(Selected, cards.Count - 1));
        return !same;
    }

    public bool Select(int index)
    {
        index = Math.Clamp(index, 0, Math.Max(0, Cards.Count - 1));
        if (index == Selected) return false;
        (Selected, Scroll) = (index, 0);
        return true;
    }

    public bool ScrollBy(float px)
    {
        float before = Scroll;
        Scroll = Math.Clamp(Scroll + px, 0, ScrollMax);
        return Math.Abs(Scroll - before) > 0.01f;
    }

    /// <summary>A schedule is another object after each reload: its text counts.</summary>
    internal static bool Same(AutomationSettings a, AutomationSettings b) =>
        a.Schedule?.Text == b.Schedule?.Text && a with { Schedule = null } == b with { Schedule = null };
}
