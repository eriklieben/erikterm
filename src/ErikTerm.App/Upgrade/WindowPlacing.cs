using System.Net.Sockets;
using ErikTerm.App.Notifications;

namespace ErikTerm.App.Upgrade;

/// <summary>What <see cref="WindowPlacing"/> needs from a window.</summary>
internal interface IPlacedWindow
{
    /// <summary>The title the compositor has for the window.</summary>
    string CompositorTitle { get; }
    /// <summary>The window is on its way out: its title no longer matters.</summary>
    bool CloseRequested { get; }
    /// <summary>Gives the compositor another title, until <see cref="ReleaseTitle"/>.</summary>
    void HoldTitle(string title);
    void ReleaseTitle();
}

/// <summary>
/// The process's side of <see cref="DesktopPlaces"/>: which windows, the compositor's socket, and the titles that tell
/// the windows apart meanwhile. Off Hyprland it does nothing. A failure never stops the restart: the windows then open
/// where the compositor puts them.
/// </summary>
/// <param name="socketPath">The compositor's socket; null off Hyprland.</param>
/// <param name="sendTitles">Sends the new titles to the compositor (SDL keeps them until it handles its events).</param>
internal sealed class WindowPlacing(string? socketPath, Action sendTitles)
{
    private const int RestoreTimeoutMs = 6000;
    private const int CaptureTries = 10, RestoreTries = 200, PauseMs = 20;

    /// <summary>How long the restart waits for the places at most.</summary>
    public int CaptureTimeoutMs { get; init; } = 400;

    private IReadOnlyList<IPlacedWindow>? _marked;
    private Task? _restoring;

    /// <summary>The places of <paramref name="windows"/>, just before the restart; null when they can't be told. Main thread.</summary>
    public HandoffDesktop? Capture(IReadOnlyList<IPlacedWindow> windows)
    {
        if (socketPath is null || windows.Count == 0) return null;
        var titles = windows.Select(w => w.CompositorTitle).ToList();
        bool marked = titles.Distinct().Count() < titles.Count;
        if (marked) titles = Mark(windows); // two shells in the same folder: for a moment every window has a title of its own
        try
        {
            return Task.Run(() => AskAsync(socketPath, titles, marked ? CaptureTries : 1)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (IsNoAnswer(ex))
        {
            return null;
        }
        finally
        {
            if (marked) foreach (var w in windows) w.ReleaseTitle(); // the restart may still be called off
        }
    }

    private List<string> Mark(IReadOnlyList<IPlacedWindow> windows)
    {
        var marks = Enumerable.Range(0, windows.Count).Select(DesktopPlaces.Mark).ToList();
        for (int i = 0; i < windows.Count; i++) windows[i].HoldTitle(marks[i]);
        sendTitles();
        return marks;
    }

    /// <summary>Asks until every window is found: new titles take a moment to arrive.</summary>
    private async Task<HandoffDesktop?> AskAsync(string socketPath, List<string> titles, int tries)
    {
        using var cts = new CancellationTokenSource(CaptureTimeoutMs);
        HandoffDesktop? desktop = null;
        for (int i = 0; i < tries && (desktop is null || desktop.Windows.Contains(null)); i++)
        {
            if (i > 0) await Task.Delay(PauseMs, cts.Token).ConfigureAwait(false);
            desktop = await DesktopPlaces.CaptureAsync(r => HyprlandWorkspaces.RequestAsync(socketPath, r, cts.Token), Environment.ProcessId, titles).ConfigureAwait(false);
        }
        return desktop;
    }

    /// <summary>The title window <paramref name="index"/> of the handoff opens with; null when it won't be moved.</summary>
    public string? MarkFor(HandoffDesktop? desktop, int index) =>
        socketPath is not null && desktop is not null && index < desktop.Windows.Count && desktop.Windows[index] is not null ? DesktopPlaces.Mark(index) : null;

    /// <summary>Starts moving the reopened windows, off the main thread; <paramref name="wake"/> when it is done.</summary>
    public void Restore(HandoffDesktop? desktop, IReadOnlyList<IPlacedWindow> marked, Action wake)
    {
        if (socketPath is null || desktop is null || marked.Count == 0) return;
        _marked = marked;
        _restoring = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(RestoreTimeoutMs);
            try
            {
                bool placed = await DesktopPlaces.RestoreAsync(r => HyprlandWorkspaces.RequestAsync(socketPath, r, cts.Token),
                    Environment.ProcessId, desktop, RestoreTries, PauseMs).ConfigureAwait(false);
                if (!placed) await Console.Error.WriteLineAsync("erikterm: the windows couldn't be put back on their workspaces").ConfigureAwait(false);
            }
            catch (Exception ex) when (IsNoAnswer(ex))
            {
                await Console.Error.WriteLineAsync($"erikterm: the windows couldn't all be put back: {ex.Message}").ConfigureAwait(false);
            }
        }).ContinueWith(_ => wake(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Hook from the event loop: once the windows are in their places they get their own titles.</summary>
    public void Tick()
    {
        if (_restoring is not { IsCompleted: true }) return;
        _restoring = null;
        foreach (var w in _marked ?? []) if (!w.CloseRequested) w.ReleaseTitle();
        _marked = null;
    }

    private static bool IsNoAnswer(Exception ex) => ex is SocketException or IOException or OperationCanceledException;
}
