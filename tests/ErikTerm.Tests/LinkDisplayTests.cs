using ErikTerm.App;

namespace ErikTerm.Tests;

/// <summary>
/// How a link target is shown in the hover hint and the "Opening link" toast: the host a program would connect to is
/// always there, however long the target is and whatever stands in front of it.
/// </summary>
public class LinkDisplayTests
{
    private static float Chars(string s) => s.Length;

    [Test]
    [Arguments("https://example.com/docs/page.html", "https://", "example.com", "/docs/page.html", null)]
    [Arguments("HTTPS://Example.COM:8443/a?b#c", "https://", "example.com:8443", "/a?b#c", null)]
    [Arguments("https://user:secret@example.com/a", "https://", "example.com", "/a", "user:secret")]
    [Arguments("https://accounts.example.com@evil.example/", "https://", "evil.example", "/", "accounts.example.com")]
    [Arguments("https://a@b@evil.example/x", "https://", "evil.example", "/x", "a@b")]
    [Arguments("www.example.com/x", "https://", "www.example.com", "/x", null)]
    [Arguments("https://[::1]:8080/x", "https://", "[::1]:8080", "/x", null)]
    [Arguments("ssh://git@github.com/erikterm/erikterm.git", "ssh://", "github.com", "/erikterm/erikterm.git", "git")]
    [Arguments("file:///home/me/notes.txt", "file://", "", "/home/me/notes.txt", null)]
    [Arguments("file://buildhost/srv/a.txt", "file://", "buildhost", "/srv/a.txt", null)]
    [Arguments("mailto:someone@example.com", "mailto:", "", "someone@example.com", null)]
    [Arguments("not a link", "", "", "not%20a%20link", null)]
    public async Task A_target_is_split_into_scheme_host_rest_and_user(string uri, string scheme, string host, string rest, string? user)
    {
        // Act
        var display = LinkDisplay.Of(uri);

        // Assert
        await Assert.That(display).IsEqualTo(new LinkDisplay(scheme, host, rest, user));
    }

    [Test]
    [Arguments("https:evil.example/x")]
    [Arguments("https:/evil.example/x")]
    [Arguments("https:///evil.example/x")]
    [Arguments(@"https:\\evil.example/x")]
    [Arguments(@"https://evil.example\x")]
    [Arguments(@"https://evil.example\@good.example/x")]
    [Arguments("https://good.example%2F@evil.example/x")]
    [Arguments("https://EVIL.example/x")]
    [Arguments("https://%65vil.example/x")]
    public async Task The_host_is_the_one_a_browser_connects_to(string uri)
    {
        // Act
        var display = LinkDisplay.Of(uri);

        // Assert
        await Assert.That(display.Host).IsEqualTo("evil.example");
    }

    [Test]
    [Arguments("https://b\u00fccher.example/", "xn--bcher-kva.example")]
    [Arguments("https://\u0430pple.com/", "xn--pple-43d.com")]                  // a Cyrillic a
    [Arguments("https://\u4f8b\u3048.\u30c6\u30b9\u30c8/", "xn--r8jz45g.xn--zckzah")]
    [Arguments("https://example\u3002com/", "example.com")]                    // an ideographic full stop is a dot
    [Arguments("https://%D0%B0pple.com/", "xn--pple-43d.com")]                  // percent-encoded in the link
    public async Task A_host_outside_ascii_is_shown_as_it_goes_over_the_wire(string uri, string host)
    {
        // Act
        var display = LinkDisplay.Of(uri);

        // Assert
        await Assert.That(display.Host).IsEqualTo(host);
    }

    [Test]
    [Arguments("b\u00fccher", "bcher-kva")]
    [Arguments("\u4f8b\u3048", "r8jz45g")]
    [Arguments("\u043f\u0440\u0438\u043c\u0435\u0440", "e1afmkfd")]
    [Arguments("\U0001f4a9", "ls8h")]
    [Arguments("ma\u00f1ana", "maana-pta")]
    public async Task Punycode_matches_the_known_encodings(string label, string expected)
    {
        // Act
        string encoded = LinkDisplay.Punycode(label);

        // Assert
        await Assert.That(encoded).IsEqualTo(expected);
    }

