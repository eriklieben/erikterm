using System.Diagnostics;
using ErikTerm.App.Prompt;
using ErikTerm.Config;

namespace ErikTerm.Tests;

/// <summary>The file lookups behind the .NET, Node.js and Aspire segments: unusual files, caches and fallbacks.</summary>
public class PromptLookupTests
{
    /// <summary>
    /// Volta's shim for node, the platform's way, and the folder to put on PATH: a link to volta-shim on Linux and macOS,
    /// a node.exe in Volta\bin on Windows.
    /// </summary>
    private static string VoltaShim(PromptTempDir tmp)
    {
        if (OperatingSystem.IsWindows()) return Path.GetDirectoryName(tmp.File(Path.Combine("Volta", "bin", "node.exe"), ""))!;
        string shim = tmp.File(Path.Combine("volta", "bin", "volta-shim"), "");
        string dir = tmp.Sub("shims");
        File.CreateSymbolicLink(Path.Combine(dir, "node"), shim);
        return dir;
    }

    /// <summary>A node install in PREFIX, the platform's way: PREFIX/bin/node, or PREFIX\node.exe on Windows.</summary>
    internal static string NodeIn(PromptTempDir tmp, string prefix) =>
        tmp.File(OperatingSystem.IsWindows() ? Path.Combine(prefix, "node.exe") : Path.Combine(prefix, "bin", "node"), "");

    // ---- Node.js --------------------------------------------------------------------------------------------------------

    [Test]
    public async Task A_volta_shim_gives_the_pinned_or_the_default_version()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string path = VoltaShim(tmp);
        string pinned = tmp.Sub("pinned");
        tmp.File(Path.Combine("pinned", "package.json"), "{\"volta\":{\"node\":\"22.1.0\"}}");
        string plain = tmp.Sub("plain");
        tmp.File(Path.Combine("plain", "package.json"), "{\"name\":\"x\"}");
        tmp.File(Path.Combine("vh", "tools", "user", "platform.json"), "{\"node\":{\"runtime\":\"20.5.1\"}}");

        // Act
        var fromPackage = NodeVersion.Resolve(pinned, path, _ => null);
        var fromPlatform = NodeVersion.Resolve(plain, path, n => n == "VOLTA_HOME" ? Path.Combine(tmp.Path, "vh") : null);
        var none = NodeVersion.Resolve(plain, path, n => n == "HOME" ? tmp.Path : null);

