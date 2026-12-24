using System.Security.Cryptography;
using System.Text;

namespace ErikTerm.Core;

/// <summary>
/// The key of the pane's own shell. Whoever starts the shell puts a random key in its environment
/// (<see cref="Terminal.TrustShellKey"/>), and the shell integration sends it back as a <c>key=</c> parameter with what it
/// reports: the command line (OSC 133;C) and the directory (OSC 7). Anything printed in the pane can send those
/// sequences, a file shown with cat or a remote host as much as the shell, so only a report that carries the key is
/// taken as the shell's own word. The key is compared in constant time, is never part of what the terminal keeps or
/// answers, and without one nothing is trusted.
/// </summary>
internal sealed class ShellKey
{
    private static ReadOnlySpan<byte> Parameter => "key="u8;

    private byte[]? _key;

    public void Set(string? key) => _key = key is { Length: > 0 } ? Encoding.UTF8.GetBytes(key) : null;

    /// <summary>Whether <paramref name="parameter"/> is <c>key=</c> with this pane's key.</summary>
    public bool Matches(ReadOnlySpan<byte> parameter) =>
        _key is { } key && parameter.StartsWith(Parameter) && CryptographicOperations.FixedTimeEquals(parameter[Parameter.Length..], key);

    /// <summary>
    /// Whether an OSC 133 mark's parameters hold the key. It has to come before a raw <c>cmdline=</c>, whose text runs to
    /// the end of the sequence and may hold anything, a <c>;key=</c> included.
    /// </summary>
    public bool InMark(ReadOnlySpan<byte> arg)
    {
        if (_key is null) return false;
        foreach (var range in arg.Split((byte)';'))
        {
            var p = arg[range];
            if (p.StartsWith("cmdline="u8)) return false;
            if (Matches(p)) return true;
        }
        return false;
    }

    /// <summary>
    /// Takes a trailing <c>;key=…</c> off an OSC 7 report, so the key is never kept with the directory. True when it
    /// was this pane's key.
    /// </summary>
    public bool TakeFromEnd(ref ReadOnlySpan<byte> report)
    {
        int at = report.LastIndexOf(";key="u8);
        if (at < 0) return false;
        bool ours = Matches(report[(at + 1)..]);
        report = report[..at];
        return ours;
    }
}
