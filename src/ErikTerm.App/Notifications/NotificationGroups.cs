namespace ErikTerm.App.Notifications;

/// <summary>Where a live pane is now: its window, its tab there and its place in the tab (from 1).</summary>
internal readonly record struct PanePlace(uint WindowId, int TabId, int TabNumber, int PaneNumber);

/// <summary>
/// What the Notifications panel asks about panes and windows as they are now. Host/ProcessNotifications.cs answers from
/// every window of the process (the panel lists them all); tests use a map.
/// </summary>
internal interface INotificationPlaces : IPaneTabs
{
    /// <summary>Where the pane is now; null when no window has it (closed).</summary>
    PanePlace? PlaceOf(int paneId);
    /// <summary>"Workspace 3" or "On DELL U2720Q" for a window away from where you are looking; "" otherwise.</summary>
    string WindowNote(uint windowId);
    /// <summary>The window is still open.</summary>
    bool WindowOpen(uint windowId);
    /// <summary>The pane's window drawn small: its tabs, the pane's tab's layout and what each pane shows; null when the pane has closed.</summary>
    PaneMap? MapOf(int paneId);
}

/// <summary>A pane's window in miniature for the panel's detail view.</summary>
/// <param name="Tabs">The window's tab labels ("Tab 1 · build"), in order.</param>
/// <param name="Tab">The index in <paramref name="Tabs"/> of the pane's tab.</param>
/// <param name="Panes">The tab's shown panes, in a 0..1 square; parked teammates take no room and aren't in it.</param>
/// <param name="Hidden">The pane's own screen when it isn't one of <paramref name="Panes"/> (a teammate parked as a pill).</param>
internal sealed record PaneMap(uint WindowId, IReadOnlyList<string> Tabs, int Tab, IReadOnlyList<MapPane> Panes, PaneShot? Hidden = null);

/// <summary>One pane of a <see cref="PaneMap"/>: its id, rectangle (fractions of the tab), label ("pane 2 · nvim") and screen.</summary>
internal readonly record struct MapPane(int PaneId, float X, float Y, float W, float H, string Label, PaneShot? Shot = null);

/// <summary>Which way the Notifications panel lists (notifications_view): grouped rows, or a short list with a detail side.</summary>
internal enum NotificationView { Grouped, Detail }

/// <summary>Which notifications the panel lists: every window's, the viewing window's, or the open tab's.</summary>
internal enum NotificationRange { All, Window, Tab }

internal enum NotificationLineKind
{
    /// <summary>"Needs you", "This window" (with the window's name: it folds like a window), "Other windows".</summary>
    Section,
    /// <summary>One of the other windows ("Window 4", "workspace 2" or "closed"); folds.</summary>
    Window,
    /// <summary>A pane and its team: "Tab 1" › "pane 1 · ~/src", marked when the pane has closed.</summary>
    Group,
    /// <summary>A notification.</summary>
    Item,
    /// <summary>A team's lead that has no notification of its own, above its teammates' rows.</summary>
    Lead,
}

/// <summary>One line of the panel: a header, a notification, or a lead without news. Built by <see cref="NotificationGroups"/>.</summary>
internal sealed class NotificationLine
{
    public NotificationLineKind Kind;
    /// <summary>A header's name; a lead line's agent.</summary>
    public string Text = "";
    /// <summary>A header's second part (the window, the pane and folder); a lead line's note.</summary>
    public string Detail = "";
    public NotificationItem? Item;
    /// <summary>A teammate's row under its lead (drawn with └).</summary>
    public bool Sub;
    /// <summary>The pane (a group's: its home pane; a window's: the window) has closed: Enter can't jump there.</summary>
    public bool Closed;
    /// <summary>The window a section or window header stands for (what folding keys on); 0 for the rest.</summary>
    public uint WindowId;
    public bool Folded;
    /// <summary>How many notifications a folded header hides.</summary>
    public int Hidden;
    /// <summary>A "Needs you" row's place: "this window › Tab 2 › pane 1".</summary>
    public string Location = "";
    public string Age = "";
    /// <summary>On a lead's row: how many of its teammates' rows follow.</summary>
    public int Teammates;

    /// <summary>The arrow keys stop here: notifications, and folded headers (Enter or → opens them).</summary>
    public bool Selectable => Kind == NotificationLineKind.Item || Folded;

    /// <summary>The "Needs you" header, or a waiting row under it.</summary>
    public bool Attention;

    private string? _summary, _count, _folded;

    /// <summary>A row's text: "finished · Reading how the release workflow is triggered" (built once, drawn every frame).</summary>
    public string Summary => _summary ??= SummaryOf(Item);

    private static string SummaryOf(NotificationItem? item)
    {
        if (item is not { } it) return "";
        return it.Body.Length > 0 ? $"{it.What} · {it.Body}" : it.What;
    }

    /// <summary>"×3" for a repeated notification; "" otherwise.</summary>
    public string CountText => _count ??= Item is { Count: > 1 } it ? $"×{it.Count}" : "";

    /// <summary>"4 folded" on a folded header.</summary>
    public string FoldedText => _folded ??= $"{Hidden} folded";
}