        // Assert
        await Assert.That(fromPackage).IsEqualTo(("22.1.0", false));
        await Assert.That(fromPlatform).IsEqualTo(("20.5.1", false));
        await Assert.That(none).IsNull();
    }

    [Test]
    public async Task Volta_looks_in_HOME_then_USERPROFILE()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".volta", "tools", "user", "platform.json"), "{\"node\":{\"runtime\":\"24.0.0\"}}");
        string cwd = tmp.Sub("p");

        // Act
        string? home = NodeVersion.VoltaVersion(cwd, n => n == "HOME" ? tmp.Path : null);
        string? profile = NodeVersion.VoltaVersion(cwd, n => n == "USERPROFILE" ? tmp.Path : null);

        // Assert
        await Assert.That((home, profile)).IsEqualTo(("24.0.0", "24.0.0"));
    }

    [Test]
    public async Task A_node_install_tells_its_version_by_its_header_and_kept()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string node = NodeIn(tmp, "prefix");
        tmp.File(Path.Combine("prefix", "include", "node", "node_version.h"),
            "#define NODE_MAJOR_VERSION 26\n#define NODE_ODD\n#define NODE_MINOR_VERSION 1\n#define NODE_PATCH_VERSION 4\n");
        string bare = NodeIn(tmp, "bare");

        // Act
        var first = NodeVersion.Resolve(tmp.Path, Path.GetDirectoryName(node), _ => null);
        var kept = NodeVersion.FromHeader(node);
        var noHeader = NodeVersion.Resolve(tmp.Path, Path.GetDirectoryName(bare), _ => null);
        var atRoot = NodeVersion.FromHeader("/node");

        // Assert
        await Assert.That(first).IsEqualTo(("26.1.4", false));
        await Assert.That(kept).IsEqualTo("26.1.4");
        await Assert.That(noHeader).IsNull();
        await Assert.That(atRoot).IsNull();
    }

    [Test]
    public async Task Both_install_layouts_have_their_header_found()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        const string Header = "#define NODE_MAJOR_VERSION 22\n#define NODE_MINOR_VERSION 3\n#define NODE_PATCH_VERSION 0\n";
        string unix = tmp.File(Path.Combine("unix", "bin", "node"), "");
        tmp.File(Path.Combine("unix", "include", "node", "node_version.h"), Header);
        string windows = tmp.File(Path.Combine("windows", "node.exe"), "");
        tmp.File(Path.Combine("windows", "include", "node", "node_version.h"), Header);

        // Act
        string? fromBin = NodeVersion.FromHeader(unix);
        string? besideExe = NodeVersion.FromHeader(windows);

        // Assert
        await Assert.That((fromBin, besideExe)).IsEqualTo(("22.3.0", "22.3.0"));
    }

    [Test]
    [Arguments("/home/me/.volta/bin/volta-shim", true)]
    [Arguments("/opt/volta/volta", true)]
    [Arguments("/Users/me/AppData/Local/Volta/bin/node.exe", true)]
    [Arguments("/home/me/.volta/bin/node", true)]
    [Arguments("/usr/local/bin/node", false)]
    [Arguments("/node", false)]
    public async Task Volta_shims_are_known_by_name_or_by_their_folder(string path, bool expected)
    {
        // Arrange
        string real = path;

        // Act
        bool shim = NodeVersion.IsVoltaShim(real);

        // Assert
        await Assert.That(shim).IsEqualTo(expected);
    }

    [Test]
    [Arguments("#define NODE_MAJOR_VERSION 26\n#define NODE_MINOR_VERSION 1\n")]
    [Arguments("#define NODE_MAJOR_VERSION 26\n#define NODE_MINOR_VERSION x\n#define NODE_PATCH_VERSION 1\n")]
    [Arguments("#define NODE_MINOR_VERSION 1\n#define NODE_PATCH_VERSION 1\n")]
    public async Task A_header_without_all_three_numbers_gives_nothing(string text)
    {
        // Arrange
        string header = text;

        // Act
        string? version = NodeVersion.ParseHeader(header);

        // Assert
        await Assert.That(version).IsNull();
    }

    [Test]
    [Arguments("# a comment\n\n", "lts/iron", "lts/iron")]
    [Arguments("v20\n", "", "v20")]
    [Arguments("v20.1.0\n", "", "20.1.0")]
    public async Task Nvmrc_and_node_version_files_give_the_first_line_that_counts(string nvmrc, string nodeVersion, string expected)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(".nvmrc", nvmrc);
        if (nodeVersion.Length > 0) tmp.File(".node-version", nodeVersion);

        // Act
        string? wanted = NodeVersion.Wanted(tmp.Path);

        // Assert
        await Assert.That(wanted).IsEqualTo(expected);
    }

    [Test]
    [Arguments("{\"engines\":{\"node\":\">=22\"}}", ">=22")]
    [Arguments("not json", null)]
    [Arguments("[1, 2]", null)]
    [Arguments("{\"engines\":\">=22\"}", null)]
    [Arguments("{\"engines\":{\"node\":22}}", null)]
    [Arguments("{\"engines\":{\"node\":\"\"}}", null)]
    [Arguments("{\"engines\":{\"other\":\"1\"}}", null)]
    public async Task Package_json_engines_node_is_read_with_care(string json, string? expected)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File("package.json", json);

        // Act
        string? wanted = NodeVersion.Wanted(tmp.Sub("src"));

        // Assert
        await Assert.That(wanted).IsEqualTo(expected);
    }

    [Test]
    public async Task Unreadable_files_are_passed_over()
    {
        // Arrange
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return; // file modes; root reads anything
        using var tmp = new PromptTempDir();
        string nvmrc = tmp.File(Path.Combine("a", ".nvmrc"), "22\n");
        string node = tmp.File(Path.Combine("prefix", "bin", "node"), "");
        string header = tmp.File(Path.Combine("prefix", "include", "node", "node_version.h"), "#define NODE_MAJOR_VERSION 1\n");
        string project = tmp.File(Path.Combine("app", "Shop.AppHost.csproj"), "<Project Sdk=\"Aspire.AppHost.Sdk\" />");
        string locked = tmp.Sub("locked", "inner");
        string global = tmp.File(Path.Combine("g", "global.json"), "{\"sdk\":{\"version\":\"10.0.100\"}}");
        foreach (string f in new[] { nvmrc, header, project, global }) File.SetUnixFileMode(f, UnixFileMode.None);
        File.SetUnixFileMode(Path.GetDirectoryName(locked)!, UnixFileMode.None);

        try
        {
            // Act
            string? wanted = NodeVersion.Wanted(Path.Combine(tmp.Path, "a"));
            string? fromHeader = NodeVersion.FromHeader(node);
            string? name = AspireAppHost.AppHostName(project);
            string? found = AspireAppHost.Find(tmp.Path);
            var json = DotnetSdk.FindGlobalJson(Path.Combine(tmp.Path, "g"));

            // Assert
            await Assert.That((wanted, fromHeader, name, found)).IsEqualTo(((string?)null, (string?)null, (string?)null, (string?)null));
            await Assert.That(json).IsNull();
        }
        finally
        {
            File.SetUnixFileMode(Path.GetDirectoryName(locked)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---- .NET -----------------------------------------------------------------------------------------------------------

    [Test]
    [Arguments("11.0.100-rc.1", "11.0.100-rc.beta", -1)]
    [Arguments("11.0.100-rc.beta", "11.0.100-rc.1", 1)]
    [Arguments("11.0.100", "11.0.100-rc.1", 1)]
    [Arguments("11.0.100-rc.1", "11.0.100", -1)]
    [Arguments("11.0.100-rc", "11.0.100-rc.1", -1)]
    public async Task Prerelease_labels_compare_numbers_before_words(string a, string b, int expected)
    {
        // Arrange
        var x = SdkVersion.Parse(a)!.Value;
        var y = SdkVersion.Parse(b)!.Value;

        // Act
        int c = Math.Sign(x.CompareTo(y));

        // Assert
        await Assert.That(c).IsEqualTo(expected);
    }

    [Test]
    [Arguments("disable", "10.0.100")]
    [Arguments("patch", "10.0.100")]
    [Arguments("feature", "10.0.105")]
    [Arguments("minor", "10.0.105")]
    [Arguments("major", "10.0.105")]
    [Arguments("latestFeature", "10.0.300")]
    [Arguments("latestMinor", "10.1.100")]
    [Arguments("latestMajor", "11.0.100")]
    [Arguments("latestPatch", "10.0.105")]
    [Arguments("something", "10.0.105")]
    public async Task Every_roll_forward_rule_picks_its_sdk(string rule, string expected)
    {
        // Arrange
        SdkVersion[] installed = [.. new[] { "10.0.100", "10.0.105", "10.0.300", "10.1.100", "11.0.100", "11.0.200-rc.1" }.Select(v => SdkVersion.Parse(v)!.Value)];
        var want = SdkVersion.Parse("10.0.100")!.Value;

        // Act
        var chosen = DotnetSdk.Choose(want, rule, allowPrerelease: false, installed);

        // Assert
        await Assert.That(chosen?.Text).IsEqualTo(expected);
    }

    [Test]
    [Arguments("feature", "10.0.200")]
    [Arguments("minor", "10.1.100")]
    [Arguments("major", "11.0.100")]
    [Arguments("disable", null)]
    public async Task Roll_forward_moves_to_the_next_band_minor_or_major_when_it_must(string rule, string? expected)
    {
        // Arrange
        string[] versions = rule switch
        {
            "feature" => ["10.0.200", "10.0.300"],
            "minor" => ["10.1.100", "10.2.100"],
            _ => ["11.0.100", "12.0.100"],
        };
        SdkVersion[] installed = [.. versions.Select(v => SdkVersion.Parse(v)!.Value)];
        var want = SdkVersion.Parse("10.0.100")!.Value;

        // Act
        var chosen = DotnetSdk.Choose(want, rule, allowPrerelease: true, installed);

        // Assert
        await Assert.That(chosen?.Text).IsEqualTo(expected);
    }

    private static void Sdk(PromptTempDir tmp, string root, string version, bool real = true)
    {
        if (real) tmp.File(Path.Combine(root, "sdk", version, "dotnet.dll"), "");
        else tmp.Sub(root, "sdk", version);
    }

    [Test]
    public async Task Sdk_paths_are_tried_in_order_and_the_first_match_wins()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        Sdk(tmp, "first", "9.0.100");
        Sdk(tmp, "second", "10.0.102");
        Sdk(tmp, "second", "10.0.200", real: false); // a folder without an SDK in it
        tmp.File(Path.Combine("repo", "global.json"), "{\"sdk\":{\"version\":\"10.0.100\",\"paths\":[\"../first\",\"../second\"]}}");
        tmp.File(Path.Combine("open", "global.json"), "{\"sdk\":{\"paths\":[\"../empty\",\"../second\"],\"allowPrerelease\":false}}");

        // Act
        var pinned = DotnetSdk.Resolve(Path.Combine(tmp.Path, "repo"), null, _ => null);
        var again = DotnetSdk.Resolve(Path.Combine(tmp.Path, "repo"), null, _ => null);
        var latest = DotnetSdk.Resolve(Path.Combine(tmp.Path, "open"), null, _ => null);

        // Assert
        await Assert.That(pinned).IsEqualTo(("10.0.102", false));
        await Assert.That(again).IsEqualTo(pinned);
        await Assert.That(latest).IsEqualTo(("10.0.102", false));
    }

    [Test]
    public async Task Without_dotnet_on_PATH_the_install_folders_are_tried()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        Sdk(tmp, "root", "10.0.100");
        Sdk(tmp, Path.Combine("profile", ".dotnet"), "10.0.300-preview.1");
        string cwd = tmp.Sub("work");

        // Act
        var fromRoot = DotnetSdk.Resolve(cwd, "", n => n == "DOTNET_ROOT" ? Path.Combine(tmp.Path, "root") : null);
        var fromProfile = DotnetSdk.Resolve(cwd, "", n => n == "USERPROFILE" ? Path.Combine(tmp.Path, "profile") : null);
        var roots = DotnetSdk.SdkRoots(null, null, n => n == "HOME" ? "" : null);

        // Assert
        await Assert.That(fromRoot).IsEqualTo(("10.0.100", false));
        await Assert.That(fromProfile).IsEqualTo(("10.0.300-preview.1", false));
        await Assert.That(roots).DoesNotContain(Path.Combine("", ".dotnet"));
    }

    // ---- Paths ----------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Path_helpers_handle_the_edges()
    {
        // Arrange
        string deep = "/" + string.Join('/', Enumerable.Range(0, 80).Select(i => "d" + i));
        using var tmp = new PromptTempDir();

        // Act
        int walked = PromptPaths.UpTo(deep, "/elsewhere").Count();
        var missing = PromptPaths.WriteTime(Path.Combine(tmp.Path, "none"));
        var folder = PromptPaths.WriteTime(tmp.Path);
        string onPath = PromptPaths.FindOnPath("x", " " + Path.PathSeparator + Path.PathSeparator + tmp.Path) ?? "none";

        // Assert
        await Assert.That(walked).IsEqualTo(64);
        await Assert.That(missing).IsEqualTo(default(DateTime));
        await Assert.That(folder).IsNotEqualTo(default(DateTime));
        await Assert.That(onPath).IsEqualTo("none");
        await Assert.That(PromptPaths.Tilde("/x", "/")).IsEqualTo("/x");
        await Assert.That(PromptPaths.Tilde("/home/mex", "/home/me")).IsEqualTo("/home/mex");
        await Assert.That(PromptPaths.ShortFolders("~/a-very-long-folder-name", 3)).IsEqualTo("~/a-very-long-folder-name");
        await Assert.That(PromptPaths.Shorten("~/a", 1)).IsEqualTo("~/a");
        await Assert.That(PromptPaths.Shorten("/aaaaaaaaaa/bbbbbbbbbb/cc", 8)).IsEqualTo("/…/cc");
    }

    // ---- Aspire ---------------------------------------------------------------------------------------------------------

    [Test]
    [NotInParallel(Isolation.Processes)]
    public async Task The_process_list_says_whether_the_AppHost_runs()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string self = Process.GetCurrentProcess().ProcessName;
        tmp.File(Path.Combine("run", "Self.AppHost.csproj"), $"<Project Sdk=\"Aspire.AppHost.Sdk\"><PropertyGroup><AssemblyName>{self}</AssemblyName></PropertyGroup></Project>");
        tmp.File(Path.Combine("idle", "Idle.AppHost.csproj"), "<Project Sdk=\"Aspire.AppHost.Sdk\"><PropertyGroup><AssemblyName>Nobody.Runs.This.AppHost</AssemblyName></PropertyGroup></Project>");
        var app = new AspireAppHost();
        app.In(Path.Combine(tmp.Path, "run"));
        app.In(Path.Combine(tmp.Path, "idle"));
        app.Settle();

        // Act
        var running = app.In(Path.Combine(tmp.Path, "run"));
        var idle = app.In(Path.Combine(tmp.Path, "idle"));

        // Assert
        await Assert.That(running?.Running).IsTrue();
        await Assert.That(idle?.Running).IsFalse();
        await Assert.That(AspireAppHost.Shared).IsNotNull();
    }

    [Test]
    public async Task Many_repositories_do_not_grow_the_cache_without_end()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var app = new AspireAppHost(() => 0, _ => false);
        var roots = Enumerable.Range(0, 140).Select(i => tmp.Sub("r" + i)).ToList();

        // Act
        int found = roots.Count(r => app.In(r) is not null);

        // Assert
        await Assert.That(found).IsEqualTo(0);
    }
}

