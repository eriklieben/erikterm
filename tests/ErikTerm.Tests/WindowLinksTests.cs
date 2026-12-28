using ErikTerm.App;
using ErikTerm.App.Integrations;
using ErikTerm.App.Ui;
using ErikTerm.App.WindowFeatures;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>
/// Opening a hyperlink from a pane (WindowLinks.OpenLink, Ctrl+click, quick select, the context menu): files on
/// another computer and programs are refused with a toast. Only links that end in a refusal are opened here, so no
/// test ever starts the system opener or an editor.
/// </summary>
[RunOn(OS.Linux | OS.MacOS)]
[NotInParallel(Isolation.Processes)]
public class WindowLinksTests
{
    private const string Refused = "Couldn't open link";

    private static WindowLinks New(FakeFeatureWindow window)
    {
        var jobs = new BackgroundJobs(() => { });
        var tracks = new PaneTracks();
        var gate = new Lock();
        var launches = new WindowLaunches(window, window, null!);
        var editor = new WindowEditor(window, jobs, tracks, new WindowGit(window, jobs, tracks, launches), new WindowGitHub(window, jobs, tracks, launches, gate), launches, gate);
        return new WindowLinks(window, window, new QuickSelect(), editor, new WindowPrompts(window, window, window, gate), gate);
    }

    /// <summary>The text of an OSC 8 link at the top left of a pane.</summary>
    private static string Osc8(string uri) => $"\u001b]8;;{uri}\u001b\\link\u001b]8;;\u001b\\ after\r\n";

    /// <summary>A temporary directory with an executable script "tool" in it.</summary>
    private static (string Dir, string Program) ProgramFile()
    {
        string dir = Directory.CreateTempSubdirectory("etlinkopen").FullName;
        string tool = Path.Combine(dir, "tool");
        File.WriteAllText(tool, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return (dir, tool);
    }

    [Test]
    public async Task A_file_link_to_another_computer_is_refused()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var links = New(window);

        // Act
        links.OpenLink(window.Focused, "file://buildhost.example/home/me/notes.txt");

        // Assert
        await Assert.That(window.Toasts).Contains((ToastKind.Error, Refused, "The file is on another computer (buildhost.example)"));
    }

    [Test]
    public async Task A_link_to_a_missing_local_file_says_so()
    {
        // Arrange
        using var window = new FakeFeatureWindow(new Settings { EditorOpen = "none" });
        var links = New(window);
        string missing = Path.Combine(Path.GetTempPath(), "erikterm-no-such-file-" + Guid.NewGuid().ToString("N"));

        // Act
        links.OpenLink(window.Focused, new Uri(missing).AbsoluteUri);

        // Assert
        await Assert.That(window.Toasts).Contains((ToastKind.Error, "No such file", missing));
    }

