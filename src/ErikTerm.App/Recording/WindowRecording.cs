using System.Text;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ipc;
using ErikTerm.App.Panes;
using ErikTerm.App.Rendering;
using ErikTerm.App.Ui;
using ErikTerm.App.Windowing;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;
using ErikTerm.Ui.Recording;

namespace ErikTerm.App.Recording;

/// <summary>
/// Recording a pane to an asciicast v2 file (Start Recording Pane / Stop Recording, ToggleRecording), and playing
/// recordings back in a tab (Play Recording…, <c>erikterm play</c>). The recording starts with a snapshot of the
/// screen, then takes the program's output as the reader thread reads it (Panes/Pane.cs hands it to
/// <see cref="CastRecorder"/>, which writes on a thread of its own). A red "● REC 0:42" pill marks the pane; a click
/// on it stops. The first recording of a session asks first: everything the pane prints ends up in the file.
/// </summary>
internal sealed class WindowRecording(IWindowHost window, Lock gate, Toasts toasts)
{
    private const string PrivacyBarKey = "recording-privacy";
    private const uint RecordRed = 0xE5484D;

    /// <summary>The privacy note was answered with Start this session (process-wide: one per session, not per window).</summary>
    private static bool _privacyAcknowledged;

    /// <summary>The warning was answered with Start: it isn't shown again in this process.</summary>
    private static void AcknowledgePrivacy() => _privacyAcknowledged = true;

    private readonly List<(RectF Rect, Pane Pane)> _pills = [];
    private bool _overPill;
    private long _shownSecond = -1;

    private static long Now => Environment.TickCount64;

    // ---- Commands -------------------------------------------------------------------------------

    public void AddCommands(List<Command> list)
    {
        bool recording = window.Focused.Recorder is not null;
        var toggle = new ActionSpec("ToggleRecording", null);
        list.Add(new Command
        {
            Id = "ToggleRecording", Category = "Pane", Title = recording ? "Stop Recording" : "Start Recording Pane",
            Detail = recording ? null : "asciicast .cast file", Icon = RecordIcon, Action = toggle, Shortcut = window.ShortcutFor(toggle),
        });
        var play = new ActionSpec("PlayRecording", null);
        list.Add(new Command { Id = "PlayRecording", Category = "Pane", Title = "Play Recording…", Icon = PlayIcon, Action = play, Shortcut = window.ShortcutFor(play) });
    }

    /// <summary>Codicons "record" and "play".</summary>
    private const int RecordIcon = 0xEBA7, PlayIcon = 0xEB2C;

    /// <summary>ToggleRecording: stops the focused pane's recording, or starts one (after the privacy note, once per session).</summary>
    public void Toggle()
    {
        var pane = window.Focused;
        if (pane.Recorder is not null) { Stop(pane); return; }
        if (pane.Exited) { window.Toast(ToastKind.Info, "Nothing to record", "The pane's program has exited"); return; }
        if (_privacyAcknowledged) { Start(pane); return; }
        window.InfoBar.Show(new InfoBarMessage
        {
            Key = PrivacyBarKey, Tone = InfoBarTone.Warning, Icon = Icons.Warning,
            Text = "Recording saves everything this pane prints,",
            Detail = "including anything secret that shows up on screen" + (window.Settings.RecordingInput ? ", and what you type (recording_input)" : ""),
            Buttons =
            [
                new InfoBarButton("Start Recording", () => { AcknowledgePrivacy(); ClosePrivacyBar(); if (!pane.Exited) Start(pane); }, primary: true),
                new InfoBarButton("Cancel", ClosePrivacyBar),
            ],
            Dismissed = ClosePrivacyBar,
        }, window.Theme, Now);
        window.Redraw();
    }

    private void ClosePrivacyBar()
    {
        window.InfoBar.Remove(PrivacyBarKey, Now);
        window.Redraw();
    }

    /// <summary>The folder recordings go to: recording_folder, else the videos folder's erikterm/, else ~/erikterm-recordings.</summary>
    public static string Folder(Settings settings) => settings.RecordingFolder ?? DefaultFolder();

