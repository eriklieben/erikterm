using System.Text;
using ErikTerm.App.Rendering;
using ErikTerm.Config;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>window_padding_color, the setting.</summary>
public class WindowPaddingColorSettingTests
{
    private static LoadResult Parse(string toml) => SettingsLoader.Parse(toml, "cfg.toml", new LoadOptions());

    [Test]
    public async Task ThePaddingIsTheTerminalsBackgroundByDefault()
    {
        // Act
        var settings = new Settings();

        // Assert
        await Assert.That(settings.WindowPaddingColor).IsEqualTo(WindowPaddingColor.Background);
    }

    [Test]
    [Arguments("extend", WindowPaddingColor.Extend)]
    [Arguments("background", WindowPaddingColor.Background)]
    [Arguments("Extend", WindowPaddingColor.Extend)]
    public async Task ParsesTheSetting(string value, WindowPaddingColor expected)
    {
        // Act
        var result = Parse($"window_padding_color = \"{value}\"");

        // Assert
        await Assert.That(result.Settings.WindowPaddingColor).IsEqualTo(expected);
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task WarnsAboutAnUnknownValueAndKeepsTheDefault()
    {
        // Act
        var result = Parse("window_padding_color = \"#ff0000\"");

        // Assert
        await Assert.That(result.Settings.WindowPaddingColor).IsEqualTo(WindowPaddingColor.Background);
        await Assert.That(result.Diagnostics.Any(d => d.Contains("window_padding_color"))).IsTrue();
    }

    [Test]
    public async Task TheSettingsPageListsIt()
    {
        // Act
        var info = SettingsCatalog.All.FirstOrDefault(s => s.Key == "window_padding_color");

        // Assert
        await Assert.That(info).IsNotNull();
        await Assert.That(info!.Choices).IsEquivalentTo(["background", "extend"], CollectionOrdering.Matching);
    }
}

/// <summary>
/// window_padding_color = "extend": how far a pane's fill reaches, and which rectangles around its cells get which
/// color (Rendering/PaddingFill.cs).
/// </summary>
public class PaddingFillTests
{
    private const uint Blue = 0x102030, Red = 0x400000;

    // A 6×3 terminal with cells of 10×20 pixels at (10,10): the cells cover (10,10)–(70,70).
    private static readonly PaddingFill.Grid Cells = new(10, 10, 10, 20);
    // The fill reaches 10 pixels further on every side.
    private static readonly RectF Around = new(0, 0, 80, 80);

    private static Terminal Screen(string text)
    {
        var t = new Terminal(6, 3);
        t.Feed(Encoding.UTF8.GetBytes(text));
        return t;
    }

    private static string Bg(uint rgb) => $"\e[48;2;{rgb >> 16};{(rgb >> 8) & 0xFF};{rgb & 0xFF}m";

    /// <summary>Every cell painted in <paramref name="rgb"/>, as a full-screen program does.</summary>
    private static string Painted(uint rgb) => Bg(rgb) + "\e[2J";

    private static List<(RectF Rect, uint Color)> Fills(Terminal t, RectF? reach = null)
    {
        var fills = new List<(RectF Rect, uint Color)>();
        PaddingFill.Fills(t, t.Palette, Cells, reach ?? Around, fills);
        return fills;
    }

    private static float Area(IEnumerable<(RectF Rect, uint Color)> fills) => fills.Sum(f => f.Rect.W * f.Rect.H);

    [Test]
    public async Task AShellAtItsPromptLeavesThePaddingAlone()
    {
        // Arrange
        var t = Screen("$ ls\r\nfile");

        // Act
        var fills = Fills(t);

        // Assert
        await Assert.That(fills).IsEmpty();
    }

    [Test]
    public async Task AProgramThatPaintsEveryCellFillsAllTheRoomAroundThem()
    {
        // Arrange
        var t = Screen(Painted(Blue) + "\e[Hhello");

        // Act
        var fills = Fills(t);

        // Assert: a strip on each side, and one above and one below that take the corners along
        await Assert.That(fills).IsEquivalentTo(new (RectF, uint)[]
        {
            (new RectF(0, 10, 10, 60), Blue),
            (new RectF(70, 10, 10, 60), Blue),
            (new RectF(0, 0, 80, 10), Blue),
            (new RectF(0, 70, 80, 10), Blue),
        });
        await Assert.That(Area(fills)).IsEqualTo(80f * 80 - 60 * 60);
    }

