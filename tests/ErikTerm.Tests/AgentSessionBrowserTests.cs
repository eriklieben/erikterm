using ErikTerm.App.Agents;
using ErikTerm.App.Native;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.Tests;

/// <summary>
/// The Agent Sessions browser: its scope, filter, selection and details (AgentSessionBrowser), how it writes a session
/// (AgentSessionText), and its keys and resuming in a window (WindowAgentSessions with a fake window).
/// </summary>
public class AgentSessionBrowserTests : IDisposable
{
    private const string Repo = "/w/app/.git";
    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("erikterm-session-browser-");

    public void Dispose()
    {
        try { _root.Delete(recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private static PastSession Session(string id, string dir, string? title, int hour, string? repo = null, string agent = "claude-code") =>
        new(agent, id, dir, title, null, T0, T0.AddHours(hour), $"/f/{id}.jsonl") { RepoKey = repo };

    private static readonly PastSession[] Sample =
    [
        Session("s1", "/w/app", "Fix the parser", 5, Repo),
        Session("s2", "/w/app/src", "Add login page", 4, Repo),
        Session("s3", "/w/other", "Write docs", 3),
        Session("s4", "/w/app-wt", null, 2, Repo),
    ];

    private static AgentSessionBrowser Browser(string? dir = "/w/app", string? repo = Repo)
    {
        var b = new AgentSessionBrowser();
        b.Open(dir, repo);
        b.Load(Sample);
        return b;
    }

    private static string Ids(AgentSessionBrowser b) => string.Join(",", b.Shown.Select(s => s.Id));

    // ---- Scope ------------------------------------------------------------------------------------

    [Test]
    public async Task The_scope_is_the_focused_panes_repository_and_tab_shows_all()
    {
        // Arrange
        var b = Browser();

        // Act
        string scoped = Ids(b);
        b.ToggleScope();
        string all = Ids(b);

        // Assert
        await Assert.That(scoped).IsEqualTo("s1,s2,s4");
        await Assert.That(all).IsEqualTo("s1,s2,s3,s4");
        await Assert.That(b.ShowAll).IsTrue();
        await Assert.That(b.ScopeName).IsEqualTo("app");
    }

    [Test]
    public async Task Outside_a_repository_the_scope_is_the_folder_and_below()
    {
        // Arrange
        var b = Browser("/w/app", repo: null);

        // Act
        string shown = Ids(b);

        // Assert
        await Assert.That(shown).IsEqualTo("s1,s2");
        await Assert.That(b.ScopeName).IsEqualTo("app");
    }

    [Test]
    public async Task Without_a_known_folder_everything_shows_and_there_is_no_scope_to_toggle()
    {
        // Arrange
        var b = Browser(dir: null, repo: null);

        // Act
        b.ToggleScope();

        // Assert
        await Assert.That(b.HasScope).IsFalse();
        await Assert.That(b.ShowAll).IsTrue();
        await Assert.That(b.Shown.Count).IsEqualTo(4);
        await Assert.That(b.ScopeName).IsEqualTo("");
    }

    // ---- Filter -----------------------------------------------------------------------------------

    [Test]
    public async Task Typing_filters_by_title_or_folder_ignoring_case()
    {
        // Arrange
        var b = Browser();
        b.ToggleScope();

        // Act
        b.Type("LOGIN");
        string byTitle = Ids(b);
        b.Backspace(); b.Backspace(); b.Backspace(); b.Backspace(); b.Backspace();
        b.Type("other");
        string byFolder = Ids(b);

        // Assert
        await Assert.That(byTitle).IsEqualTo("s2");
        await Assert.That(byFolder).IsEqualTo("s3");
        await Assert.That(b.Filtering).IsTrue();
    }

    [Test]
    public async Task Every_word_of_the_filter_must_match()
    {
        // Arrange
        var b = Browser();

        // Act
        b.Type("app fix");

        // Assert
        await Assert.That(Ids(b)).IsEqualTo("s1");
    }

    [Test]
    public async Task Backspace_on_an_empty_filter_stops_filtering()
    {
        // Arrange
        var b = Browser();
        b.StartFilter();

        // Act
        b.Backspace();

        // Assert
        await Assert.That(b.Filtering).IsFalse();
    }

    [Test]
    public async Task Escape_closes_the_details_then_the_filter_then_the_browser()
    {
        // Arrange
        var b = Browser();
        b.Type("fix");
        b.ToggleDetails();

        // Act
        bool first = b.Escape();
        bool detailsAfterFirst = b.Details;
        bool second = b.Escape();
        string filterAfterSecond = b.Filter;
        bool third = b.Escape();

        // Assert
        await Assert.That(first).IsFalse();
        await Assert.That(detailsAfterFirst).IsFalse();
        await Assert.That(second).IsFalse();
        await Assert.That(filterAfterSecond).IsEqualTo("");
        await Assert.That(third).IsTrue();
    }

    // ---- Selection --------------------------------------------------------------------------------

    [Test]
    public async Task Moving_stays_inside_the_list()
    {
        // Arrange
        var b = Browser();

        // Act
        b.Move(-5);
        int top = b.Selected;
        b.Move(AgentSessionBrowser.PageRows);
        int bottom = b.Selected;
        b.Select(1);
        b.Select(99);

        // Assert
        await Assert.That(top).IsEqualTo(0);
        await Assert.That(bottom).IsEqualTo(2);
        await Assert.That(b.Current!.Id).IsEqualTo("s2");
    }

    [Test]
    public async Task A_new_scan_keeps_the_selected_session_selected()
    {
        // Arrange
        var b = Browser();
        b.Move(1);
        var newer = Sample.Prepend(Session("s0", "/w/app", "Newest", 9, Repo)).ToArray();

        // Act
        b.Load(newer);

        // Assert
        await Assert.That(b.Current!.Id).IsEqualTo("s2");
        await Assert.That(b.Selected).IsEqualTo(2);
    }

    [Test]
    public async Task Details_need_a_session_and_go_when_nothing_is_shown()
    {
        // Arrange
        var b = Browser();
        var empty = new AgentSessionBrowser();
        empty.Open(null, null);
        empty.Load([]);

        // Act
        empty.ToggleDetails();
        b.ToggleDetails();
        bool shown = b.Details;
        b.Type("zzz");

        // Assert
        await Assert.That(empty.Details).IsFalse();
        await Assert.That(empty.Current).IsNull();
        await Assert.That(shown).IsTrue();
        await Assert.That(b.Details).IsFalse(); // typing went back to the list
        await Assert.That(b.Shown.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Sessions_open_in_a_pane_are_known()
    {
        // Arrange
        var b = new AgentSessionBrowser();
        b.Open("/w/app", Repo, ["s2"]);
        b.Load(Sample);

        // Act
        bool open = b.IsOpen(Sample[1]);
        bool closed = b.IsOpen(Sample[0]);

        // Assert
        await Assert.That(open).IsTrue();
        await Assert.That(closed).IsFalse();
    }

    // ---- Text -------------------------------------------------------------------------------------

    [Test]
    [Arguments(null, "reviewer", "reviewer", "teammate")]
    [Arguments("Branched session (Branch)", "reviewer", "Branched session (Branch)", "teammate reviewer")]
    [Arguments("Fix the parser", null, "Fix the parser", null)]
    public async Task A_teammate_goes_by_its_name_or_says_it_after_its_title(string? title, string? name, string expectedTitle, string? expectedTeammate)
    {
        // Arrange
        var s = Session("s", "/w/app", title, 1) with { Teammate = name };

        // Act
        var shown = (AgentSessionText.Title(s), AgentSessionText.Teammate(s));

        // Assert
        await Assert.That(shown).IsEqualTo((expectedTitle, expectedTeammate));
    }

    [Test]
    public async Task The_filter_finds_a_teammate_by_its_name()
    {
        // Arrange
        var s = Session("s", "/w/app", "Branched session (Branch)", 1) with { Teammate = "reviewer" };

        // Act
        bool byName = AgentSessionBrowser.Matches(s, ["REVIEW", "app"]), other = AgentSessionBrowser.Matches(s, ["tester"]);

        // Assert
        await Assert.That(byName).IsTrue();
        await Assert.That(other).IsFalse();
    }

    [Test]
    public async Task A_session_without_a_title_is_named_after_its_folder()
    {
        // Arrange
        var untitled = Sample[3];

        // Act
        string title = AgentSessionText.Title(untitled);
        string root = AgentSessionText.Title(Session("r", "/", null, 1));

        // Assert
        await Assert.That(title).IsEqualTo("app-wt");
        await Assert.That(root).IsEqualTo("/");
    }

    [Test]
    [Arguments("/home/u", "/home/u")]
    [Arguments("/home/u/src/app", "~/src/app")]
    [Arguments("/home/u/a/b/c/d", "…/c/d")]
    [Arguments("/srv/x", "/srv/x")]
    [Arguments("/home/user2/x", "/home/user2/x")]
    public async Task Folders_are_shortened(string dir, string expected)
    {
        // Arrange
        const string home = "/home/u";

        // Act
        string shown = AgentSessionText.Folder(dir, home);

        // Assert
        await Assert.That(shown).IsEqualTo(dir == home ? "~" : expected);
    }

    [Test]
    [Arguments(@"C:\Users\u", @"C:\Users\u\src\app", @"~\src\app")]
    [Arguments(@"C:\Users\u", @"c:\users\U\x", @"~\x")]
    [Arguments(@"C:\Users\u\", @"C:\Users\u\a\b\c\d", @"…\c\d")]
    [Arguments(@"C:\Users\u", @"D:\a\b\c\d", @"…\c\d")]
    [Arguments(@"C:\Users\u", @"C:\Users\u2", @"C:\Users\u2")]
    [Arguments(@"C:\Users\u", @"C:/Users/u/src", @"~/src")]
    public async Task Windows_folders_are_shortened_whatever_the_case_and_separator(string home, string dir, string expected)
    {
        // Arrange

        // Act
        string shown = AgentSessionText.Folder(dir, home, windows: true);

        // Assert
        await Assert.That(shown).IsEqualTo(expected);
    }

    [Test]
    public async Task On_linux_case_matters_and_a_backslash_is_part_of_a_name()
    {
        // Arrange

        // Act
        string otherCase = AgentSessionText.Folder("/Home/u/src", "/home/u", windows: false);
        string backslashes = AgentSessionText.Folder(@"/home/u/a\b\c\d", "/home/u", windows: false);

        // Assert
        await Assert.That(otherCase).IsEqualTo("/Home/u/src");
        await Assert.That(backslashes).IsEqualTo(@"~/a\b\c\d");
    }

    [Test]
    public async Task Windows_paths_are_compared_without_case_and_with_both_separators()
    {
        // Arrange
        var sessions = new[]
        {
            Session("in", @"C:\Work\App\src", "t", 3),
            Session("same", @"c:\work\app", "t", 2),
            Session("slash", "C:/Work/App/web", "t", 1),
            Session("apple", @"C:\Work\Apple", "t", 0),
        };
        var b = new AgentSessionBrowser { Windows = true };
        b.Open(@"C:\Work\App\", null);
        var r = new AgentSessionBrowser { Windows = true };
        r.Open(@"C:\Work\App", @"C:\Work\App\.git");

        // Act
        b.Load(sessions);
        r.Load([Session("repo", @"c:\work\app\x", "t", 1, repo: @"c:\work\app\.git")]);

        // Assert
        await Assert.That(Ids(b)).IsEqualTo("in,same,slash");
        await Assert.That(b.ScopeName).IsEqualTo("App");
        await Assert.That(Ids(r)).IsEqualTo("repo");
        await Assert.That(r.ScopeName).IsEqualTo("App");
    }

    [Test]
    public async Task On_linux_folders_differ_by_case()
    {
        // Arrange
        var b = new AgentSessionBrowser { Windows = false };
        b.Open("/w/App", null);

        // Act
        b.Load(Sample);

        // Assert
        await Assert.That(b.Shown).IsEmpty();
    }

    [Test]
    [Arguments(@"C:\", true, @"C:\", "")]
    [Arguments(@"C:\x\\", true, @"C:\x", "x")]
    [Arguments("/", false, "/", "")]
    [Arguments("/a/b//", false, "/a/b", "b")]
    [Arguments(@"/a\b", false, @"/a\b", @"a\b")]
    public async Task Paths_keep_their_root_when_trimmed_and_name_their_last_part(string path, bool windows, string trimmed, string name)
    {
        // Arrange

        // Act
        string t = SessionPaths.Trim(path, windows);
        string n = SessionPaths.Name(path, windows);

        // Assert
        await Assert.That(t).IsEqualTo(trimmed);
        await Assert.That(n).IsEqualTo(name);
    }

    [Test]
    [Arguments("/w/app", "/", false, true)]
    [Arguments(@"D:\x", @"C:\", true, false)]
    [Arguments(@"C:\x", @"c:\", true, true)]
    [Arguments("/w/apple", "/w/app", false, false)]
    public async Task A_folder_is_under_a_root(string path, string root, bool windows, bool expected)
    {
        // Arrange

        // Act
        bool under = SessionPaths.IsUnder(path, root, windows);

        // Assert
        await Assert.That(under).IsEqualTo(expected);
    }

    [Test]
    [Arguments("/w/app", false, '/')]
    [Arguments(@"C:\w\app", false, '/')]
    [Arguments(@"C:\w/app", true, '\\')]
    [Arguments("C:/w\\app", true, '/')]
    [Arguments("app", true, '\\')]
    [Arguments("app", false, '/')]
    public async Task A_path_uses_its_first_separator_else_the_platforms(string path, bool windows, char expected)
    {
        // Arrange

        // Act
        char sep = SessionPaths.SeparatorIn(path, windows);

        // Assert
        await Assert.That(sep).IsEqualTo(expected);
    }

    [Test]
    public async Task When_is_written_relative_to_today()
    {
        // Arrange
        var now = new DateTime(2026, 12, 6, 15, 0, 0, DateTimeKind.Local);
        DateTime Utc(DateTime local) => local.ToUniversalTime();

        // Act
        string today = AgentSessionText.When(Utc(new DateTime(2026, 12, 6, 9, 5, 0, DateTimeKind.Local)), now);
        string yesterday = AgentSessionText.When(Utc(new DateTime(2026, 12, 5, 9, 5, 0, DateTimeKind.Local)), now);
        string weekday = AgentSessionText.When(Utc(new DateTime(2026, 12, 2, 9, 5, 0, DateTimeKind.Local)), now);
        string thisYear = AgentSessionText.When(Utc(new DateTime(2026, 3, 2, 9, 5, 0, DateTimeKind.Local)), now);
        string lastYear = AgentSessionText.When(Utc(new DateTime(2025, 3, 2, 9, 5, 0, DateTimeKind.Local)), now);
        string stamp = AgentSessionText.Stamp(Utc(new DateTime(2026, 12, 6, 9, 5, 0, DateTimeKind.Local)));

        // Assert
        await Assert.That(today).IsEqualTo("09:05");
        await Assert.That(yesterday).IsEqualTo("yesterday");
        await Assert.That(weekday).IsEqualTo("Wed");
        await Assert.That(thisYear).IsEqualTo("2 Mar");
        await Assert.That(lastYear).IsEqualTo("2 Mar 2025");
        await Assert.That(stamp).IsEqualTo("2026-12-06 09:05");
    }

    [Test]
    public async Task Agents_are_named_by_the_catalog()
    {
        // Arrange

        // Act
        string claude = AgentSessionText.Agent("claude-code");
        string copilot = AgentSessionText.Agent("copilot-cli");
        string unknown = AgentSessionText.Agent("mystery");

        // Assert
        await Assert.That(claude).IsEqualTo("Claude");
        await Assert.That(copilot).IsEqualTo("Copilot");
        await Assert.That(unknown).IsEqualTo("mystery");
    }

    // ---- In a window ------------------------------------------------------------------------------

    private sealed class FakeWindow : IAgentSessionsWindow
    {
        public Theme Theme { get; } = new();
        public bool SuppressText { get; set; }
        public int Redraws;
        public readonly List<string> Toasts = [];
        public readonly List<(string[] Argv, string Directory, string Title, bool NewTab)> Resumed = [];
        public HashSet<string> Programs = ["claude", "copilot"];
        public string? Failure;

        public void Redraw() => Redraws++;
        public void Toast(ToastKind kind, string title, string? detail = null) => Toasts.Add(detail is null ? title : $"{title}: {detail}");
        public bool AgentProgramFound(string program) => Programs.Contains(program);

        public string? ResumeSession(string[] argv, string directory, string title, bool newTab)
        {
            if (Failure is not null) return Failure;
            Resumed.Add((argv, directory, title, newTab));
            return null;
        }
    }

    private sealed class Harness
    {
        public readonly FakeWindow Window = new();
        public readonly ResumedSessions Resumed = new();
        public readonly AgentSessionCatalog Catalog;
        public readonly WindowAgentSessions Sut;
        public readonly string App;
        public readonly List<string> Jumps = [];
        public string? OpenId;

        public Harness(string root)
        {
            App = Path.Combine(root, "app");
            Directory.CreateDirectory(Path.Combine(App, ".git"));
            string projects = Path.Combine(root, "claude", "projects", "-app");
            Directory.CreateDirectory(projects);
            Write(projects, "aaaaaaaa-0000-4000-8000-000000000001", "First session", 1);
            Write(projects, "aaaaaaaa-0000-4000-8000-000000000002", new string('L', 60), 2);
            string copilot = Path.Combine(root, "copilot", "session-state", "cccccccc-0000-4000-8000-000000000003");
            Directory.CreateDirectory(copilot);
            File.WriteAllText(Path.Combine(copilot, "workspace.yaml"), $"id: cccccccc-0000-4000-8000-000000000003\ncwd: {Path.Combine(root, "gone")}\nclient_name: cli\nlast_client_name: cli\nname: Gone folder\nuser_named: false\nsummary_count: 0\nfork_count: 0\n");
            File.SetLastWriteTimeUtc(Path.Combine(copilot, "workspace.yaml"), T0.AddHours(3));
            Catalog = new AgentSessionCatalog(Path.Combine(root, "claude"), Path.Combine(root, "copilot"));
            Sut = new WindowAgentSessions(Window, Catalog, Resumed)
            {
                JumpToOpen = id =>
                {
                    if (id != OpenId) return false;
                    Jumps.Add(id);
                    return true;
                },
            };
        }

        private void Write(string dir, string id, string title, int hour)
        {
            string file = Path.Combine(dir, id + ".jsonl");
            File.WriteAllText(file,
                "{\"type\":\"user\",\"cwd\":\"" + App.Replace("\\", "\\\\", StringComparison.Ordinal) + "\",\"timestamp\":\"2026-12-01T09:00:00Z\",\"message\":{\"content\":\"made up\"}}\n" +
                $$"""{"type":"ai-title","aiTitle":"{{title}}"}""" + "\n");
            File.SetLastWriteTimeUtc(file, T0.AddHours(hour));
        }

        public async Task OpenAsync(string? dir = null, bool loaded = true)
        {
            Sut.Open(dir ?? App, OpenId is null ? [] : [OpenId], id => id.EndsWith('1') ? 2.5 : null, 0);
            if (!loaded) return;
            await Catalog.ScanAsync();
            Sut.Poll();
        }

        public void Key(uint key, ushort mod = 0) => Sut.Key(key, mod, 0);
    }

    [Test]
    public async Task Opening_scans_in_the_background_and_lists_the_repository_newest_first()
    {
        // Arrange
        var h = new Harness(_root.FullName);

        // Act
        await h.OpenAsync();

        // Assert
        await Assert.That(h.Sut.IsOpen).IsTrue();
        await Assert.That(h.Sut.Browser.Loaded).IsTrue();
        await Assert.That(h.Sut.Browser.Shown.Count).IsEqualTo(2);
        await Assert.That(h.Sut.Browser.Current!.Id).IsEqualTo("aaaaaaaa-0000-4000-8000-000000000002");
        await Assert.That(h.Sut.IsAnimating(0)).IsTrue(); // fading in
    }

    [Test]
    public async Task Opening_again_shows_the_last_scan_at_once()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();
        h.Key(Sdl.K_ESCAPE);

        // Act
        await h.OpenAsync(loaded: false);
        bool loadedBeforeScan = h.Sut.Browser.Loaded;
        await h.Catalog.ScanAsync();
        h.Sut.Poll();

        // Assert
        await Assert.That(loadedBeforeScan).IsTrue();
        await Assert.That(h.Sut.Browser.Shown.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Enter_resumes_in_a_split_and_shift_enter_in_a_new_tab()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();

        // Act
        h.Key(Sdl.K_DOWN);
        h.Key(Sdl.K_RETURN);
        bool closedAfterEnter = !h.Sut.IsOpen;
        await h.OpenAsync();
        h.Key(Sdl.K_RETURN, Sdl.KMOD_SHIFT);

        // Assert
        await Assert.That(closedAfterEnter).IsTrue();
        await Assert.That(h.Window.Resumed.Count).IsEqualTo(2);
        var split = h.Window.Resumed[0];
        await Assert.That(string.Join(" ", split.Argv)).IsEqualTo("claude --resume aaaaaaaa-0000-4000-8000-000000000001");
        await Assert.That(split.Directory).IsEqualTo(h.App);
        await Assert.That(split.Title).IsEqualTo("First session");
        await Assert.That(split.NewTab).IsFalse();
        var tab = h.Window.Resumed[1];
        await Assert.That(tab.NewTab).IsTrue();
        await Assert.That(tab.Title.Length).IsEqualTo(40); // a long title is cut for the tab
        await Assert.That(h.Resumed.Contains("claude-code\naaaaaaaa-0000-4000-8000-000000000001")).IsTrue();
    }

    [Test]
    public async Task A_session_open_in_a_pane_is_jumped_to_instead_of_started_again()
    {
        // Arrange
        var h = new Harness(_root.FullName) { OpenId = "aaaaaaaa-0000-4000-8000-000000000002" };
        await h.OpenAsync();

        // Act
        h.Key(Sdl.K_KP_ENTER);

        // Assert
        await Assert.That(h.Jumps).Contains("aaaaaaaa-0000-4000-8000-000000000002");
        await Assert.That(h.Window.Resumed).IsEmpty();
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task A_session_whose_folder_is_gone_or_whose_agent_is_missing_is_not_started()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();
        h.Key(Sdl.K_TAB); // every folder: the Copilot session in a removed folder is first
        h.Key(Sdl.K_UP);

        // Act
        h.Key(Sdl.K_RETURN);
        h.Key(Sdl.K_DOWN);
        h.Window.Programs.Clear();
        h.Key(Sdl.K_RETURN);
        h.Window.Programs.Add("claude");
        h.Window.Failure = "no room";
        h.Key(Sdl.K_RETURN);

        // Assert
        await Assert.That(h.Window.Resumed).IsEmpty();
        await Assert.That(h.Window.Toasts.Count).IsEqualTo(3);
        await Assert.That(h.Window.Toasts[0]).Contains("no longer exists");
        await Assert.That(h.Window.Toasts[1]).Contains("claude isn't on PATH");
        await Assert.That(h.Window.Toasts[2]).Contains("no room");
        await Assert.That(h.Sut.IsOpen).IsTrue();
    }

    [Test]
    public async Task An_agent_without_a_resume_command_is_said_so()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        var aider = new PastSession("aider", "abc", h.App, null, null, T0, T0, "/f");

        // Act
        string? problem = h.Sut.Start(aider, newTab: false);

        // Assert
        await Assert.That(problem).IsEqualTo("Aider has no resume command");
    }

    [Test]
    public async Task Typing_filters_and_d_shows_details_unless_filtering()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();

        // Act
        h.Key('d');
        bool details = h.Sut.Browser.Details;
        bool dSwallowed = h.Window.SuppressText;
        h.Key('d');
        h.Key('/');
        bool slashSwallowed = h.Window.SuppressText;
        h.Key('d');
        bool dTyped = !h.Window.SuppressText; // its text event goes to the filter
        h.Sut.Text("first", 0);
        string shown = string.Join(",", h.Sut.Browser.Shown.Select(s => s.Title));
        h.Key(Sdl.K_BACKSPACE);

        // Assert
        await Assert.That(details).IsTrue();
        await Assert.That(dSwallowed).IsTrue();
        await Assert.That(slashSwallowed).IsTrue();
        await Assert.That(dTyped).IsTrue();
        await Assert.That(shown).IsEqualTo("First session");
        await Assert.That(h.Sut.Browser.Filter).IsEqualTo("firs");
    }

    [Test]
    public async Task A_shifted_d_and_a_slash_typed_as_text_filter()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();

        // Act
        h.Key('d', Sdl.KMOD_SHIFT);
        bool shiftedTyped = !h.Window.SuppressText;
        h.Sut.Text("/", 0);
        bool filtering = h.Sut.Browser.Filtering;
        string filterAfterSlash = h.Sut.Browser.Filter;
        h.Sut.Text("\u0007", 0);
        h.Key('x', Sdl.KMOD_CTRL);
        bool ctrlSwallowed = h.Window.SuppressText;

        // Assert
        await Assert.That(shiftedTyped).IsTrue();
        await Assert.That(filtering).IsTrue();
        await Assert.That(filterAfterSlash).IsEqualTo("");
        await Assert.That(ctrlSwallowed).IsTrue();
    }

    [Test]
    public async Task Arrows_and_pages_move_and_escape_closes()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();

        // Act
        h.Key(Sdl.K_PAGEDOWN);
        int down = h.Sut.Browser.Selected;
        h.Key(Sdl.K_PAGEUP);
        int up = h.Sut.Browser.Selected;
        h.Key(Sdl.K_UP);
        h.Key(Sdl.K_ESCAPE);

        // Assert
        await Assert.That(down).IsEqualTo(1);
        await Assert.That(up).IsEqualTo(0);
        await Assert.That(h.Sut.IsOpen).IsFalse();
    }

    [Test]
    public async Task A_click_outside_the_panel_closes_and_a_pointer_off_the_list_selects_nothing()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync();

        // Act
        h.Sut.MouseMove(-10, -10, 0);
        int selected = h.Sut.Browser.Selected;
        h.Sut.MouseDown(-10, -10, 0);

        // Assert
        await Assert.That(selected).IsEqualTo(0);
        await Assert.That(h.Sut.IsOpen).IsFalse();
        await Assert.That(h.Window.Resumed).IsEmpty();
    }

    [Test]
    public async Task Closing_while_the_scan_runs_drops_its_result()
    {
        // Arrange
        var h = new Harness(_root.FullName);
        await h.OpenAsync(loaded: false);

        // Act
        bool loadedAtClose = h.Sut.Browser.Loaded; // false unless the scan beat Open's own look
        h.Sut.Close(0);
        await h.Catalog.ScanAsync();
        h.Sut.Poll();

        // Assert
        await Assert.That(h.Sut.IsOpen).IsFalse();
        await Assert.That(h.Sut.Browser.Loaded).IsEqualTo(loadedAtClose);
        await Assert.That(h.Sut.IsAnimating(100_000)).IsFalse();
    }
}
