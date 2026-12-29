using System.Globalization;
using System.Text;
using System.Text.Json;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Upgrade;

/// <summary>Where the windows were on the desktop when erikterm restarted; in the handoff file.</summary>
internal sealed class HandoffDesktop
{
    /// <summary>One entry per handed-over window, in the same order; null where the window couldn't be found.</summary>
    public List<HandoffPlace?> Windows { get; set; } = [];
    /// <summary>
    /// Per workspace, its tiled windows from left to right: "#1" is the second of <see cref="Windows"/>, anything else
    /// the address of another program's window (which keeps it while erikterm restarts).
    /// </summary>
    public List<List<string>> Orders { get; set; } = [];
    /// <summary>The index of the window that had the keyboard; null when it was another program's.</summary>
    public int? Focus { get; set; }
}

/// <summary>One window's place.</summary>
internal sealed class HandoffPlace
{
    public string Workspace { get; set; } = "";
    public string Monitor { get; set; } = "";
    public bool Floating { get; set; }
    /// <summary>0: none, 1: maximized, 2: full screen (Hyprland's numbers).</summary>
    public int Fullscreen { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>An entry of <c>j/clients</c> with its place.</summary>
internal sealed record PlacedClient(string Address, int Pid, string Title, HandoffPlace Place, bool HasFocus);

/// <summary>
/// Puts the windows back where they were after a restart into a new version (<see cref="UpgradeRestart"/>). Wayland has
/// no way for a program to choose its workspace, so this talks to Hyprland, through the socket its own hyprctl uses;
/// elsewhere nothing is saved and the window manager places the windows. The commands are Hyprland's Lua ones (0.55 and
/// later); a compositor that refuses the first one is left alone.
/// <para>The logic takes the request as a function, so it can be tested against a pretend compositor.</para>
/// </summary>
internal static class DesktopPlaces
{
    private const string ClientsRequest = "j/clients", MonitorsRequest = "j/monitors", SpecialPrefix = "special:";
    /// <summary>A tiled window this close to its old size stays as the compositor laid it out.</summary>
    private const int SizeSlack = 2;

    /// <summary>The title window <paramref name="index"/> has until it is in its place: what tells it from the others.</summary>
    public static string Mark(int index) => "erikterm (window " + (index + 1).ToString(CultureInfo.InvariantCulture) + ")";

    // ---- Before the restart -----------------------------------------------------------------------

    /// <summary>The places of this process's windows, which have <paramref name="titles"/>; null when none was found.</summary>
    public static async Task<HandoffDesktop?> CaptureAsync(Func<string, Task<string>> request, int pid, IReadOnlyList<string> titles)
    {
        if (await ReadAsync(request).ConfigureAwait(false) is not { } clients) return null;
        var own = titles.Select(t => Only(clients, pid, t)).ToList();
        if (own.TrueForAll(c => c is null)) return null;
        int focus = own.FindIndex(c => c is { HasFocus: true });
        return new HandoffDesktop
        {
            Windows = own.ConvertAll(c => c?.Place),
            Orders = Orders(clients, own),
            Focus = focus >= 0 ? focus : null,
        };
    }

    private static List<List<string>> Orders(List<PlacedClient> clients, List<PlacedClient?> own)
    {
        var orders = new List<List<string>>();
        foreach (string workspace in own.Where(c => c is not null).Select(c => c!.Place.Workspace).Distinct())
        {
            var tiled = Tiled(clients, workspace);
            // A full-screen window reports the screen's corner, not its place in the row.
            if (tiled.Count < 2 || tiled.Exists(c => c.Place.Fullscreen != 0)) continue;
            orders.Add(tiled.ConvertAll(c => own.IndexOf(c) is var i and >= 0 ? "#" + i.ToString(CultureInfo.InvariantCulture) : c.Address));
        }
        return orders;
    }

    // ---- After it ---------------------------------------------------------------------------------

    /// <summary>
    /// Waits until the windows (titled <see cref="Mark"/>) are on the desktop and puts each in its place: workspace and
    /// monitor, floating, order, size, full screen, and last the keyboard focus. False when the compositor didn't take part.
    /// </summary>
    public static async Task<bool> RestoreAsync(Func<string, Task<string>> request, int pid, HandoffDesktop desktop, int tries, int pauseMs)
    {
        if (await WaitForWindowsAsync(request, pid, desktop, tries, pauseMs).ConfigureAwait(false) is not { } own) return false;
        foreach (var (now, saved) in own.Values)
            if (now.Place.Workspace != saved.Workspace && !await RunAsync(request, Move(now.Address, saved.Workspace)).ConfigureAwait(false)) return false;

        await RestoreMonitorsAsync(request, own).ConfigureAwait(false);
        foreach (var (now, saved) in own.Values) await RestoreFloatingAsync(request, now, saved).ConfigureAwait(false);
        foreach (var order in desktop.Orders) await RestoreOrderAsync(request, own, order).ConfigureAwait(false);
        await RestoreSizesAsync(request, own).ConfigureAwait(false);
        await RestoreFocusAsync(request, pid, own, desktop.Focus).ConfigureAwait(false);
        return true;
    }

    private static async Task<Dictionary<int, (PlacedClient Now, HandoffPlace Saved)>?> WaitForWindowsAsync(
        Func<string, Task<string>> request, int pid, HandoffDesktop desktop, int tries, int pauseMs)
    {
        var found = new Dictionary<int, (PlacedClient, HandoffPlace)>();
        int wanted = desktop.Windows.Count(p => p is not null);
        for (int attempt = 0; attempt < tries && found.Count < wanted; attempt++)
        {
            if (attempt > 0) await Task.Delay(pauseMs).ConfigureAwait(false);
            if (await ReadAsync(request).ConfigureAwait(false) is not { } clients) return null;
            for (int i = 0; i < desktop.Windows.Count; i++)
                if (desktop.Windows[i] is { } saved && Only(clients, pid, Mark(i)) is { } now) found[i] = (now, saved);
        }
        return found.Count > 0 ? found : null; // one that never came doesn't keep the others from their places
    }

    /// <summary>A workspace that was empty meanwhile came back on the current monitor: it goes to its own again.</summary>
    private static async Task RestoreMonitorsAsync(Func<string, Task<string>> request, Dictionary<int, (PlacedClient Now, HandoffPlace Saved)> own)
    {
        if (await ReadAsync(request).ConfigureAwait(false) is not { } clients) return;
        var monitors = ParseMonitors(await request(MonitorsRequest).ConfigureAwait(false)).Values;
        foreach (var saved in own.Values.Select(w => w.Saved).DistinctBy(s => s.Workspace))
        {
            if (saved.Workspace.StartsWith(SpecialPrefix, StringComparison.Ordinal) || !monitors.Contains(saved.Monitor)) continue;
            if (clients.Exists(c => c.Place.Workspace == saved.Workspace && c.Place.Monitor != saved.Monitor))
                await RunAsync(request, $"hl.dsp.workspace.move({{ workspace = {Quote(saved.Workspace)}, monitor = {Quote(saved.Monitor)} }})").ConfigureAwait(false);
        }
    }

    private static async Task RestoreFloatingAsync(Func<string, Task<string>> request, PlacedClient now, HandoffPlace saved)
    {
        if (now.Place.Floating != saved.Floating)
            await RunAsync(request, OnWindow("float", now.Address, $"action = \"{(saved.Floating ? "on" : "off")}\"")).ConfigureAwait(false);
        if (!saved.Floating || saved.Fullscreen != 0) return;
        await RunAsync(request, OnWindow("resize", now.Address, Point(saved.Width, saved.Height))).ConfigureAwait(false);
        await RunAsync(request, OnWindow("move", now.Address, Point(saved.X, saved.Y))).ConfigureAwait(false);
    }

    /// <summary>Swaps the workspace's tiled windows until they are in <paramref name="order"/>; closed and new ones don't count.</summary>
    private static async Task RestoreOrderAsync(Func<string, Task<string>> request, Dictionary<int, (PlacedClient Now, HandoffPlace Saved)> own, List<string> order)
    {
        var addresses = order.ConvertAll(entry => Address(entry, own));
        string? workspace = order.Select(e => Index(e) is { } i && own.TryGetValue(i, out var w) ? w.Saved.Workspace : null).FirstOrDefault(w => w is not null);
        if (workspace is null || await ReadAsync(request).ConfigureAwait(false) is not { } clients) return;
        var current = Tiled(clients, workspace).Select(c => c.Address).Where(addresses.Contains).ToList();
        var wanted = addresses.Where(a => a is not null && current.Contains(a)).Select(a => a!).ToList();
        for (int i = 0; i < wanted.Count; i++)
        {
            if (current[i] == wanted[i]) continue;
            if (!await RunAsync(request, OnWindow("swap", wanted[i], $"target = {Quote("address:" + current[i])}")).ConfigureAwait(false)) return;
            current[current.IndexOf(wanted[i])] = current[i];
            current[i] = wanted[i];
        }
    }

    private static async Task RestoreSizesAsync(Func<string, Task<string>> request, Dictionary<int, (PlacedClient Now, HandoffPlace Saved)> own)
    {
        foreach (var (window, saved) in own.Values)
        {
            // Asked for again each time: resizing one tiled window changes its neighbours.
            if (await ReadAsync(request).ConfigureAwait(false) is not { } clients || clients.Find(c => c.Address == window.Address)?.Place is not { } now) continue;
            if (saved.Fullscreen != 0)
            {
                string mode = saved.Fullscreen == 1 ? "maximized" : "fullscreen";
                if (now.Fullscreen != saved.Fullscreen)
                    await RunAsync(request, OnWindow("fullscreen", window.Address, $"mode = \"{mode}\", action = \"set\"")).ConfigureAwait(false);
            }
            else if (!saved.Floating && (Math.Abs(now.Width - saved.Width) > SizeSlack || Math.Abs(now.Height - saved.Height) > SizeSlack))
                await RunAsync(request, OnWindow("resize", window.Address, Point(saved.Width, saved.Height))).ConfigureAwait(false);
        }
    }

    /// <summary>The window that had the keyboard gets it back, unless another program has it by now.</summary>
    private static async Task RestoreFocusAsync(Func<string, Task<string>> request, int pid, Dictionary<int, (PlacedClient Now, HandoffPlace Saved)> own, int? focus)
    {
        if (focus is not { } index || !own.TryGetValue(index, out var window)) return;
        if (await ReadAsync(request).ConfigureAwait(false) is not { } clients || clients.Exists(c => c.HasFocus && c.Pid != pid)) return;
        if (!clients.Exists(c => c.HasFocus && c.Address == window.Now.Address))
            await RunAsync(request, $"hl.dsp.focus({{ window = {Quote("address:" + window.Now.Address)} }})").ConfigureAwait(false);
    }

    // ---- Windows in the answers -------------------------------------------------------------------

    /// <summary>The process's window with this title; null when there is none or more than one.</summary>
    private static PlacedClient? Only(List<PlacedClient> clients, int pid, string title)
    {
        var matches = clients.FindAll(c => c.Pid == pid && c.Title == title);
        return matches.Count == 1 ? matches[0] : null;
    }

    private static List<PlacedClient> Tiled(List<PlacedClient> clients, string workspace) =>
        [.. clients.Where(c => !c.Place.Floating && c.Place.Workspace == workspace).OrderBy(c => c.Place.X).ThenBy(c => c.Place.Y)];

    private static int? Index(string entry) =>
        entry.StartsWith('#') && int.TryParse(entry.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int i) ? i : null;

    private static string? Address(string entry, Dictionary<int, (PlacedClient Now, HandoffPlace Saved)> own)
    {
        if (Index(entry) is not { } index) return entry;
        return own.TryGetValue(index, out var window) ? window.Now.Address : null;
    }

    // ---- Commands ---------------------------------------------------------------------------------

    private static string Move(string address, string workspace) => OnWindow("move", address, $"workspace = {Quote(workspace)}, follow = false");

    private static string OnWindow(string command, string address, string arguments) =>
        $"hl.dsp.window.{command}({{ {arguments}, window = {Quote("address:" + address)} }})";

    private static string Point(int x, int y) => string.Create(CultureInfo.InvariantCulture, $"x = {x}, y = {y}");

    private static async Task<bool> RunAsync(Func<string, Task<string>> request, string command) =>
        (await request("dispatch " + command).ConfigureAwait(false)).Trim() == "ok";

    /// <summary>A Lua string: a workspace's name can hold anything.</summary>
    public static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2).Append('"');
        foreach (char c in text)
        {
            if (c is '"' or '\\') quoted.Append('\\').Append(c);
            else if (char.IsControl(c)) quoted.Append(CultureInfo.InvariantCulture, $"\\u{{{(int)c:x}}}");
            else quoted.Append(c);
        }
        return quoted.Append('"').ToString();
    }