/// <summary>The prompt's and status line's settings: what each wrong value warns about, and the git switches.</summary>
public class PromptConfigWarningTests
{
    [Test]
    [Arguments("[prompt]\nnewline = 1\n", "expected true or false")]
    [Arguments("[prompt]\nmarker = \"far too long\"\n", "expected a short text")]
    [Arguments("[prompt]\nsegments = [1]\n", "expected an array of segment names")]
    [Arguments("[prompt]\nsegment = 1\n", "expected tables")]
    [Arguments("[prompt.segment.nope]\nx = 1\n", "unknown segment")]
    [Arguments("[prompt.segment]\npath = 1\n", "expected a table")]
    [Arguments("[prompt.segment.path]\nmax_folder_length = 0\n", "expected a whole number")]
    [Arguments("[prompt]\nduration_min = true\n", "expected a duration")]
    [Arguments("[prompt]\nduration_min = \"x\"\n", "expected a duration")]
    [Arguments("[prompt]\npreset = \"full\"\n", "expected \"powerline\"")]
    [Arguments("[prompt.segment.git]\nshow_status = \"yes\"\n", "expected true or false")]
    [Arguments("[statusline]\nglyphs = 3\n", "glyphs")]
    public async Task A_wrong_value_warns(string toml, string expected)
    {
        // Arrange
        string text = toml;

        // Act
        var result = SettingsLoader.Parse(text);

        // Assert
        await Assert.That(string.Join("\n", result.Diagnostics.Select(d => d.ToString()))).Contains(expected);
    }

