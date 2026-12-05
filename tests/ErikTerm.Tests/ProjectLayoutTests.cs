using ErikTerm.App.Ipc;
using ErikTerm.App.Session;
using ErikTerm.Ui;
using ErikTerm.Ui.AgentStatus;

namespace ErikTerm.Tests;

/// <summary>The layout file: writing, reading back, and what a broken one reports (Session/ProjectLayouts.cs).</summary>
public class LayoutTomlTests
{
    /// <summary>claude | (npm run dev / shell), relative to the project.</summary>
    private static ProjectLayout ThreePanes()
    {
        var layout = new ProjectLayout { Name = "web", Title = "web", Color = "blue", Root = "~/src/web", Relative = true };
        var claude = new SessionPane { Cwd = "." };
        var dev = new SessionPane { Cwd = "frontend" };
        var shell = new SessionPane { Cwd = "." };
        layout.Tree = new SessionNode
        {
            Axis = "horizontal", Ratio = 0.55,
            First = new SessionNode { Pane = claude },
            Second = new SessionNode
            {
                Axis = "vertical", Ratio = 0.4,
                First = new SessionNode { Pane = dev },
                Second = new SessionNode { Pane = shell },
            },
        };
        layout.Commands[claude] = LayoutCommand.FromLine("claude");
        layout.Commands[dev] = LayoutCommand.FromArgv(["npm", "run", "dev"]);
        return layout;
    }

    /// <summary>"cwd | command" for each pane, in order.</summary>
    private static List<string> Panes(ProjectLayout layout) =>
        SessionLayout.Leaves(layout.Tree).Select(p => $"{p.Cwd} | {layout.CommandOf(p)?.Display}").ToList();

    [Test]
    public async Task ATabRoundTripsThroughItsFile()
    {
        // Arrange
        var layout = ThreePanes();

        // Act
        string text = LayoutToml.Write(layout);
        var (back, problems) = LayoutToml.Parse(text, "web");

        // Assert
        await Assert.That(problems).IsEmpty();
        await Assert.That(back).IsNotNull();
        await Assert.That((back!.Name, back.Title, back.Color, back.Root, back.Relative)).IsEqualTo(("web", "web", "blue", "~/src/web", true));
        await Assert.That(Panes(back)).IsEquivalentTo(Panes(layout), CollectionOrdering.Matching);
        await Assert.That(LayoutToml.Write(back)).IsEqualTo(text);
    }

    [Test]
    public async Task TheSplitsKeepTheirDirectionAndRatio()
    {
        // Arrange
        string text = LayoutToml.Write(ThreePanes());

        // Act
        var back = LayoutToml.Parse(text, "web").Layout!;

        // Assert
        await Assert.That((back.Tree.Axis, back.Tree.Ratio)).IsEqualTo(("horizontal", 0.55));
        await Assert.That((back.Tree.Second!.Axis, back.Tree.Second.Ratio)).IsEqualTo(("vertical", 0.4));
        await Assert.That(text).Contains("[layout.second.first]");
    }

    [Test]
    public async Task ACommandLineAndAnArgvAreKeptApart()
    {
        // Arrange
        string text = LayoutToml.Write(ThreePanes());

        // Act
        var back = LayoutToml.Parse(text, "web").Layout!;
        var commands = SessionLayout.Leaves(back.Tree).Select(back.CommandOf).ToList();

        // Assert
        await Assert.That(text).Contains("command = \"claude\"");
        await Assert.That(text).Contains("command = [\"npm\", \"run\", \"dev\"]");
        await Assert.That(commands[0]!.Line).IsEqualTo("claude");
        await Assert.That(commands[1]!.Argv).IsEquivalentTo(["npm", "run", "dev"], CollectionOrdering.Matching);
        await Assert.That(commands[2]).IsNull();
    }