    // ---- Parsing ----------------------------------------------------------------------------------

    private static async Task<List<PlacedClient>?> ReadAsync(Func<string, Task<string>> request) =>
        ParseClients(await request(ClientsRequest).ConfigureAwait(false), ParseMonitors(await request(MonitorsRequest).ConfigureAwait(false)));

    /// <summary>The windows on the desktop from <c>j/clients</c>; null when the text isn't that. One that lacks a field is left out.</summary>
    public static List<PlacedClient>? ParseClients(string json, IReadOnlyDictionary<int, string> monitors)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, HyprlandWorkspaces.JsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            return [.. doc.RootElement.EnumerateArray().Select(e => ReadClient(e, monitors)).OfType<PlacedClient>()];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PlacedClient? ReadClient(JsonElement e, IReadOnlyDictionary<int, string> monitors)
    {
        if (HyprlandWorkspaces.ReadClient(e) is not { Mapped: true } client || HyprlandWorkspaces.ReadString(e, "address") is not { Length: > 0 } address) return null;
        if (ReadPair(e, "at") is not { } at || ReadPair(e, "size") is not { } size) return null;
        var place = new HandoffPlace
        {
            Workspace = Selector(client.Workspace),
            Monitor = monitors.GetValueOrDefault(HyprlandWorkspaces.ReadInt(e, "monitor") ?? -1, ""),
            Floating = e.TryGetProperty("floating", out var floating) && floating.ValueKind == JsonValueKind.True,
            Fullscreen = HyprlandWorkspaces.ReadInt(e, "fullscreen") ?? 0,
            X = at.X, Y = at.Y, Width = size.X, Height = size.Y,
        };
        return new PlacedClient(address, client.Pid, client.Title, place, HyprlandWorkspaces.ReadInt(e, "focusHistoryID") == 0);
    }