/// <summary>
/// The Notifications panel's lines, from the history as it is now. Pure (asks <see cref="INotificationPlaces"/> where
/// panes are), so the grouping is tested without windows:
/// <list type="bullet">
/// <item>"Needs you": waiting items (an agent asking for input or permission, not answered yet), newest first, each
///   with its place;</item>
/// <item>"This window", then "Other windows" one window at a time (open ones by id, then closed ones);</item>
/// <item>in a window, one group per pane and its team: a teammate's rows go under its lead's pane (└), also once
///   either has closed; a teammate whose lead is unknown is a group of its own. Live panes by tab and place, closed
///   ones after them, latest news first (named where they were when posted, dimmed);</item>
/// <item>in a group, the lead's rows, then its teammates'; unread first, newest first.</item>
/// </list>
/// A folded window keeps only its header, with how many rows it hides.
/// </summary>
internal sealed class NotificationGroups(INotificationPlaces places)
{
    private sealed record Entry(NotificationItem Item, PanePlace? Own, int Home, PanePlace? HomePlace, uint WindowId);

    private sealed class Group(uint windowId, int home)
    {
        public readonly uint WindowId = windowId;
        public readonly int Home = home;
        public readonly List<Entry> Entries = [];
        public PanePlace? Place;
        public bool Closed => Place is null;
        public int TabNumber => Place?.TabNumber ?? HomeItem?.TabNumber ?? Entries[0].Item.TabNumber;
        public int PaneNumber => Place?.PaneNumber ?? HomeItem?.PaneNumber ?? 0;
        public NotificationItem? HomeItem => Entries.Find(e => e.Item.PaneId == Home)?.Item;
    }

    private readonly List<Entry> _entries = [];

    /// <summary>The window drawing the panel.</summary>
    public uint Viewer;
    public NotificationRange Range;
    /// <summary>The viewer's open tab (for <see cref="NotificationRange.Tab"/>); null: no tab, nothing is "here".</summary>
    public NotificationScope? TabScope;
    /// <summary>Windows folded to their header.</summary>
    public readonly HashSet<uint> Folded = [];

    public List<NotificationLine> Lines { get; } = [];
    /// <summary>The items listed (folded ones too), waiting ones and unread ones among them.</summary>
    public int Listed { get; private set; }
    public int Waiting { get; private set; }
    public int Unread { get; private set; }

    /// <summary>Every item listed, folded or not (closing the panel marks these read; Clear removes these).</summary>
    public IEnumerable<NotificationItem> Items => _entries.Select(e => e.Item);

    /// <summary>Builds <see cref="Lines"/> from <paramref name="items"/>; returns how long until one of their ages changes.</summary>
    public long Build(IReadOnlyList<NotificationItem> items, long now)
    {
        Lines.Clear();
        _entries.Clear();
        foreach (var it in items)
            if (Resolve(it) is { } e && InRange(e)) _entries.Add(e);
        Listed = _entries.Count;
        Waiting = _entries.Count(e => e.Item.Sticky);
        Unread = _entries.Count(e => !e.Item.Read);

        long next = 60_000;
        AddNeedsYou(now, ref next);
        var groups = Groups();
        AddWindow(groups, Viewer, now, ref next);
        bool first = true;
        foreach (uint w in OtherWindows(groups))
        {
            if (first) Lines.Add(new NotificationLine { Kind = NotificationLineKind.Section, Text = "Other windows" });
            first = false;
            AddWindow(groups, w, now, ref next);
        }
        return next;
    }

    /// <summary>Where the item's pane is, and its group's home: the lead's pane for a teammate, else its own.</summary>
    private Entry? Resolve(NotificationItem it)
    {
        var own = places.PlaceOf(it.PaneId);
        int lead = own is not null ? places.LeadOf(it.PaneId) : it.LeadPaneId; // live panes: the team as it is now
        int home = lead > 0 ? lead : it.PaneId;
        var homePlace = home == it.PaneId ? own : places.PlaceOf(home);
        if (homePlace is null && own is not null) (home, homePlace) = (it.PaneId, own); // the lead is gone: on its own
        return new Entry(it, own, home, homePlace, homePlace?.WindowId ?? it.WindowId);
    }

    private bool InRange(Entry e) => Range switch
    {
        NotificationRange.Window => e.WindowId == Viewer,
        NotificationRange.Tab => TabScope is { } s && s.IsHere(e.Item.PaneId),
        _ => true,
    };

    private void AddNeedsYou(long now, ref long next)
    {
        bool any = false;
        foreach (var e in _entries.Where(e => e.Item.Sticky).OrderByDescending(e => e.Item.At))
        {
            if (!any) Lines.Add(new NotificationLine { Kind = NotificationLineKind.Section, Text = "Needs you", Attention = true });
            any = true;
            Lines.Add(ItemLine(e, sub: false, now, ref next, location: Location(e)));
        }
    }

