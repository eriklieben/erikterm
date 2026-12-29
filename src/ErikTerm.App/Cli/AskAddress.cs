using System.Globalization;

namespace ErikTerm.App.Cli;

/// <summary>Where an <see cref="AskServer"/> is: its port and the secret in its path.</summary>
internal sealed record AskSpot(int Port, string Token);

/// <summary>
/// The address of the last page a pane's program had answered, kept in erikterm's private runtime folder. Its next page
/// takes the same one, so the browser tab the user answered in, which looks there for a while, shows it. Used once.
/// </summary>
/// <param name="socket">The instance's, as each numbers its own panes.</param>
internal sealed class AskAddress(string folder, string socket, TimeProvider time)
{
    /// <summary>As long as the page looks (ask.js).</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromHours(2);

    private string PathOf(int pane) => Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"ask-{Path.GetFileNameWithoutExtension(socket)}-{pane}"));

    public void Keep(int? pane, AskSpot spot)
    {
        if (pane is not { } id) return;
        try
        {
            string path = PathOf(id);
            File.WriteAllText(path, string.Create(CultureInfo.InvariantCulture, $"{spot.Port} {spot.Token}"));
            File.SetLastWriteTimeUtc(path, time.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next page gets an address of its own */ }
    }

    public AskSpot? Take(int? pane)
    {
        if (pane is not { } id) return null;
        string path = PathOf(id);
        try
        {
            if (!File.Exists(path)) return null;
            bool old = time.GetUtcNow() - File.GetLastWriteTimeUtc(path) > Kept;
            string[] parts = File.ReadAllText(path).Split(' ');
            File.Delete(path);
            return !old && parts is [var port, { Length: 32 } token] && token.All(char.IsAsciiHexDigitLower) && ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out ushort number) && number > 0
                ? new AskSpot(number, token) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
