using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>A scratch folder, removed afterwards.</summary>
internal sealed class PromptTempDir : IDisposable
{
    // Short: tests put Unix sockets in here, and macOS's temp folder alone is about 50 bytes of the 103 a socket path may have.
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "etp-" + Guid.NewGuid().ToString("N")[..12]);

    public PromptTempDir() => Directory.CreateDirectory(Path);

    public string Sub(params string[] parts)
    {
        string dir = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string File(string relative, string content)
    {
        string file = System.IO.Path.Combine(Path, relative), folder = System.IO.Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(file, content);
        // A pretend repository: git, and so GitHead, takes a .git folder for a git directory only with objects and refs beside its HEAD.
        if (System.IO.Path.GetFileName(file) == "HEAD" && System.IO.Path.GetFileName(folder) == ".git")
        {
            Directory.CreateDirectory(System.IO.Path.Combine(folder, "objects"));
            Directory.CreateDirectory(System.IO.Path.Combine(folder, "refs"));
        }
        return file;
    }

    public void Dispose()
    {
        try
        {
            // git writes its objects read-only, which Windows won't delete.
            if (OperatingSystem.IsWindows())
                foreach (string file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                    System.IO.File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a scanner holding a file: the temp folder is cleaned up later */ }
    }
}

/// <summary>The .NET SDK a folder gets: global.json's version and rollForward against the installed SDKs, .NET 10 and 11 side by side.</summary>
public class DotnetSdkTests
{
    private static readonly SdkVersion[] Installed = [V("10.0.401"), V("10.0.403"), V("11.0.100"), V("11.0.200-preview.1.26101.5")];

    private static SdkVersion V(string text) => SdkVersion.Parse(text)!.Value;

    [Test]
    [Arguments("10.0.400", "latestPatch", "10.0.403")]
    [Arguments("10.0.401", "patch", "10.0.401")]
    [Arguments("10.0.402", "patch", "10.0.403")]
    [Arguments("10.0.403", "disable", "10.0.403")]
    [Arguments("10.0.402", "disable", null)]
    [Arguments("10.0.100", "latestFeature", "10.0.403")]
    [Arguments("10.0.100", "feature", "10.0.403")]
    [Arguments("10.0.500", "feature", null)]
    [Arguments("10.0.500", "minor", null)]
    [Arguments("10.0.500", "major", "11.0.100")]
    [Arguments("10.0.100", "latestMajor", "11.0.200-preview.1.26101.5")]
    [Arguments("11.0.100", "latestFeature", "11.0.200-preview.1.26101.5")]
    [Arguments("11.0.100", "latestPatch", "11.0.100")]
    [Arguments("9.0.100", "latestMinor", null)]
    public async Task RollForward_picks_the_installed_sdk_dotnet_would_use(string want, string rule, string? expected)
    {
        // Arrange
        var asked = V(want);

        // Act
        var chosen = DotnetSdk.Choose(asked, rule, allowPrerelease: true, Installed);

        // Assert
        await Assert.That(chosen?.Text).IsEqualTo(expected);
    }

    [Test]
    public async Task Prereleases_are_skipped_when_global_json_says_so()
    {
        // Arrange
        var asked = V("11.0.100");

        // Act
        var chosen = DotnetSdk.Choose(asked, "latestMajor", allowPrerelease: false, Installed);

        // Assert
        await Assert.That(chosen?.Text).IsEqualTo("11.0.100");
    }

    [Test]
    public async Task Versions_order_by_number_then_prerelease_before_release()
    {
        // Arrange
        var list = new[] { V("11.0.100"), V("11.0.100-rc.2.1"), V("11.0.100-rc.10.1"), V("10.0.403") };

        // Act
        var sorted = list.OrderBy(v => v).Select(v => v.Text).ToList();

        // Assert
        await Assert.That(sorted).IsEquivalentTo(["10.0.403", "11.0.100-rc.2.1", "11.0.100-rc.10.1", "11.0.100"], CollectionOrdering.Matching);
        await Assert.That(V("11.0.100-rc.2.25502.107").Short).IsEqualTo("11.0.100-rc.2");
    }

    [Test]
    public async Task Global_json_without_rollForward_means_latest_patch_and_without_version_the_latest_sdk()
    {
        // Arrange
        string pinned = """{ "sdk": { "version": "10.0.400" } }""";
        string bare = """{ "test": { "runner": "Microsoft.Testing.Platform" } }""";

        // Act
        var a = GlobalJson.Parse("/r/global.json", pinned)!;
        var b = GlobalJson.Parse("/r/global.json", bare)!;

        // Assert
        await Assert.That((a.Version?.Text, a.RollForward, a.AllowPrerelease)).IsEqualTo(("10.0.400", "latestPatch", true));
        await Assert.That((b.Version, b.RollForward)).IsEqualTo(((SdkVersion?)null, "latestMajor"));
    }

    [Test]
    public async Task Repositories_on_net_10_and_net_11_side_by_side_each_show_their_own_sdk()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string root = tmp.Sub("dotnet");
        tmp.File(Path.Combine("dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "");
        foreach (string v in (string[])["10.0.401", "10.0.403", "11.0.100"]) tmp.File(Path.Combine("dotnet", "sdk", v, "dotnet.dll"), "");
        string ten = tmp.Sub("repos", "on10", "src");
        string eleven = tmp.Sub("repos", "on11", "src");
        tmp.File(Path.Combine("repos", "on10", "global.json"), """{ "sdk": { "version": "10.0.400", "rollForward": "latestFeature" } }""");
        tmp.File(Path.Combine("repos", "on11", "global.json"), """{ "sdk": { "version": "11.0.100", "rollForward": "latestFeature" } }""");
        string none = tmp.Sub("repos", "plain");
        Func<string, string?> env = _ => null;

        // Act
        var a = DotnetSdk.Resolve(ten, root, env);
        var b = DotnetSdk.Resolve(eleven, root, env);
        var c = DotnetSdk.Resolve(none, root, env);

        // Assert
        await Assert.That(a).IsEqualTo(("10.0.403", false));
        await Assert.That(b).IsEqualTo(("11.0.100", false));
        await Assert.That(c).IsEqualTo(("11.0.100", false));
    }

    [Test]
    public async Task A_version_nothing_installed_matches_is_shown_as_missing()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string root = tmp.Sub("dotnet");
        tmp.File(Path.Combine("dotnet", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "");
        tmp.File(Path.Combine("dotnet", "sdk", "10.0.114", "dotnet.dll"), "");
        string repo = tmp.Sub("repo");
        tmp.File(Path.Combine("repo", "global.json"), """{ "sdk": { "version": "11.0.100", "rollForward": "latestFeature" } }""");

        // Act
        var result = DotnetSdk.Resolve(repo, root, _ => null);

        // Assert
        await Assert.That(result).IsEqualTo(("11.0.100", true));
    }

    [Test]
    public async Task Project_files_up_to_the_repository_root_mark_a_dotnet_or_node_folder()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string deep = tmp.Sub("repo", "src", "app");
        tmp.Sub("repo", ".git");
        tmp.File(Path.Combine("repo", "Erik.slnx"), "");
        tmp.File(Path.Combine("repo", "src", "app", "package.json"), "{}");
        tmp.File("package.json", "{}"); // above the repository: doesn't count for repo/src

        // Act
        var app = ProjectMarkers.Find(deep, Path.Combine(tmp.Path, "repo"));
        var src = ProjectMarkers.Find(Path.Combine(tmp.Path, "repo", "src"), Path.Combine(tmp.Path, "repo"));

        // Assert
        await Assert.That(app).IsEqualTo(ProjectMarkers.Kinds.Dotnet | ProjectMarkers.Kinds.Node);
        await Assert.That(src).IsEqualTo(ProjectMarkers.Kinds.Dotnet);
    }
}

/// <summary>The Node.js a folder gets, from the node on the shell's PATH, without starting it.</summary>
public class NodeVersionTests
{
    [Test]
    [Arguments("/home/me/.local/share/fnm/node-versions/v26.10.0/installation/bin/node", "26.10.0")]
    [Arguments("/home/me/.nvm/versions/node/v22.1.0/bin/node", "22.1.0")]
    [Arguments(@"C:\Users\me\AppData\Roaming\nvm\v20.11.1\node.exe", "20.11.1")]
    [Arguments("/home/me/.volta/tools/image/node/20.11.1/bin/node", "20.11.1")]
    [Arguments("/home/me/.asdf/installs/nodejs/18.19.0/bin/node", "18.19.0")]
    [Arguments("/home/me/.local/share/mise/installs/node/24.0.0-rc.1/bin/node", "24.0.0-rc.1")]
    [Arguments("/usr/bin/node", null)]
    public async Task The_version_comes_from_where_node_is_installed(string realPath, string? expected)
    {
        // Arrange
        string path = realPath;

        // Act
        string? version = NodeVersion.FromInstallPath(path);

        // Assert
        await Assert.That(version).IsEqualTo(expected);
    }

    [Test]
    public async Task Node_version_h_gives_the_version_of_a_system_node()
    {
        // Arrange
        string header = """
            #ifndef SRC_NODE_VERSION_H_
            #define NODE_MAJOR_VERSION 22
            #define NODE_MINOR_VERSION 11
            #define NODE_PATCH_VERSION 0
            #define NODE_VERSION_IS_LTS 1
            """;

        // Act
        string? version = NodeVersion.ParseHeader(header);

        // Assert
        await Assert.That(version).IsEqualTo("22.11.0");
    }

    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task Fnm_on_the_path_is_followed_through_its_symlinks_and_each_folder_shows_its_own_version()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        foreach (string v in (string[])["v22.1.0", "v26.10.0"]) tmp.File(Path.Combine("fnm", "node-versions", v, "installation", "bin", "node"), "");
        string shells = tmp.Sub("multishells");
        string shellA = Path.Combine(shells, "1_a"), shellB = Path.Combine(shells, "2_b");
        Directory.CreateSymbolicLink(shellA, Path.Combine(tmp.Path, "fnm", "node-versions", "v22.1.0", "installation"));
        Directory.CreateSymbolicLink(shellB, Path.Combine(tmp.Path, "fnm", "node-versions", "v26.10.0", "installation"));
        string project = tmp.Sub("project");

        // Act
        var a = NodeVersion.Resolve(project, "/nonexistent:" + Path.Combine(shellA, "bin"), _ => null);
        var b = NodeVersion.Resolve(project, Path.Combine(shellB, "bin") + ":/usr/bin", _ => null);

        // Assert
        await Assert.That(a).IsEqualTo(("22.1.0", false));
        await Assert.That(b).IsEqualTo(("26.10.0", false));
    }

    [Test]
    public async Task Without_node_on_the_path_the_project_says_what_it_wants()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string withNvmrc = tmp.Sub("a", "src");
        tmp.File(Path.Combine("a", ".nvmrc"), "v20.11.1\n");
        string withEngines = tmp.Sub("b");
        tmp.File(Path.Combine("b", "package.json"), """{ "name": "b", "engines": { "node": ">=18" } }""");

        // Act
        var a = NodeVersion.Resolve(withNvmrc, "", _ => null);
        var b = NodeVersion.Resolve(withEngines, null, _ => null);

        // Assert
        await Assert.That(a).IsEqualTo(("20.11.1", true));
        await Assert.That(b).IsEqualTo((">=18", true));
    }

    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task Volta_picks_the_project_pin_else_its_default()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string bin = tmp.Sub("volta", "bin");
        tmp.File(Path.Combine("volta", "volta-shim"), "");
        File.CreateSymbolicLink(Path.Combine(bin, "node"), Path.Combine(tmp.Path, "volta", "volta-shim"));
        tmp.File(Path.Combine("volta", "tools", "user", "platform.json"), """{ "node": { "runtime": "22.3.0" } }""");
        string pinned = tmp.Sub("pinned");
        tmp.File(Path.Combine("pinned", "package.json"), """{ "volta": { "node": "20.10.0" } }""");
        string other = tmp.Sub("other");
        Func<string, string?> env = name => name == "VOLTA_HOME" ? Path.Combine(tmp.Path, "volta") : null;

        // Act
        var a = NodeVersion.Resolve(pinned, bin, env);
        var b = NodeVersion.Resolve(other, bin, env);

        // Assert
        await Assert.That(a).IsEqualTo(("20.10.0", false));
        await Assert.That(b).IsEqualTo(("22.3.0", false));
    }
}