    [Test]
    public async Task OnePaneIsJustALayoutTable()
    {
        // Arrange
        const string text = "[layout]\ncwd = \"~/notes\"\ncommand = \"nvim todo.md\"\n";

        // Act
        var (layout, problems) = LayoutToml.Parse(text, "notes");

        // Assert
        await Assert.That(problems).IsEmpty();
        await Assert.That(layout!.PaneCount).IsEqualTo(1);
        await Assert.That(Panes(layout)).IsEquivalentTo(["~/notes | nvim todo.md"]);
        await Assert.That(layout.Relative).IsFalse();
    }

    [Test]
    public async Task AnEmptyCommandIsAShell()
    {
        // Arrange
        const string text = "[layout]\ncwd = \".\"\ncommand = \"\"\n";

        // Act
        var layout = LayoutToml.Parse(text, "x").Layout!;

        // Assert
        await Assert.That(layout.Commands).IsEmpty();
    }

    [Test]
    [Arguments("[layout\ncwd = \".\"", "line 1")]
    [Arguments("title = \"x\"\n", "no [layout] table")]
    [Arguments("layout = 3\n", "layout must be a table")]
    [Arguments("[layout]\nsplit = \"horizontal\"\n[layout.first]\ncwd = \".\"\n", "a split needs both [layout.first] and [layout.second]")]
    [Arguments("[layout]\nsplit = \"diagonal\"\n[layout.first]\n[layout.second]\n", "line 2: layout.split must be")]
    [Arguments("[layout]\nratio = 1.5\n[layout.first]\n[layout.second]\n", "line 2: layout.ratio must be a number between 0 and 1")]
    [Arguments("[layout]\nratio = \"half\"\n[layout.first]\n[layout.second]\n", "layout.ratio must be a number")]
    [Arguments("[layout]\ncommand = 42\n", "line 2: layout.command must be a command line")]
    [Arguments("[layout]\ncommand = [\"a\", 1]\n", "layout.command must be a command line")]
    [Arguments("[layout]\ncommand = \"rm x\\nreboot\"\n", "without control characters")]
    [Arguments("[layout]\ncwd = 7\n", "line 2: layout.cwd must be a string")]
    [Arguments("relative = \"yes\"\n[layout]\n", "line 1: relative must be true or false")]
    public async Task ABrokenFileSaysWhatIsWrongAndOpensNothing(string text, string expected)
    {
        // Arrange (the cases)

        // Act
        var (layout, problems) = LayoutToml.Parse(text, "broken");

        // Assert
        await Assert.That(layout).IsNull();
        await Assert.That(string.Join("\n", problems)).Contains(expected);
    }