    [Test]
    public async Task AStatusLineReachesTheEdgeInItsOwnColor()
    {
        // Arrange: the last row in another color, as Neovim's status line
        var t = Screen(Painted(Blue) + "\e[3;1H" + Bg(Red) + "\e[2K");

        // Act
        var fills = Fills(t);

        // Assert: the sides change color where the rows do, and the room below takes the status line's
        await Assert.That(fills).IsEquivalentTo(new (RectF, uint)[]
        {
            (new RectF(0, 10, 10, 40), Blue),
            (new RectF(0, 50, 10, 20), Red),
            (new RectF(70, 10, 10, 40), Blue),
            (new RectF(70, 50, 10, 20), Red),
            (new RectF(0, 0, 80, 10), Blue),
            (new RectF(0, 70, 80, 10), Red),
        });
    }

    [Test]
    public async Task ARowThatIsOnlyPartlyColoredLeavesThePaddingAlone()
    {
        // Arrange: a colored prompt segment at the start of the first row; the row ends in the default background
        var t = Screen(Bg(Blue) + "~/s" + "\e[0m $");

        // Act
        var fills = Fills(t);

        // Assert
        await Assert.That(fills).IsEmpty();
    }

    [Test]
    public async Task TheFirstRowCarriesEachColumnsColorUpward()
    {
        // Arrange: the first row is red, blue, blue, default, default, red; the others are untouched
        var t = Screen(Bg(Red) + "a" + Bg(Blue) + "bc" + "\e[0m  " + Bg(Red) + "f");

        // Act
        var fills = Fills(t);

        // Assert: the row's two sides, and above it a rectangle per run of columns; the default ones stay
        await Assert.That(fills).IsEquivalentTo(new (RectF, uint)[]
        {
            (new RectF(0, 10, 10, 20), Red),
            (new RectF(70, 10, 10, 20), Red),
            (new RectF(0, 0, 20, 10), Red),   // the first column and the corner beside it
            (new RectF(20, 0, 20, 10), Blue),
            (new RectF(60, 0, 20, 10), Red),  // the last column and its corner
        });
    }

    [Test]
    public async Task InverseVideoCountsAsItsBackground()
    {
        // Arrange: every cell written in reverse video, so the foreground color is what fills it
        var t = Screen("\e[7m" + new string(' ', 18));

        // Act
        var fills = Fills(t);

        // Assert
        await Assert.That(fills.Count).IsEqualTo(4);
        await Assert.That(fills.All(f => f.Color == t.Palette.Foreground)).IsTrue();
    }

    [Test]
    public async Task APaneInsideASplitOnlyFillsItsLeftoverPixels()
    {
        // Arrange: the fill reaches no further than the pane's rectangle, which is 7 pixels wider and 12 taller than its cells
        var t = Screen(Painted(Blue));

        // Act
        var fills = Fills(t, new RectF(10, 10, 67, 72));

        // Assert
        await Assert.That(fills).IsEquivalentTo(new (RectF, uint)[]
        {
            (new RectF(70, 10, 7, 60), Blue),
            (new RectF(10, 70, 67, 12), Blue),
        });
    }

    [Test]
    public async Task TheFillReachesTheWindowEdgeWhereThePaneLiesAgainstThePadding()
    {
        // Arrange: a window of 1000×600 with 10 pixels of padding; the pane is the left half of the panes' area
        var window = new RectI(0, 0, 1000, 600);
        var content = new RectI(10, 10, 980, 580);
        var pane = new RectI(10, 10, 485, 580);

        // Act
        var reach = PaddingFill.Reach(pane, pane, content, window, Padding.All(10), stripBelowPane: false);

        // Assert: out to the window's edge on the left, top and bottom; on the right only its own rectangle (the gap stays)
        await Assert.That(reach).IsEqualTo(new RectF(0, 0, 495, 600));
    }

    [Test]
    public async Task TheFillStopsBelowATabBarAndAboveAStripUnderThePane()
    {
        // Arrange: a tab bar takes 40 pixels above the panes, and the pane has a strip of its own below it
        var window = new RectI(0, 0, 1000, 600);
        var content = new RectI(10, 50, 980, 540);
        var pane = new RectF(10, 50, 980, 500);

        // Act
        var reach = PaddingFill.Reach(pane, new RectI(10, 50, 980, 540), content, window, Padding.All(10), stripBelowPane: true);

        // Assert
        await Assert.That(reach).IsEqualTo(new RectF(0, 50, 1000, 500));
    }

    [Test]
    public async Task TheFillStopsAboveABarBelowThePanes()
    {
        // Arrange: a notification bar takes 30 pixels under the panes
        var window = new RectI(0, 0, 1000, 600);
        var content = new RectI(10, 10, 980, 550);

        // Act
        var reach = PaddingFill.Reach(content, content, content, window, Padding.All(10), stripBelowPane: false);

        // Assert
        await Assert.That(reach).IsEqualTo(new RectF(0, 0, 1000, 560));
    }
}