/// <summary>Git without running git: the branch from .git/HEAD (worktrees, detached), and git's own output for the counts.</summary>
public class PromptGitTests
{
    [Test]
    [Arguments("ref: refs/heads/main\n", "main", false)]
    [Arguments("ref: refs/heads/feat/shell-prompt\n", "feat/shell-prompt", false)]
    [Arguments("9a3f2c1d4e5f60718293a4b5c6d7e8f901234567\n", "9a3f2c1", true)]
    public async Task HEAD_gives_the_branch_or_the_short_commit(string head, string branch, bool detached)
    {
        // Arrange
        string text = head;

        // Act
        var parsed = GitHead.ParseHead(text);

        // Assert
        await Assert.That((parsed.Branch, parsed.Detached)).IsEqualTo((branch, detached));
    }

    [Test]
    public async Task A_repository_is_found_from_a_folder_inside_it()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("repo", ".git", "HEAD"), "ref: refs/heads/main\n");
        string deep = tmp.Sub("repo", "src", "app");

        // Act
        var head = GitHead.Find(deep)!;

        // Assert
        await Assert.That(head.Root).IsEqualTo(Path.Combine(tmp.Path, "repo"));
        await Assert.That((head.Branch, head.Detached)).IsEqualTo(("main", false));
        await Assert.That(GitHead.Find(tmp.Path)).IsNull();
    }

    [Test]
    public async Task A_linked_worktree_reads_its_own_HEAD_through_the_git_file()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("main", ".git", "HEAD"), "ref: refs/heads/main\n");
        tmp.File(Path.Combine("main", ".git", "worktrees", "wt", "HEAD"), "ref: refs/heads/feature\n");
        tmp.File(Path.Combine("main", ".git", "worktrees", "wt", "commondir"), "../..\n");
        tmp.File(Path.Combine("wt", ".git"), "gitdir: ../main/.git/worktrees/wt\n");
        string wt = Path.Combine(tmp.Path, "wt");

        // Act
        var head = GitHead.Find(wt)!;

        // Assert
        await Assert.That(head.Branch).IsEqualTo("feature");
        await Assert.That(head.GitDir).IsEqualTo(Path.Combine(tmp.Path, "main", ".git", "worktrees", "wt"));
        await Assert.That(head.CommonDir).IsEqualTo(Path.Combine(tmp.Path, "main", ".git"));
    }

    [Test]
    public async Task The_stamp_moves_when_HEAD_or_the_index_changes()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("repo", ".git", "HEAD"), "ref: refs/heads/main\n");
        string index = tmp.File(Path.Combine("repo", ".git", "index"), "a");
        string repo = Path.Combine(tmp.Path, "repo");
        long before = GitHead.Find(repo)!.Stamp;

        // Act
        File.SetLastWriteTimeUtc(index, DateTime.UtcNow.AddSeconds(5));
        long after = GitHead.Find(repo)!.Stamp;

        // Assert
        await Assert.That(after).IsNotEqualTo(before);
        await Assert.That(GitHead.Find(repo)!.Stamp).IsEqualTo(after);
    }

    [Test]
    public async Task Numstat_gives_the_lines_added_and_deleted()
    {
        // Arrange
        const string numstat = "10\t2\tsrc/a.cs\n3\t0\tsrc/b.cs\n-\t-\timage.png\n";

        // Act
        var lines = PromptGit.Numstat(numstat);

        // Assert
        await Assert.That(lines).IsEqualTo((13, 2));
    }

    [Test]
    public async Task The_cache_answers_at_once_when_nothing_in_git_moved_and_runs_git_once_at_a_time()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("repo", ".git", "HEAD"), "ref: refs/heads/main\n");
        var head = GitHead.Find(Path.Combine(tmp.Path, "repo"))!;
        int runs = 0;
        using var gate = new ManualResetEventSlim(true);
        var source = new CachedGitSource(waitMs: 2000, run: (h, _) =>
        {
            Interlocked.Increment(ref runs);
            gate.Wait();
            return new GitPromptInfo(h.Branch, false, new GitStatusInfo { Ahead = runs }, 0, 0);
        });

        // Act
        var first = source.Get(head); // new: waits for git
        gate.Reset();
        var second = source.Get(head); // nothing moved: the last answer, a run starts behind it
        var third = source.Get(head); // a run is going: asks for one more, still answers at once
        gate.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref runs) >= 3, 2000);

        // Assert
        await Assert.That(first!.Status!.Ahead).IsEqualTo(1);
        await Assert.That(second!.Status!.Ahead).IsEqualTo(1);
        await Assert.That(third!.Status!.Ahead).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref runs)).IsEqualTo(3);
    }
}
