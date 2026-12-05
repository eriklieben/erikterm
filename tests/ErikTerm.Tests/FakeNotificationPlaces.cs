using ErikTerm.App.Notifications;

namespace ErikTerm.Tests;

/// <summary>Where panes are, for the Notifications panel's tests: a map instead of windows.</summary>
internal sealed class FakeNotificationPlaces : INotificationPlaces
{
    public readonly Dictionary<int, PanePlace> Panes = [];
    public readonly Dictionary<int, int> Leads = [];
    public readonly HashSet<uint> OpenWindows = [];
    public readonly Dictionary<uint, string> Notes = [];
    public readonly Dictionary<int, PaneMap> Maps = [];
    public int MapCalls;

    /// <summary>A live pane: <paramref name="tabNumber"/> and <paramref name="paneNumber"/> from 1; the tab's id is window * 100 + tab.</summary>
    public FakeNotificationPlaces Pane(int id, uint window, int tabNumber, int paneNumber, int lead = 0)
    {
        Panes[id] = new PanePlace(window, (int)window * 100 + tabNumber, tabNumber, paneNumber);
        OpenWindows.Add(window);
        if (lead > 0) Leads[id] = lead;
        return this;
    }

    public int TabOf(int paneId) => Panes.TryGetValue(paneId, out var p) ? p.TabId : 0;
    public int LeadOf(int paneId) => Leads.GetValueOrDefault(paneId);
    public PanePlace? PlaceOf(int paneId) => Panes.TryGetValue(paneId, out var p) ? p : null;
    public string WindowNote(uint windowId) => Notes.GetValueOrDefault(windowId, "");
    public bool WindowOpen(uint windowId) => OpenWindows.Contains(windowId);

    public PaneMap? MapOf(int paneId)
    {
        MapCalls++;
        return Maps.GetValueOrDefault(paneId);
    }
}