    private static string DefaultFolder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return RecordingFiles.DefaultFolder(home, VideosFolder(home), Directory.Exists);
    }

    /// <summary>The platform's videos folder: XDG_VIDEOS_DIR on Linux, Movies on macOS, the Videos known folder on Windows.</summary>
    private static string? VideosFolder(string home)
    {
        if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Movies");
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(home, ".config");
        try
        {
            string dirs = Path.Combine(config, "user-dirs.dirs");
            if (File.Exists(dirs) && RecordingFiles.VideosFolderFromUserDirs(File.ReadAllText(dirs), home) is { } v) return v;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the default below */ }
        return Path.Combine(home, "Videos");
    }

    private void Start(Pane pane)
    {
        if (pane.Recorder is not null) return;
        var settings = window.Settings;
        string folder = Folder(settings);
        string title;
        int cols, rows;
        string termName;
        lock (gate) (title, cols, rows, termName) = (PaneTitle(pane), pane.Term.Columns, pane.Term.Rows, pane.Term.TerminalName);
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["TERM"] = termName };
        if ((pane.LaunchArgv.FirstOrDefault() ?? Environment.GetEnvironmentVariable("SHELL")) is { Length: > 0 } shell) env["SHELL"] = shell; // the pane's program, as $SHELL would be in it
        var header = new CastHeader
        {
            Width = cols, Height = rows, Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Title = title, Env = env,
        };
        var options = new CastRecorderOptions
        {
            RecordInput = settings.RecordingInput,
            IdleTimeLimit = settings.RecordingIdleLimit > 0 ? settings.RecordingIdleLimit : null,
        };
        CastRecorder recorder;
        try
        {
            RecordingFiles.CreateFolder(folder);
            string path = RecordingFiles.UniquePath(folder, RecordingFiles.FileName(DateTime.Now, title), p => File.Exists(p) || Directory.Exists(p));
            recorder = CastRecorder.Create(path, header, options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            window.Toast(ToastKind.Error, "Couldn't start recording", ex.Message);
            return;
        }
        lock (gate)
        {
            // The screen as it is now, then everything the program writes after it (the reader hands output over under this lock).
            recorder.Output(Encoding.UTF8.GetBytes(ScreenSnapshot(pane.Term)));
            pane.Recorder = recorder;
        }
        pane.RecordingSince = Now;
        _shownSecond = -1;
        window.Redraw();
    }

    private static string PaneTitle(Pane pane) =>
        pane.Term.Title is { Length: > 0 } t && t != "erikterm" ? t : pane.Label;

    /// <summary>Escape sequences that draw <paramref name="term"/>'s screen as it is: each row with its colours, then the cursor.</summary>
    internal static string ScreenSnapshot(Terminal term)
    {
        var sb = new StringBuilder("\e[0m\e[H\e[2J");
        for (int r = 0; r < term.Rows; r++)
        {
            string row = TextExport.WithEscapes(term, r, r).TrimEnd('\n');
            if (row.Length == 0) continue;
            sb.Append("\e[").Append(r + 1).Append(";1H").Append(row).Append("\e[0m");
        }
        sb.Append("\e[").Append(term.CursorY + 1).Append(';').Append(term.CursorX + 1).Append('H');
        if (!term.CursorVisible) sb.Append("\e[?25l");
        return sb.ToString();
    }

    /// <summary>Stops <paramref name="pane"/>'s recording; a toast with Open Folder and Play once the file is complete.</summary>
    public void Stop(Pane pane)
    {
        if (pane.Recorder is not { } recorder) return;
        pane.Recorder = null;
        window.Redraw();
        var finished = recorder.StopAsync();
        finished.ContinueWith(t => window.Post(() => Stopped(t.Result)), TaskScheduler.Default);
        window.Wake();
    }

    private void Stopped(CastRecordingResult result)
    {
        if (result.Path is not { } path) return;
        if (result.Error is { } error)
        {
            window.Toast(ToastKind.Error, "The recording couldn't be saved completely", error);
            return;
        }
        string detail = Path.GetFileName(path) + " · " + PlayerTitle.Clock(result.Duration.TotalSeconds);
        if (result.DroppedBytes > 0) detail += $" · {result.DroppedBytes / 1024} KB dropped (the disk couldn't keep up)";
        toasts.Show(result.DroppedBytes > 0 ? ToastKind.Error : ToastKind.Success, "Recording saved", detail, window.Theme, Now,
            ("Play", () => Play(path)), ("Open Folder", () => OpenFolder(Path.GetDirectoryName(path)!)));
        window.Redraw();
    }

    private void OpenFolder(string folder)
    {
        if (ToolRunner.Launch([LinkOpener.SystemOpener(), folder]) is { } error)
            window.Toast(ToastKind.Error, "Couldn't open the folder", error);
    }

    /// <summary>A new tab running <c>erikterm play FILE</c>.</summary>
    public void Play(string path)
    {
        if (Environment.ProcessPath is not { } self) return;
        if (window.SpawnToolTab([self, "play", path], Path.GetDirectoryName(path) ?? ".", "Couldn't play the recording") is not { } tab) return;
        tab.CustomTitle = "▶ " + Path.GetFileNameWithoutExtension(path); // the window title (the player's OSC 2) says where it is
        tab.TransientTitle = true; // names this tab's program, not a place to come back to
        window.Redraw();
    }

    /// <summary>PlayRecording: the recordings in the folder, newest first, in the palette.</summary>
    public void OpenPicker(Action<List<Command>, CommandPalette.Options> open)
    {
        string folder = Folder(window.Settings);
        FileInfo[] files;
        try
        {
            files = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("*.cast").OrderByDescending(f => f.LastWriteTimeUtc).ToArray() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            window.Toast(ToastKind.Error, "Couldn't list the recordings", ex.Message);
            return;
        }
        if (files.Length == 0)
        {
            window.Toast(ToastKind.Info, "No recordings yet", $"Start Recording Pane saves them in {folder}");
            return;
        }
        var list = files.Select(f => new Command
        {
            Id = "play:" + f.FullName, Category = "Play", Title = Path.GetFileNameWithoutExtension(f.Name), Icon = PlayIcon,
            Detail = $"{f.LastWriteTime:yyyy-MM-dd HH:mm} · {Size(f.Length)}", Run = () => Play(f.FullName),
        }).ToList();
        open(list, new CommandPalette.Options { Placeholder = "Play a recording…", Noun = list.Count == 1 ? "recording" : "recordings" });
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    // ---- Each frame -------------------------------------------------------------------------------

    /// <summary>Hook from Tick: a recorded pane whose program exited stops; the pills' clocks move once a second.</summary>
    public void Tick(long now)
    {
        foreach (var pane in window.Layout.LeafList)
        {
            if (pane.Recorder is null) continue;
            if (pane.Exited) { Stop(pane); continue; }
            long second = (now - pane.RecordingSince) / 1000;
            if (second != _shownSecond)
            {
                _shownSecond = second;
                window.Redraw();
            }
        }
    }

    /// <summary>When the pill's clock next changes (int.MaxValue: nothing is recording here).</summary>
    public int WakeMs(long now)
    {
        int wake = int.MaxValue;
#pragma warning disable S3267 // asked on every wake-up of the window's loop: no LINQ iterator or closure here
        foreach (var pane in window.Layout.LeafList)
            if (pane.Recorder is not null) wake = Math.Min(wake, (int)(1000 - (now - pane.RecordingSince) % 1000));
#pragma warning restore S3267
        return wake;
    }

    /// <summary>Hook from DrawOverlays: "● REC 0:42" at the top right of every recorded pane on screen.</summary>
    public void Draw(DrawList dl, Theme theme, long now)
    {
        _pills.Clear();
        var visible = window.VisiblePanes();
        for (int i = 0; i < visible.Count; i++)
        {
            var pane = visible[i];
            if (pane.Recorder is null) continue;
            DrawPill(dl, theme, pane, pane.Rect.Value(now), now);
        }
    }

    private void DrawPill(DrawList dl, Theme theme, Pane pane, RectF r, long now)
    {
        string label = "REC " + PlayerTitle.Clock((now - pane.RecordingSince) / 1000.0);
        float px = theme.UiPx * 0.8f;
        var m = dl.MetricsFor(px);
        float h = MathF.Round(m.Height + theme.S(8));
        float dot = px * 0.9f;
        float w = MathF.Round(theme.S(9) + dot + theme.S(5) + dl.Measure(label, px, FontStyle.Bold) + theme.S(10));
        if (w > r.W - theme.S(16) || r.H < theme.S(40)) return;
        var pill = new RectF(MathF.Round(r.Right - w - theme.S(10)), MathF.Round(r.Y + theme.S(8)), w, h);
        _pills.Add((pill, pane));
        dl.Shadow(pill.Offset(0, theme.S(2)), h / 2, theme.S(6), 0.25f);
        dl.Panel(pill, h / 2, RecordRed, 0.95f, Colors.Mix(RecordRed, 0x000000, 0.3f), 1);
        float x = pill.X + theme.S(9), b = MathF.Round(pill.Y + (h - m.Height) / 2 + m.Ascender);
        x += dl.Text("●", x, b, dot, 0xFFFFFF, 1) + theme.S(5);
        dl.Text(label, x, b, px, 0xFFFFFF, 1, FontStyle.Bold);
    }

    /// <summary>Hook from OnMouseMove: the pills are buttons.</summary>
    public bool MouseMove(float x, float y)
    {
        bool over = false;
        for (int i = 0; i < _pills.Count; i++) over |= _pills[i].Rect.Contains(x, y);
        if (over) window.SetCursor(window.CursorPointer);
        else if (_overPill) window.SetCursor(window.CursorDefault);
        _overPill = over;
        return over;
    }

    /// <summary>Hook from OnMouseDown: a click on a pill stops that pane's recording.</summary>
    public bool MouseDown(float x, float y)
    {
        for (int i = 0; i < _pills.Count; i++)
        {
            if (!_pills[i].Rect.Contains(x, y)) continue;
            Stop(_pills[i].Pane);
            return true;
        }
        return false;
    }
}