    /// <summary>How Hyprland's commands name the workspace: "3", "name:dev", "special:notes".</summary>
    private static string Selector(HyprlandWorkspace workspace)
    {
        if (workspace.Id > 0) return workspace.Id.ToString(CultureInfo.InvariantCulture);
        return workspace.Name.StartsWith(SpecialPrefix, StringComparison.Ordinal) ? workspace.Name : "name:" + workspace.Name;
    }

    private static (int X, int Y)? ReadPair(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 2) return null;
        return v[0].ValueKind == JsonValueKind.Number && v[1].ValueKind == JsonValueKind.Number && v[0].TryGetInt32(out int x) && v[1].TryGetInt32(out int y) ? (x, y) : null;
    }

    private static Dictionary<int, string> ParseMonitors(string json)
    {
        var names = new Dictionary<int, string>();
        try
        {
            using var doc = JsonDocument.Parse(json, HyprlandWorkspaces.JsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return names;
            foreach (var m in doc.RootElement.EnumerateArray())
                if (m.ValueKind == JsonValueKind.Object && HyprlandWorkspaces.ReadInt(m, "id") is { } id && HyprlandWorkspaces.ReadString(m, "name") is { } name) names[id] = name;
        }
        catch (JsonException) { /* no names: the windows go to their workspaces, wherever those are */ }
        return names;
    }
}