    [Test]
    public async Task A_long_target_keeps_its_host_and_its_end_and_loses_its_middle()
    {
        // Arrange
        string uri = "https://example.com/" + new string('a', 300) + "/report-final.pdf";

        // Act
        string shown = LinkDisplay.Of(uri).Fit(60, Chars);

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(60);
        await Assert.That(shown).StartsWith("https://example.com/aaa");
        await Assert.That(shown).EndsWith("report-final.pdf");
        await Assert.That(shown).Contains("…");
    }

    [Test]
    public async Task Padding_in_front_of_the_real_host_cannot_push_it_out_of_view()
    {
        // Arrange: a trustworthy-looking name as the user part, padded, then the host the link really goes to.
        string uri = "https://accounts.example.com" + new string('-', 2000) + "@evil.example/login";

        // Act
        string shown = LinkDisplay.Of(uri).Fit(60, Chars);

        // Assert: the host first; the look-alike is there too, marked as a user name.
        await Assert.That(shown.Length).IsLessThanOrEqualTo(60);
        await Assert.That(shown).StartsWith("https://evil.example/login");
        await Assert.That(shown).Contains("(user: accounts.exa");
        await Assert.That(shown.IndexOf("evil.example", StringComparison.Ordinal)).IsLessThan(shown.IndexOf("accounts", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_host_too_long_to_show_keeps_its_end_where_the_registered_name_is()
    {
        // Arrange: the well-known name is only the first labels of a much longer host.
        string uri = "https://accounts.example.com." + string.Join('.', Enumerable.Repeat("padding", 40)) + ".evil.example/login";

        // Act
        string shown = LinkDisplay.Of(uri).Fit(60, Chars);

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(60);
        await Assert.That(shown).StartsWith("https://");
        await Assert.That(shown).Contains(".evil.example…");
    }

    [Test]
    public async Task Characters_that_hide_or_reorder_text_are_shown_as_their_bytes()
    {
        // Arrange: a right-to-left override, a zero-width space and a plain space in the path.
        string uri = "https://example.com/a\u202eb\u200bc d";

        // Act
        var display = LinkDisplay.Of(uri);

        // Assert
        await Assert.That(display.Rest).IsEqualTo("/a%E2%80%AEb%E2%80%8Bc%20d");
    }

    [Test]
    public async Task A_short_target_is_shown_whole()
    {
        // Act
        string shown = LinkDisplay.Of("https://example.com/docs").Fit(60, Chars);

        // Assert
        await Assert.That(shown).IsEqualTo("https://example.com/docs");
    }

    [Test]
    public async Task The_toast_line_is_at_most_sixty_characters_and_keeps_the_host()
    {
        // Arrange
        string uri = "https://docs.example.org/" + new string('x', 500) + "?page=2";

        // Act
        string shown = LinkDisplay.Of(uri).Short();

        // Assert
        await Assert.That(shown.Length).IsLessThanOrEqualTo(60);
        await Assert.That(shown).StartsWith("https://docs.example.org/");
        await Assert.That(shown).EndsWith("?page=2");
    }

    [Test]
    public async Task Cutting_the_middle_never_splits_a_character_in_two()
    {
        // Arrange: a path of emoji, each two UTF-16 units.
        string uri = "https://example.com/" + string.Concat(Enumerable.Repeat("\U0001f600", 100));

        // Act: every width from nothing to the whole.
        var broken = Enumerable.Range(0, 240).Select(width => LinkDisplay.Of(uri).Fit(width, Chars))
            .Where(shown => shown.Where((c, i) => char.IsSurrogate(c) && !(char.IsHighSurrogate(c) ? i + 1 < shown.Length && char.IsLowSurrogate(shown[i + 1]) : i > 0 && char.IsHighSurrogate(shown[i - 1]))).Any())
            .ToList();

        // Assert
        await Assert.That(broken).IsEmpty();
    }
}