    /// <summary>"this window › Tab 2 › pane 1", "Window 4 › Tab 1", "pane closed".</summary>
    private string Location(Entry e)
    {
        if (e.Own is not { } p) return "pane closed";
        string window = p.WindowId == Viewer ? "this window" : $"Window {p.WindowId}";
        string pane = p.PaneNumber > 0 ? $" › pane {p.PaneNumber}" : "";
        return $"{window} › Tab {p.TabNumber}{pane}";
    }

    private List<Group> Groups()
    {
        var groups = new List<Group>();
        foreach (var e in _entries)
        {
            if (e.Item.Sticky) continue; // listed under "Needs you"
            var g = groups.Find(g => g.WindowId == e.WindowId && g.Home == e.Home);
            if (g is null)
            {
                g = new Group(e.WindowId, e.Home) { Place = e.HomePlace };
                groups.Add(g);
            }
            g.Entries.Add(e);
        }
        // Live panes where they are (tab, then place in it); closed ones after them, the latest news first.
        var live = groups.Where(g => !g.Closed).OrderBy(g => g.TabNumber).ThenBy(g => g.PaneNumber).ThenBy(g => g.Home);
        var closed = groups.Where(g => g.Closed).OrderByDescending(g => g.Entries.Max(e => e.Item.At)).ThenByDescending(g => g.Entries.Max(e => e.Item.Id));
        return [.. live, .. closed];
    }

    /// <summary>The other windows with something to list: open ones by id, then closed ones.</summary>
    private IEnumerable<uint> OtherWindows(List<Group> groups) =>
        groups.Select(g => g.WindowId).Where(w => w != Viewer).Distinct().OrderBy(w => !places.WindowOpen(w)).ThenBy(w => w);

    private void AddWindow(List<Group> all, uint windowId, long now, ref long next)
    {
        var groups = all.Where(g => g.WindowId == windowId).ToList();
        if (groups.Count == 0) return;
        bool folded = Folded.Contains(windowId);
        int count = groups.Sum(g => g.Entries.Count);
        Lines.Add(WindowHeader(windowId, folded, count));
        if (folded) return;
        foreach (var g in groups) AddGroup(g, now, ref next);
    }

    private NotificationLine WindowHeader(uint windowId, bool folded, int count)
    {
        bool open = windowId != 0 && places.WindowOpen(windowId);
        string note = open ? places.WindowNote(windowId) : "closed";
        if (windowId == Viewer)
            return new NotificationLine
            {
                Kind = NotificationLineKind.Section, Text = "This window", Detail = NotificationText.Join($"Window {windowId}", note),
                WindowId = windowId, Folded = folded, Hidden = folded ? count : 0,
            };
        return new NotificationLine
        {
            Kind = NotificationLineKind.Window, Text = windowId == 0 ? "A window" : $"Window {windowId}", Detail = note, Closed = !open,
            WindowId = windowId, Folded = folded, Hidden = folded ? count : 0,
        };
    }

    private void AddGroup(Group g, long now, ref long next)
    {
        var homeItem = g.HomeItem;
        string folder = (homeItem ?? g.Entries[0].Item).Place;
        string pane = g.PaneNumber > 0 ? $"pane {g.PaneNumber}" : "";
        Lines.Add(new NotificationLine
        {
            Kind = NotificationLineKind.Group, Text = g.TabNumber > 0 ? $"Tab {g.TabNumber}" : "", Detail = NotificationText.Join(pane, folder),
            Closed = g.Closed,
        });
        var own = Ordered(g.Entries.Where(e => e.Item.PaneId == g.Home));
        var team = Ordered(g.Entries.Where(e => e.Item.PaneId != g.Home));
        if (own.Count == 0 && team.Count > 0)
            Lines.Add(new NotificationLine
            {
                Kind = NotificationLineKind.Lead, Text = team[0].Item.App.Length > 0 ? team[0].Item.App : "Lead", Detail = "no news of its own",
                Closed = g.Closed, Teammates = team.Count,
            });
        foreach (var e in own)
        {
            var line = ItemLine(e, sub: false, now, ref next);
            line.Teammates = team.Count;
            Lines.Add(line);
        }
        foreach (var e in team) Lines.Add(ItemLine(e, sub: true, now, ref next));
    }

    private static List<Entry> Ordered(IEnumerable<Entry> entries) =>
        [.. entries.OrderBy(e => e.Item.Read).ThenByDescending(e => e.Item.At).ThenByDescending(e => e.Item.Id)];

    private static NotificationLine ItemLine(Entry e, bool sub, long now, ref long next, string location = "")
    {
        long age = now - e.Item.At;
        next = Math.Min(next, NotificationText.UntilAgeChanges(age));
        return new NotificationLine
        {
            Kind = NotificationLineKind.Item, Item = e.Item, Sub = sub, Closed = e.Own is null, Location = location,
            Age = NotificationText.Age(age), Attention = e.Item.Sticky,
        };
    }

    /// <summary>A short tag for a row: "agent", "subagent", or "" for a program's notification.</summary>
    public static string Tag(NotificationItem it)
    {
        if (!it.IsAgent) return "";
        return it.Subagent ? "subagent" : "agent";
    }
}