    [Test]
    public async Task UnknownKeysAreReportedButTheLayoutStillOpens()
    {
        // Arrange
        const string text = "colour = \"red\"\n[layout]\ncwd = \".\"\ncomand = \"claude\"\n";

        // Act
        var (layout, problems) = LayoutToml.Parse(text, "typo");

        // Assert
        await Assert.That(layout).IsNotNull();
        await Assert.That(problems).IsEquivalentTo(["line 1: unknown key 'colour'", "line 4: layout: unknown key 'comand' (a pane has cwd, command and profile)"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task MoreThanThirtyTwoPanesIsRefused()
    {
        // Arrange: a balanced tree, six splits deep: 64 panes.
        var sb = new System.Text.StringBuilder();
        void Node(string path, int depth)
        {
            if (depth == 6) { sb.Append('[').Append(path).Append("]\ncwd = \".\"\n"); return; }
            sb.Append('[').Append(path).Append("]\nsplit = \"vertical\"\n");
            Node(path + ".first", depth + 1);
            Node(path + ".second", depth + 1);
        }
        Node("layout", 0);

        // Act
        var (layout, problems) = LayoutToml.Parse(sb.ToString(), "huge");

        // Assert
        await Assert.That(layout).IsNull();
        await Assert.That(problems).Count().IsEqualTo(1);
        await Assert.That(problems[0]).EndsWith("more than 32 panes");
    }

    [Test]
    public async Task DeeplyNestedSplitsAreRefused()
    {
        // Arrange: a chain of splits, each second half split again.
        var sb = new System.Text.StringBuilder();
        string path = "layout";
        for (int i = 0; i < 40; i++)
        {
            sb.Append('[').Append(path).Append("]\nsplit = \"vertical\"\n[").Append(path).Append(".first]\ncwd = \".\"\n");
            path += ".second";
        }
        sb.Append('[').Append(path).Append("]\ncwd = \".\"\n");

        // Act
        var (layout, problems) = LayoutToml.Parse(sb.ToString(), "huge");

        // Assert
        await Assert.That(layout).IsNull();
        await Assert.That(string.Join("\n", problems)).Contains("splits nested more than 24 deep");
    }

    [Test]
    public async Task NamesWithQuotesAndBackslashesAreWrittenAsTomlStrings()
    {
        // Arrange
        var pane = new SessionPane { Cwd = "C:\\src\\my \"app\"" };
        var layout = new ProjectLayout { Name = "app", Tree = new SessionNode { Pane = pane } };
        layout.Commands[pane] = LayoutCommand.FromArgv(["echo", "a \"b\" \\c"]);

        // Act
        var back = LayoutToml.Parse(LayoutToml.Write(layout), "app").Layout!;
        var leaf = SessionLayout.Leaves(back.Tree)[0];

        // Assert
        await Assert.That(leaf.Cwd).IsEqualTo("C:\\src\\my \"app\"");
        await Assert.That(back.CommandOf(leaf)!.Argv).IsEquivalentTo(["echo", "a \"b\" \\c"], CollectionOrdering.Matching);
    }
}

/// <summary>Folders: relative to a project, "~" for home, resolved again when a layout opens.</summary>
public class LayoutFolderTests
{
    private static readonly string Home = OperatingSystem.IsWindows() ? "C:\\Users\\me" : "/home/me";
    private static string P(string unix) => OperatingSystem.IsWindows() ? "C:" + unix.Replace('/', '\\') : unix;

    [Test]
    public async Task FoldersInOneRepositoryShareItsRoot()
    {
        // Arrange
        string? Repo(string d) => d.StartsWith(P("/src/web"), StringComparison.Ordinal) ? P("/src/web") : d.StartsWith(P("/src/api"), StringComparison.Ordinal) ? P("/src/api") : null;

        // Act
        var same = LayoutFolders.ProjectRoot([P("/src/web"), P("/src/web/frontend")], Repo);
        var two = LayoutFolders.ProjectRoot([P("/src/web"), P("/src/api")], Repo);
        var outside = LayoutFolders.ProjectRoot([P("/src/web"), P("/tmp")], Repo);
        var unknown = LayoutFolders.ProjectRoot([P("/src/web"), null], Repo);

        // Assert
        await Assert.That(same).IsEqualTo(P("/src/web"));
        await Assert.That(two).IsNull();
        await Assert.That(outside).IsNull();
        await Assert.That(unknown).IsNull();
    }

    [Test]
    public async Task RelativeFoldersUseForwardSlashes()
    {
        // Arrange
        string root = P("/src/web");

        // Act
        string self = LayoutFolders.Relativize(P("/src/web"), root);
        string deep = LayoutFolders.Relativize(P("/src/web/apps/site"), root);

        // Assert
        await Assert.That(self).IsEqualTo(".");
        await Assert.That(deep).IsEqualTo("apps/site");
    }

    [Test]
    public async Task HomeIsWrittenAsTilde()
    {
        // Arrange
        string inside = Path.Combine(Home, "src", "web");

        // Act
        string shortened = LayoutFolders.Shorten(inside, Home);
        string home = LayoutFolders.Shorten(Home, Home);
        string other = LayoutFolders.Shorten(P("/opt/x"), Home);

        // Assert
        await Assert.That(shortened).IsEqualTo("~/src/web");
        await Assert.That(home).IsEqualTo("~");
        await Assert.That(other).IsEqualTo(P("/opt/x"));
    }

    [Test]
    public async Task FoldersResolveAgainstTheBaseHomeOrNothing()
    {
        // Arrange
        bool windows = OperatingSystem.IsWindows();

        // Act
        var relative = LayoutFolders.Resolve("frontend", P("/src/web"), Home, windows);
        var dot = LayoutFolders.Resolve(".", P("/src/web"), Home, windows);
        var tilde = LayoutFolders.Resolve("~/notes", P("/src/web"), Home, windows);
        var absolute = LayoutFolders.Resolve(P("/etc"), P("/src/web"), Home, windows);
        var none = LayoutFolders.Resolve(null, P("/src/web"), Home, windows);
        var noBase = LayoutFolders.Resolve("frontend", null, Home, windows);

        // Assert
        await Assert.That(relative).IsEqualTo(Path.GetFullPath(P("/src/web/frontend")));
        await Assert.That(dot).IsEqualTo(Path.GetFullPath(P("/src/web")));
        await Assert.That(tilde).IsEqualTo(Path.GetFullPath(Path.Combine(Home, "notes")));
        await Assert.That(absolute).IsEqualTo(Path.GetFullPath(P("/etc")));
        await Assert.That(none).IsEqualTo(Path.GetFullPath(P("/src/web")));
        await Assert.That(noBase).IsNull();
    }

    [Test]
    public async Task ARelativeLayoutOpensInTheRepositoryItIsOpenedFrom()
    {
        // Arrange
        var layout = new ProjectLayout { Name = "web", Relative = true, Root = P("/src/web") };
        string? Repo(string d) => d.StartsWith(P("/src/clone"), StringComparison.Ordinal) ? P("/src/clone") : null;
        bool windows = OperatingSystem.IsWindows();

        // Act
        var inClone = LayoutFolders.BaseFor(layout, P("/src/clone/docs"), Repo, Home, windows);
        var outside = LayoutFolders.BaseFor(layout, P("/tmp"), Repo, Home, windows);
        layout.Relative = false;
        var fixedRoot = LayoutFolders.BaseFor(layout, P("/src/clone/docs"), Repo, Home, windows);

        // Assert
        await Assert.That(inClone).IsEqualTo(P("/src/clone"));
        await Assert.That(outside).IsEqualTo(Path.GetFullPath(P("/src/web")));
        await Assert.That(fixedRoot).IsEqualTo(Path.GetFullPath(P("/src/web")));
    }
}

/// <summary>What a pane's entry runs, taken from what it runs now.</summary>
public class LayoutCaptureTests
{
    [Test]
    public async Task AShellPaneRunsNothing()
    {
        // Arrange (a shell in the foreground, or nothing known)

        // Act
        var zsh = ProjectLayouts.CaptureCommand("zsh", ["-zsh"], null, null);
        var none = ProjectLayouts.CaptureCommand(null, null, null, null);

        // Assert
        await Assert.That(zsh).IsNull();
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task AnAgentStartsFreshWhateverItWasStartedWith()
    {
        // Arrange
        string[] argv = ["claude", "--resume", "abc-123"];

        // Act
        var command = ProjectLayouts.CaptureCommand("claude", argv, AgentCatalog.Claude, "claude --resume abc-123");

        // Assert
        await Assert.That(command!.Line).IsEqualTo("claude");
    }

    [Test]
    public async Task TheCommandLineTheShellReportedWins()
    {
        // Arrange
        string[] argv = ["node", "/usr/lib/node_modules/npm/bin/npm-cli.js", "run", "dev"];

        // Act
        var command = ProjectLayouts.CaptureCommand("node", argv, null, "npm run dev");

        // Assert
        await Assert.That(command!.Line).IsEqualTo("npm run dev");
    }

    [Test]
    public async Task ARenamedProcessIsACommandLine()
    {
        // Arrange: node's process.title puts "npm run dev" in argv[0], with the rest of the old argv blanked.
        string[] argv = ["npm run dev", "", ""];

        // Act
        var command = ProjectLayouts.CaptureCommand("npm run dev", argv, null, null);

        // Assert
        await Assert.That(command!.Line).IsEqualTo("npm run dev");
    }

    [Test]
    public async Task OtherwiseTheForegroundArgvIsKept()
    {
        // Arrange
        string[] argv = ["btop", "--utf-force"];

        // Act
        var command = ProjectLayouts.CaptureCommand("btop", argv, null, null);
        var nameOnly = ProjectLayouts.CaptureCommand("htop", null, null, null);
        var unsafeArgs = ProjectLayouts.CaptureCommand("less", ["less", "a\nb"], null, null);

        // Assert
        await Assert.That(command!.Argv).IsEquivalentTo(argv, CollectionOrdering.Matching);
        await Assert.That(nameOnly!.Argv).IsEquivalentTo(["htop"]);
        await Assert.That(unsafeArgs!.Argv).IsEquivalentTo(["less"]);
    }

    [Test]
    public async Task ATabBecomesALayoutRelativeToItsProject()
    {
        // Arrange
        string root = OperatingSystem.IsWindows() ? "C:\\src\\web" : "/src/web";
        var a = new SessionPane { Cwd = root, Program = new SessionProgram { Name = "claude" }, Agent = new SessionAgent { Id = "claude-code", SessionId = "x" } };
        var b = new SessionPane { Cwd = Path.Combine(root, "frontend"), Scrollback = ["old output"] };
        var tree = new SessionNode { Axis = "horizontal", Ratio = 0.5, First = new SessionNode { Pane = a }, Second = new SessionNode { Pane = b } };
        var commands = new Dictionary<SessionPane, LayoutCommand>(ReferenceEqualityComparer.Instance) { [a] = LayoutCommand.FromLine("claude") };

        // Act
        var relative = ProjectLayouts.FromTab("web", tree, commands, root, "web", null, "/home/me");
        var absolute = ProjectLayouts.FromTab("web", tree, commands, null, null, null, "/home/me");
        var leaves = SessionLayout.Leaves(relative.Tree);

        // Assert
        await Assert.That(leaves.Select(p => p.Cwd ?? "")).IsEquivalentTo([".", "frontend"], CollectionOrdering.Matching);
        await Assert.That(leaves.All(p => p.Program is null && p.Agent is null && p.Scrollback is null)).IsTrue();
        await Assert.That(relative.CommandOf(leaves[0])!.Line).IsEqualTo("claude");
        await Assert.That(relative.CommandOf(leaves[1])).IsNull();
        await Assert.That((relative.Relative, relative.Root)).IsEqualTo((true, root));
        await Assert.That(SessionLayout.Leaves(absolute.Tree)[1].Cwd).IsEqualTo(Path.Combine(root, "frontend"));
        await Assert.That(absolute.Relative).IsFalse();
    }
}

/// <summary>Opening: the plan of folders and processes, and the tree built from it.</summary>
public class LayoutPlanTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-layout-plan-" + Guid.NewGuid().ToString("N")[..8]);

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly string Home = Path.GetTempPath();

    private ProjectLayout Layout(params (string? Cwd, LayoutCommand? Command)[] panes)
    {
        var layout = new ProjectLayout { Name = "t", Relative = true, Root = _dir };
        SessionNode? tree = null;
        foreach (var (cwd, command) in panes.Reverse())
        {
            var pane = new SessionPane { Cwd = cwd };
            if (command is not null) layout.Commands[pane] = command;
            var leaf = new SessionNode { Pane = pane };
            tree = tree is null ? leaf : new SessionNode { Axis = "vertical", Ratio = 0.5, First = leaf, Second = tree };
        }
        layout.Tree = tree!;
        return layout;
    }

    [Test]
    public async Task EachPaneGetsItsFolderAndProcess()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(_dir, "frontend"));
        var layout = Layout((".", LayoutCommand.FromLine("claude")), ("frontend", LayoutCommand.FromArgv(["btop"])), (".", null));
        bool windows = OperatingSystem.IsWindows();

        // Act
        var plan = ProjectLayouts.Plan(layout, _dir, _ => null, _ => true, Home, windows);

        // Assert
        await Assert.That(plan.Warnings).IsEmpty();
        await Assert.That(plan.Panes.Select(p => p.Cwd ?? "")).IsEquivalentTo([_dir, Path.Combine(_dir, "frontend"), _dir], CollectionOrdering.Matching);
        string[] viaShell = windows ? ["cmd.exe", "/c", "claude"] : ["/bin/sh", "-c", "claude"];
        await Assert.That(plan.Panes[0].Argv).IsEquivalentTo(viaShell, CollectionOrdering.Matching);
        await Assert.That(plan.Panes[1].Argv).IsEquivalentTo(["btop"]);
        await Assert.That(plan.Panes[2].Argv).IsNull();
    }

    [Test]
    public async Task AMissingFolderOrProgramFallsBackWithAWarning()
    {
        // Arrange
        Directory.CreateDirectory(_dir);
        var layout = Layout(("gone", null), (".", LayoutCommand.FromArgv(["no-such-program-xyz"])));

        // Act
        var plan = ProjectLayouts.Plan(layout, _dir, _ => null, _ => false, Home, OperatingSystem.IsWindows());

        // Assert
        await Assert.That(plan.Panes[0].Cwd).IsEqualTo(_dir);
        await Assert.That(plan.Panes[1].Argv).IsNull();
        await Assert.That(plan.Warnings).Count().IsEqualTo(2);
        await Assert.That(plan.Warnings[0]).StartsWith("gone doesn't exist: opened in ");
        await Assert.That(plan.Warnings[1]).IsEqualTo("no-such-program-xyz isn't on PATH: a shell instead");
    }

    [Test]
    public async Task TheTreeIsBuiltWithEachPaneAtItsPlace()
    {
        // Arrange: claude | (dev / shell), read from its file.
        const string text = """
            [layout]
            split = "horizontal"
            ratio = 0.6
            [layout.first]
            command = "claude"
            [layout.second]
            split = "vertical"
            [layout.second.first]
            command = "npm run dev"
            [layout.second.second]
            """;
        var layout = LayoutToml.Parse(text, "web").Layout!;
        var plan = ProjectLayouts.Plan(layout, null, _ => null, _ => true, Home, OperatingSystem.IsWindows());
        var bounds = new RectI(0, 0, 1000, 600);

        // Act
        var spawnedAt = new List<(string Name, RectI Rect)>();
        var built = new List<string>();
        var tree = SessionLayout.Spawn(plan.Root, bounds, 4, (i, _, rect) =>
        {
            string name = plan.Panes[i].Display ?? "shell";
            spawnedAt.Add((name, rect));
            return name;
        }, built);
        var laidOut = new List<(string Pane, RectI Rect)>();
        tree.Layout(bounds, 4, laidOut);

        // Assert
        await Assert.That(built).IsEquivalentTo(["claude", "npm run dev", "shell"], CollectionOrdering.Matching);
        await Assert.That(laidOut).IsEquivalentTo(spawnedAt, CollectionOrdering.Matching);
        await Assert.That(laidOut[0].Rect.W).IsGreaterThan(laidOut[1].Rect.W);
        await Assert.That(laidOut[1].Rect.X).IsEqualTo(laidOut[2].Rect.X);
    }
}

/// <summary>layouts/NAME.toml next to the config file.</summary>
public class LayoutStoreTests
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "et-layouts-" + Guid.NewGuid().ToString("N")[..8]);

    [After(Test)]
    public void Cleanup()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ProjectLayout One(string name)
    {
        var pane = new SessionPane { Cwd = "." };
        var layout = new ProjectLayout { Name = name, Relative = true, Tree = new SessionNode { Pane = pane } };
        layout.Commands[pane] = LayoutCommand.FromLine("claude");
        return layout;
    }

    [Test]
    public async Task LayoutsLiveNextToTheConfigFile()
    {
        // Arrange
        string config = Path.Combine(_dir, "erikterm.toml");

        // Act
        string dir = LayoutStore.DirectoryFor(config);

        // Assert
        await Assert.That(dir).IsEqualTo(Path.Combine(_dir, "layouts"));
    }

    [Test]
    public async Task SavedLayoutsAreListedLoadedAndDeleted()
    {
        // Arrange
        LayoutStore.Save(_dir, One("web"));
        LayoutStore.Save(_dir, One("API server"));
        File.WriteAllText(Path.Combine(_dir, ".hidden.toml"), "[layout]\n");
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "not a layout");

        // Act
        var names = LayoutStore.Names(_dir);
        var load = LayoutStore.Load(_dir, "WEB"); // case doesn't matter
        bool deleted = LayoutStore.Delete(_dir, "web");
        bool again = LayoutStore.Delete(_dir, "web");

        // Assert
        await Assert.That(names).IsEquivalentTo(["API server", "web"], CollectionOrdering.Matching);
        await Assert.That(load.Layout!.Name).IsEqualTo("web");
        await Assert.That(load.Problems).IsEmpty();
        await Assert.That((deleted, again)).IsEqualTo((true, false));
        await Assert.That(LayoutStore.Names(_dir)).IsEquivalentTo(["API server"]);
    }

    [Test]
    public async Task SavingAgainReplacesTheFile()
    {
        // Arrange
        LayoutStore.Save(_dir, One("web"));
        var two = One("web");
        two.Title = "second";

        // Act
        string path = LayoutStore.Save(_dir, two);

        // Assert
        await Assert.That(LayoutStore.Load(_dir, "web").Layout!.Title).IsEqualTo("second");
        await Assert.That(Directory.GetFiles(_dir)).IsEquivalentTo([path]);
    }

    [Test]
    public async Task AMissingOrBrokenLayoutIsAReasonNotACrash()
    {
        // Arrange
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "bad.toml"), "[layout]\nsplit = \"sideways\"\n[layout.first]\n[layout.second]\n");

        // Act
        var missing = LayoutStore.Load(_dir, "nope");
        var bad = LayoutStore.Load(_dir, "bad");
        var badName = LayoutStore.Load(_dir, "../etc/passwd");
        var noDir = LayoutStore.Names(Path.Combine(_dir, "nothing"));

        // Assert
        await Assert.That(missing.Layout).IsNull();
        await Assert.That(missing.Problems[0]).StartsWith("no layout named 'nope'");
        await Assert.That(bad.Layout).IsNull();
        await Assert.That(bad.Problems[0]).StartsWith("line 2: layout.split must be");
        await Assert.That(badName.Layout).IsNull();
        await Assert.That(noDir).IsEmpty();
    }

    [Test]
    [Arguments("web", true)]
    [Arguments("my project 2", true)]
    [Arguments("a.b_c-d", true)]
    [Arguments("", false)]
    [Arguments(".hidden", false)]
    [Arguments("-rf", false)]
    [Arguments("a/b", false)]
    [Arguments("..", false)]
    [Arguments(" padded", false)]
    [Arguments("dot.", false)]
    [Arguments("a,b", false)]
    public async Task NamesAreFileNamesEverywhere(string name, bool valid)
    {
        // Arrange (the cases)

        // Act
        bool result = LayoutStore.IsValidName(name);

        // Assert
        await Assert.That(result).IsEqualTo(valid);
    }

    [Test]
    [Arguments("web", "web")]
    [Arguments("my:app", "my-app")]
    [Arguments(".dotfiles", "dotfiles")]
    [Arguments("", "layout")]
    [Arguments("///", "layout")]
    public async Task AFolderNameBecomesASuggestedName(string folder, string expected)
    {
        // Arrange (the cases)

        // Act
        string name = LayoutStore.SuggestName(folder);

        // Assert
        await Assert.That(name).IsEqualTo(expected);
    }

    [Test]
    public async Task ALaunchWithALayoutAsksTheInstanceForIt()
    {
        // Arrange (a second `erikterm --layout web`)

        // Act
        var request = LaunchForwarder.Request(null, "/work", "/cfg/erikterm.toml", [], null, "web");
        var plain = LaunchForwarder.Request(null, "/work", "/cfg/erikterm.toml", [], null);

        // Assert
        await Assert.That((request.Command, request.OpenLayout, request.Cwd)).IsEqualTo(("new-window", "web", "/work"));
        await Assert.That(plain.OpenLayout).IsNull();
    }
}