    [Test]
    [Arguments("none", "Couldn't open link")]
    [Arguments("system", "Couldn't open the file")]
    public async Task A_link_to_a_program_is_never_opened(string editorOpen, string title)
    {
        // Arrange: "none" hands files to the system opener, "system" too, through the editor's file opening.
        var (dir, tool) = ProgramFile();
        using var window = new FakeFeatureWindow(new Settings { EditorOpen = editorOpen });
        var links = New(window);
        try
        {
            // Act
            links.OpenLink(window.Focused, new Uri(tool).AbsoluteUri);

            // Assert
            await Assert.That(window.Toasts).Contains((ToastKind.Error, title, "erikterm doesn't run programs from links: tool"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task An_erikterm_link_is_refused_like_any_unknown_scheme()
    {
        // Arrange
        using var window = new FakeFeatureWindow();
        var links = New(window);

        // Act
        links.OpenLink(window.Focused, "erikterm:worktrees");

        // Assert
        await Assert.That(window.Toasts).Contains((ToastKind.Error, Refused, "Not a link erikterm opens"));
    }

    /// <summary>"make" printed one line and ended, with the shell back at its prompt (OSC 133 marks).</summary>
    private const string MakeRan = "\e]133;A\e\\$ \e]133;B\e\\make\r\n\e]133;C\e\\built\r\n\e]133;D;0\e\\\e]133;A\e\\$ \e]133;B\e\\";

    [Test]
    public async Task A_right_click_on_a_commands_mark_opens_that_commands_menu()
    {
        // Arrange: the pane's cells start 20 pixels in, the gutter is the 9 pixels left of them
        using var window = new FakeFeatureWindow(text: MakeRan);
        window.Focused.Target = new ErikTerm.Ui.RectI(20, 0, 400, 120);
        var links = New(window);

        // Act: beside the row with the command's output
        bool taken = links.TryGutterMenu(15, 30, 0);

        // Assert
        await Assert.That(taken).IsTrue();
        await Assert.That(window.Menus.Single().Select(i => i.Label)).Contains("Run Again");
    }

    [Test]
    public async Task A_right_click_in_the_gutter_beside_no_command_is_not_taken()
    {
        // Arrange: the row of the prompt that waits, which no command belongs to yet
        using var window = new FakeFeatureWindow(text: MakeRan);
        window.Focused.Target = new ErikTerm.Ui.RectI(20, 0, 400, 120);
        var links = New(window);

        // Act
        bool onThePrompt = links.TryGutterMenu(15, 50, 0);
        bool inThePane = links.TryGutterMenu(60, 30, 0);

        // Assert
        await Assert.That(onThePrompt).IsFalse();
        await Assert.That(inThePane).IsFalse();
        await Assert.That(window.Menus).IsEmpty();
    }

    [Test]
    public async Task The_open_output_action_hands_the_last_command_to_the_editor()
    {
        // Arrange
        using var window = new FakeFeatureWindow(text: MakeRan);
        var links = New(window);

        // Act
        links.Execute(new ActionSpec("OpenCommandOutputInEditor", null), 0, 0);

        // Assert
        await Assert.That(window.BlockTools.Single().Tool).IsEqualTo("editor");
        await Assert.That(window.BlockTools.Single().Block.Command).IsEqualTo("make");
    }

    [Test]
    public async Task The_send_command_action_hands_the_last_command_to_the_agents()
    {
        // Arrange
        using var window = new FakeFeatureWindow(text: MakeRan);
        var links = New(window);

        // Act
        links.Execute(new ActionSpec("SendCommandToAgent", null), 0, 0);

        // Assert
        await Assert.That(window.BlockTools.Single().Tool).IsEqualTo("agent");
        await Assert.That(window.BlockTools.Single().Block.Command).IsEqualTo("make");
    }

    [Test]
    public async Task Ctrl_click_on_an_osc8_link_to_another_computer_is_refused()
    {
        // Arrange
        using var window = new FakeFeatureWindow(text: Osc8("file://elsewhere/etc/hosts"));
        var links = New(window);
        links.RunScriptStep("ctrl", "1", 0);

        // Act: the middle of "link" in the top row.
        bool handled = links.TryOpenLinkAt(window.Focused, 15, 10);

        // Assert
        await Assert.That(handled).IsTrue();
        await Assert.That(window.Toasts).Contains((ToastKind.Error, Refused, "The file is on another computer (elsewhere)"));
    }

    [Test]
    public async Task Ctrl_label_in_quick_select_routes_a_link_like_a_click()
    {
        // Arrange: one OSC 8 link on screen, quick select open on it.
        using var window = new FakeFeatureWindow(text: Osc8("file://elsewhere/etc/hosts"));
        var links = New(window);
        links.OpenQuickSelect(0);
        string label = ErikTerm.Ui.HintLabels.Generate(1)[0]; // the only item on screen

        // Act: Ctrl + the label.
        links.QuickSelectKey(label[0], ErikTerm.App.Native.Sdl.KMOD_CTRL, 1);

        // Assert
        await Assert.That(window.Toasts).Contains((ToastKind.Error, Refused, "The file is on another computer (elsewhere)"));
    }

    [Test]
    public async Task The_menu_offers_no_open_for_a_file_on_another_computer()
    {
        // Arrange
        using var window = new FakeFeatureWindow(text: Osc8("file://elsewhere/etc/hosts"));
        window.PointerPane = window.Focused;
        var links = New(window);
        var items = new List<ContextMenu.Item>();

        // Act
        links.AddMenuItems(items, 15, 10);
        var open = items.First(i => i.Label == "Open Link");
        open.Run!();

        // Assert: shown disabled; run anyway, it still refuses.
        await Assert.That(open.Enabled).IsFalse();
        await Assert.That(window.Toasts).Contains((ToastKind.Error, Refused, "The file is on another computer (elsewhere)"));
    }

    [Test]
    public async Task Hovering_an_osc8_file_link_does_not_look_at_the_file()
    {
        // Arrange: a link to a file that exists; a click or the menu would make it an editor link (the next test).
        string dir = Directory.CreateTempSubdirectory("etlinkhover").FullName;
        string file = Path.Combine(dir, "global.json");
        File.WriteAllText(file, "{}\n");
        string uri = new Uri(file).AbsoluteUri;
        using var window = new FakeFeatureWindow(new Settings { EditorOpen = "split" }, Osc8(uri));
        window.PointerPane = window.Focused;
        var links = New(window);
        try
        {
            // Act: the pointer over the middle of "link" in the top row, with Ctrl down as the debug script sets
            // it, so the hint needs no keyboard state from SDL (a test machine may have no SDL).
            links.RunScriptStep("ctrl", "1", now: 0);
            links.Hover(eligible: true, 15, 10, now: 0);
            var hovered = window.Focused.Links;

            // Assert: the link is known by its target only. Whether the file exists was not asked: no editor link.
            await Assert.That(hovered.HoveredUri).IsEqualTo(uri);
            await Assert.That(hovered.HoveredExplicit).IsTrue();
            await Assert.That(hovered.HoveredSmart).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task An_osc8_link_to_a_local_file_gets_the_editor_menu()
    {
        // Arrange: a local file link, with the editor in a split (nothing is opened here).
        string dir = Directory.CreateTempSubdirectory("etlinkmenu").FullName;
        string file = Path.Combine(dir, "global.json");
        File.WriteAllText(file, "{}\n");
        using var window = new FakeFeatureWindow(new Settings { EditorOpen = "split" }, Osc8(new Uri(file).AbsoluteUri + "#L1"));
        window.PointerPane = window.Focused;
        var links = New(window);
        var items = new List<ContextMenu.Item>();
        try
        {
            // Act
            links.AddMenuItems(items, 15, 10);

            // Assert: the file's entries, not the system opener's.
            await Assert.That(items.Any(i => i.Label == "Open in New Split")).IsTrue();
            await Assert.That(items.Any(i => i.Label == "Open Link")).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task With_editor_open_none_a_local_file_link_keeps_the_link_menu()
    {
        // Arrange
        string dir = Directory.CreateTempSubdirectory("etlinkmenu").FullName;
        string file = Path.Combine(dir, "global.json");
        File.WriteAllText(file, "{}\n");
        using var window = new FakeFeatureWindow(new Settings { EditorOpen = "none" }, Osc8(new Uri(file).AbsoluteUri));
        window.PointerPane = window.Focused;
        var links = New(window);
        var items = new List<ContextMenu.Item>();
        try
        {
            // Act
            links.AddMenuItems(items, 15, 10);

            // Assert
            var open = items.First(i => i.Label == "Open Link");
            await Assert.That(open.Enabled).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