    [Test]
    public async Task Durations_take_seconds_as_numbers_and_minutes_as_text()
    {
        // Arrange
        string toml = "[prompt]\nduration_min = 2\n";

        // Act
        int whole = SettingsLoader.Parse(toml).Settings.Prompt.DurationMinMs;
        int half = SettingsLoader.Parse("[prompt]\nduration_min = 0.5\n").Settings.Prompt.DurationMinMs;
        double? minutes = PromptConfig.ParseDurationMs("2m");
        double? bare = PromptConfig.ParseDurationMs("3");

        // Assert
        await Assert.That((whole, half, minutes, bare)).IsEqualTo((2000, 500, (double?)120_000, (double?)3000));
    }

    [Test]
    public async Task Every_git_switch_and_the_node_switch_are_read()
    {
        // Arrange
        string toml = """
            [statusline]
            glyphs = "nerd"
            fill = "solid"
            segments = ["git", "node"]
            [statusline.segment.git]
            show_status = false
            show_working = false
            show_staging = false
            show_untracked = false
            show_worktree = false
            show_worktree_count = false
            show_upstream_icon = true
            show_state = false
            show_drift = false
            show_cleanup = false
            [statusline.segment.node]
            show_install = false
            """;

        // Act
        var result = SettingsLoader.Parse(toml);
        var s = result.Settings.Statusline;
        var g = s.Spec("git").Git;

        // Assert
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That((s.NerdGlyphs, s.Fill)).IsEqualTo((true, BlockFill.Solid));
        await Assert.That((g.ShowStatus, g.ShowWorking, g.ShowStaging, g.ShowUntracked, g.ShowWorktree, g.ShowWorktreeCount))
            .IsEqualTo((false, false, false, false, false, false));
        await Assert.That((g.ShowUpstreamIcon, g.ShowState, g.ShowDrift, g.ShowCleanup)).IsEqualTo((true, false, false, false));
        await Assert.That(s.Spec("node").ShowInstall).IsFalse();
    }
}
