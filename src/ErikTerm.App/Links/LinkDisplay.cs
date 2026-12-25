using System.Globalization;
using System.Text;

namespace ErikTerm.App;

/// <summary>
/// A link target as the hover hint and the "Opening link" toast show it, on one line. A hyperlink's text says nothing
/// about where it goes, so the hint is the only place to see that, and a target can be made to look like another one:
/// <list type="bullet">
/// <item>a long one cut at the end shows only its start, which the sender picks: here the middle is cut, and the scheme
/// and the host are always there. Of a host too long to show, the end stays whole: the name that was registered and
/// the top-level domain, which is who the link goes to (<see cref="RegisteredEnd"/>);</item>
/// <item>a port can be written with any number of zeros in front, which would fill the room the name needs: it is
/// shown as the number it is;</item>
/// <item><c>https://bank.example@other.example/</c> goes to other.example, the part before the <c>@</c> being a user
/// name: the host comes first and the user name follows as <c>(user: …)</c>;</item>
/// <item>a host with letters from another script can look like a well-known name: it is shown the way it goes over
/// the wire, <c>xn--…</c>;</item>
/// <item>characters that show nothing or reorder the text around them are shown as their <c>%XX</c> bytes.</item>
/// </list>
/// The host is found the way a browser finds it for http, https and ftp (any number of slashes, a backslash counts
/// as one), since that is where the link is handed to. Pure string logic.
/// </summary>
/// <param name="Scheme">With its separator: <c>https://</c>, <c>mailto:</c>; empty when the text has none.</param>
/// <param name="Host">The host a program would connect to, in ASCII, with its port; empty when the link names none.</param>
/// <param name="Rest">What follows: the path, query and fragment.</param>
/// <param name="User">The user name (and password) before an <c>@</c> in front of the host, or null.</param>
internal readonly record struct LinkDisplay(string Scheme, string Host, string Rest, string? User)
{
    /// <summary>Longest user name shown; a longer one is cut in the middle (it is there to be noticed, not read).</summary>
    private const int MaxUser = 24;

    /// <summary>More of a target than any hint has room for: a longer rest loses its middle before it is measured.</summary>
    private const int MaxRest = 512;

    private const string Ellipsis = "…";

    public static LinkDisplay Of(string uri)
    {
        uri = uri.Trim();
        if (uri.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) uri = "https://" + uri; // as LinkOpener.Normalize opens it
        int colon = SchemeEnd(uri);
        if (colon < 0) return new LinkDisplay("", "", Visible(uri), null);
        string scheme = uri[..colon].ToLowerInvariant();
        bool web = scheme is "http" or "https" or "ftp" or "ftps";
        int start = colon + 1;
        if (web) while (start < uri.Length && uri[start] is '/' or '\\') start++;
        else if (uri.AsSpan(start).StartsWith("//")) start += 2;
        else return new LinkDisplay(scheme + ":", "", Visible(uri[start..]), null);

        int end = uri.AsSpan(start).IndexOfAny(web ? "/\\?#" : "/?#");
        end = end < 0 ? uri.Length : start + end;
        string authority = uri[start..end];
        int at = authority.LastIndexOf('@');
        string? user = at < 0 ? null : Visible(authority[..at]);
        return new LinkDisplay(scheme + "://", AsciiHost(authority[(at + 1)..]), Visible(uri[end..]), user);
    }

    /// <summary>
    /// The target in at most <paramref name="maxWidth"/> of what <paramref name="measure"/> counts (pixels for the hint,
    /// characters for a toast). The path loses its middle first. A host too long by itself keeps its end whole
    /// (<see cref="RegisteredEnd"/>, with the port) and loses what is in front of that; only when the end alone is too
    /// long is it cut too, from the front.
    /// </summary>
    public string Fit(float maxWidth, Func<string, float> measure)
    {
        string note = User is null ? "" : $"  (user: {Middle(User, MaxUser, static s => s.Length, 0.5f)})";
        string rest = Rest.Length > MaxRest ? Middle(Rest, MaxRest, static s => s.Length, 0.5f) : Rest;
        string whole = Scheme + Host + rest + note;
        if (measure(whole) <= maxWidth) return whole;

        float room = maxWidth - measure(Scheme) - measure(note);
        float hostWidth = measure(Host);
        if (hostWidth <= room) return Scheme + Host + Middle(rest, room - hostWidth, measure, 0.5f) + note;

        string more = rest.Length > 0 ? Ellipsis : "";
        room -= measure(more);
        int end = RegisteredEnd(Host);
        string front = Host[..end], kept = Host[end..];
        float left = room - measure(kept);
        string host = front.Length > 0 && left >= measure(Ellipsis)
            ? Middle(front, left, measure, 0.5f) + kept
            : Middle(Host, room, measure, 0f); // the end alone is too long: as much of it as there is room for
        return Scheme + host + more + note;
    }

    /// <summary>
    /// Where the part of <paramref name="host"/> (a name with its port) starts that says who the link goes to: its
    /// last three labels and the port. A name is registered right below a public suffix, which is one label
    /// (<c>example.com</c>) or two (<c>example.co.uk</c>), so three labels hold the registered name wherever it is, and
    /// for a host given by a provider (<c>name.github.io</c>) the name that tells one from another as well. The list of
    /// public suffixes isn't consulted: one label more than needed costs a few characters and hides nothing. 0 for a
    /// host of three labels or fewer, and for an address in brackets.
    /// </summary>
    internal static int RegisteredEnd(string host)
    {
        const int Labels = 3;
        if (host.StartsWith('[')) return 0;
        int at = PortStart(host);
        if (at > 0 && host[at - 1] == '.') at--; // the dot a full name may end in closes no label
        for (int i = 0; i < Labels && at > 0; i++) at = host.LastIndexOf('.', at - 1);
        return at + 1;
    }

    /// <summary>The index of the colon in front of the port, or the length of <paramref name="host"/> when it names none; a colon inside brackets belongs to the address.</summary>
    private static int PortStart(string host)
    {
        int colon = host.LastIndexOf(':');
        return colon > host.LastIndexOf(']') ? colon : host.Length;
    }

    /// <summary>
    /// <paramref name="host"/> with its port as the number it is: zeros in front of it mean nothing to the program
    /// that connects, and there can be any number of them. A port that is not a number of at most five digits is no
    /// port a program connects to; it stays, cut in the middle when it is long, to be seen.
    /// </summary>
    private static string PlainPort(string host)
    {
        const int MaxPort = 5, MaxOdd = 12;
        int colon = PortStart(host);
        if (colon >= host.Length - 1) return host;
        string port = host[(colon + 1)..];
        if (port.All(char.IsAsciiDigit))
        {
            port = port.TrimStart('0');
            if (port.Length == 0) port = "0";
            if (port.Length <= MaxPort) return string.Concat(host.AsSpan(0, colon + 1), port);
        }
        return string.Concat(host.AsSpan(0, colon + 1), Middle(port, MaxOdd, static s => s.Length, 0.5f));
    }

    /// <summary><see cref="Fit"/> by characters, for a toast's line.</summary>
    public string Short(int maxChars = 60) => Fit(maxChars, static s => s.Length);

    /// <summary>
    /// <paramref name="text"/> with its middle replaced by "…" so that it fits; <paramref name="headShare"/> of what
    /// is kept comes from the start. Just "…" when nothing fits beside it. Never splits a surrogate pair.
    /// </summary>
    internal static string Middle(string text, float maxWidth, Func<string, float> measure, float headShare)
    {
        if (measure(text) <= maxWidth) return text;
        int low = 0, high = text.Length - 1; // how many characters stay
        string best = Ellipsis;
        while (low < high)
        {
            int keep = (low + high + 1) / 2;
            string candidate = Keep(text, keep, headShare);
            if (measure(candidate) <= maxWidth) { best = candidate; low = keep; }
            else high = keep - 1;
        }
        return best;
    }

    private static string Keep(string text, int keep, float headShare)
    {
        int head = (int)MathF.Round(keep * headShare), tail = keep - head;
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
        int tailStart = text.Length - tail;
        if (tail > 0 && char.IsLowSurrogate(text[tailStart])) tailStart++;
        return string.Concat(text.AsSpan(0, head), Ellipsis, text.AsSpan(tailStart));
    }

    /// <summary>The index of the colon that ends a scheme (a letter, then letters, digits, <c>+ - .</c>), or -1.</summary>
    private static int SchemeEnd(string uri)
    {
        if (uri.Length == 0 || !char.IsAsciiLetter(uri[0])) return -1;
        for (int i = 1; i < uri.Length; i++)
        {
            char c = uri[i];
            if (c == ':') return i;
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return -1;
        }
        return -1;
    }

    /// <summary>
    /// The host and port as they go over the wire: percent escapes decoded, lower case, the port without zeros in
    /// front (<see cref="PlainPort"/>), and every label with a character outside ASCII as <c>xn--</c> and its Punycode.
    /// The ideographic full stops browsers take for a dot separate labels too.
    /// </summary>
    private static string AsciiHost(string hostPort)
    {
        string host = Uri.UnescapeDataString(hostPort).ToLowerInvariant().Replace('\u3002', '.').Replace('\uFF0E', '.').Replace('\uFF61', '.');
        if (Ascii.IsValid(host)) return PlainPort(Visible(host));
        var labels = host.Split('.');
        for (int i = 0; i < labels.Length; i++)
            if (!Ascii.IsValid(labels[i])) labels[i] = "xn--" + Punycode(labels[i]);
        return PlainPort(Visible(string.Join('.', labels)));
    }

    /// <summary>
    /// Punycode (RFC 3492) of one label: its ASCII characters, a hyphen, then the others as base-36 deltas. A label
    /// is at most 63 characters in the DNS, so a longer one is encoded up to there (the work grows with the square of
    /// its length) and ends in "…".
    /// </summary>
    internal static string Punycode(string label)
    {
        const int InitialBias = 72, InitialN = 128, MaxLabel = 63;
        var all = label.EnumerateRunes().Select(r => r.Value).ToArray();
        var runes = all.Length > MaxLabel ? all[..MaxLabel] : all;
        var sb = new StringBuilder();
        sb.Append(runes.Where(c => c < InitialN).Select(c => (char)c).ToArray());
        int basic = sb.Length, handled = basic;
        if (basic > 0) sb.Append('-');

        int n = InitialN, delta = 0, bias = InitialBias; // delta stays far below int.MaxValue: 63 characters of at most U+10FFFF
        while (handled < runes.Length)
        {
            int next = runes.Where(c => c >= n).Min();
            delta += (next - n) * (handled + 1);
            n = next;
            foreach (int c in runes)
            {
                if (c < n) delta++;
                if (c != n) continue;
                AppendDelta(sb, delta, bias);
                bias = Adapt(delta, handled + 1, handled == basic);
                delta = 0;
                handled++;
            }
            delta++;
            n++;
        }
        return all.Length > MaxLabel ? sb.Append(Ellipsis).ToString() : sb.ToString();
    }

    /// <summary>A delta as a variable-length number in base 36: each digit's threshold depends on its place and the bias.</summary>
    private static void AppendDelta(StringBuilder sb, int delta, int bias)
    {
        const int Base = 36;
        int place = Base, threshold = Threshold(place, bias);
        while (delta >= threshold)
        {
            sb.Append(Digit(threshold + (delta - threshold) % (Base - threshold)));
            delta = (delta - threshold) / (Base - threshold);
            place += Base;
            threshold = Threshold(place, bias);
        }
        sb.Append(Digit(delta));
    }

    private static int Threshold(int place, int bias) => Math.Clamp(place - bias, 1, 26);

    private static char Digit(int d) => (char)(d < 26 ? 'a' + d : '0' + d - 26);

    private static int Adapt(int delta, int points, bool first)
    {
        const int Base = 36, TMin = 1, TMax = 26, Skew = 38, Damp = 700;
        delta = first ? delta / Damp : delta / 2;
        delta += delta / points;
        int k = 0;
        for (; delta > (Base - TMin) * TMax / 2; k += Base) delta /= Base - TMin;
        return k + (Base - TMin + 1) * delta / (delta + Skew);
    }

    /// <summary>
    /// <paramref name="text"/> with every character that shows nothing, or changes how its neighbours show, as the
    /// <c>%XX</c> bytes of its UTF-8: controls, spaces, line separators, and format characters such as the ones that
    /// turn the reading direction around.
    /// </summary>
    internal static string Visible(string text)
    {
        if (!text.EnumerateRunes().Any(Hidden)) return text;
        var sb = new StringBuilder(text.Length + 16);
        Span<byte> utf8 = stackalloc byte[4];
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Hidden(rune)) { sb.Append(rune.ToString()); continue; }
            int n = rune.EncodeToUtf8(utf8);
            for (int i = 0; i < n; i++) sb.Append('%').Append(utf8[i].ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static bool Hidden(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
}
