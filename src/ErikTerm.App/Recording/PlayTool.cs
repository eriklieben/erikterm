using System.Diagnostics;
using System.Text;
using ErikTerm.Pty;
using ErikTerm.Ui.Recording;

namespace ErikTerm.App.Recording;

/// <summary>
/// <c>erikterm play FILE.cast</c>: plays an asciicast v2 recording (erikterm's or asciinema's) in the terminal it runs
/// in, by writing the recorded output with its timing. Space pauses, ← and → seek 5 seconds, + and - change the speed,
/// q quits. The recording owns the whole screen, so the player shows where it is in the window title (OSC 2) rather
/// than on a line of its own. The terminal is never resized: a recording of another size says so in the title.
/// </summary>
internal static class PlayTool
{
    public const string Usage = """
        usage: erikterm play <file.cast>
          plays an asciicast v2 recording (erikterm's or asciinema's) in this terminal
          keys: space pause/resume · ←/→ seek 5 s · +/- speed · q quit
        """;

    private const double SeekSeconds = 5;
    private const int WriteBatchChars = 32 * 1024;

    public static int Start(string[] args)
    {
        if (args is ["-h" or "--help"]) { Console.WriteLine(Usage); return 0; }
        if (args.Length != 1)
        {
            Console.Error.WriteLine($"erikterm play: expected one recording\n{Usage}");
            return 2;
        }
        CastFile cast;
        try
        {
            cast = CastFile.Load(args[0]);
        }
        catch (CastFormatException ex)
        {
            Console.Error.WriteLine($"erikterm play: {args[0]}: {ex.Message}");
            return 1;
        }
        var console = ConsoleTerminal.TryOpen(out string? error);
        if (console is null)
        {
            Console.Error.WriteLine($"erikterm play: {error}");
            return 2;
        }
        using (console)
        {
            console.EnterRawMode();
            try
            {
                Play(console, cast, Path.GetFileNameWithoutExtension(args[0]));
            }
            finally
            {
                console.Write("\ec"u8); // whatever modes the recording left on (mouse, keyboard protocol, alternate screen)
                console.Restore();
            }
        }
        return 0;
    }

    private static void Play(ConsoleTerminal console, CastFile cast, string name)
    {
        var playback = new CastPlayback(cast.Events, cast.Header.IdleTimeLimit);
        var (cols, rows) = console.Size();
        string? sizeNote = PlayerTitle.SizeNote(cast.Header.Width, cast.Header.Height, cols, rows);
        var clock = Stopwatch.StartNew();
        double last = 0;
        string shownTitle = "";
        var buffer = new byte[4096];

        Write(console, playback, playback.SeekTo(0)); // a clean screen, then whatever is at 0:00
        while (true)
        {
            double now = clock.Elapsed.TotalSeconds;
            Write(console, playback, playback.Advance(now - last));
            last = now;
            string title = PlayerTitle.Format(name, playback, sizeNote);
            if (title != shownTitle)
            {
                console.Write(Encoding.UTF8.GetBytes("\e]2;" + title.Replace('\a', ' ').Replace('\e', ' ') + "\a"));
                shownTitle = title;
            }

            // Sleep until the next event, or a second for the title's clock, or a key.
            int timeout = playback.SecondsUntilNext is { } due ? (int)Math.Clamp(Math.Ceiling(due * 1000), 0, 1000) : 1000;
            int n = console.Read(buffer, timeout);
            if (n < 0) return; // the terminal went away
            if (n == 0) continue;
            foreach (var key in PlayerKeys.Parse(buffer.AsSpan(0, n)))
            {
                switch (key)
                {
                    case PlayerKey.Quit: return;
                    case PlayerKey.PauseResume: playback.TogglePause(); break;
                    case PlayerKey.Faster: playback.Faster(); break;
                    case PlayerKey.Slower: playback.Slower(); break;
                    case PlayerKey.Back: Write(console, playback, playback.Seek(-SeekSeconds)); break;
                    case PlayerKey.Forward: Write(console, playback, playback.Seek(SeekSeconds)); break;
                }
                shownTitle = ""; // say so at once
            }
        }
    }

    /// <summary>Writes a step's output (after a reset when it seeks back), in batches so a long seek doesn't build one huge string.</summary>
    private static void Write(ConsoleTerminal console, CastPlayback playback, PlaybackStep step)
    {
        if (step.Reset) console.Write("\ec"u8);
        var sb = new StringBuilder();
        for (int i = step.From; i < step.To; i++)
        {
            sb.Append(playback.Output(i));
            if (sb.Length < WriteBatchChars && i + 1 < step.To) continue;
            console.Write(Encoding.UTF8.GetBytes(sb.ToString()));
            sb.Clear();
        }
    }
}
