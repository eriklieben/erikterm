using System.Diagnostics;
using ErikTerm.App.Integrations;
using ErikTerm.App.Prompt;

namespace ErikTerm.Tests;

/// <summary>
/// The files a folder supplies (global.json, package.json, .nvmrc, what is in .git) are read only when they are regular
/// and small: a link to a device that never ends, or a FIFO that never answers, is not opened.
/// </summary>
public class SmallFileTests
{
    [Test]
    public async Task A_regular_file_is_read_as_File_ReadAllText_would()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string plain = tmp.File("a.json", "{ \"sdk\": { \"version\": \"11.0.100\" } }"), withMark = Path.Combine(tmp.Path, "bom.txt");
        File.WriteAllText(withMark, "héllo", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // Act
        string? text = SmallFile.ReadText(plain), marked = SmallFile.ReadText(withMark);

        // Assert
        await Assert.That(text).IsEqualTo(File.ReadAllText(plain));
        await Assert.That(marked).IsEqualTo("héllo");
    }

    [Test]
    public async Task A_file_over_the_limit_a_folder_and_a_missing_file_are_not_read()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string big = tmp.File("big.json", new string('x', 4097)), atLimit = tmp.File("fits.json", new string('x', 4096));

        // Act
        byte[]? tooBig = SmallFile.ReadBytes(big, maxBytes: 4096), fits = SmallFile.ReadBytes(atLimit, maxBytes: 4096);
        byte[]? folder = SmallFile.ReadBytes(tmp.Path), missing = SmallFile.ReadBytes(Path.Combine(tmp.Path, "none"));

        // Assert
        await Assert.That(tooBig).IsNull();
        await Assert.That(fits!.Length).IsEqualTo(4096);
        await Assert.That(folder).IsNull();
        await Assert.That(missing).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)] // devices and FIFOs as files
    public async Task A_link_counts_by_what_it_finally_points_at()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string real = tmp.File("real.txt", "v20\n"), viaLinks = Path.Combine(tmp.Path, "b"), device = Path.Combine(tmp.Path, "zero"), dangling = Path.Combine(tmp.Path, "gone");
        File.CreateSymbolicLink(Path.Combine(tmp.Path, "a"), real);
        File.CreateSymbolicLink(viaLinks, Path.Combine(tmp.Path, "a"));
        File.CreateSymbolicLink(device, "/dev/zero");
        File.CreateSymbolicLink(dangling, Path.Combine(tmp.Path, "nothing"));

        // Act
        string? throughLinks = SmallFile.ReadText(viaLinks);
        bool deviceIsRegular = SmallFile.IsRegular(device), danglingIsRegular = SmallFile.IsRegular(dangling);
        byte[]? fromDevice = SmallFile.ReadBytes(device);

        // Assert
        await Assert.That(throughLinks).IsEqualTo("v20\n");
        await Assert.That(deviceIsRegular).IsFalse();
        await Assert.That(danglingIsRegular).IsFalse();
        await Assert.That(fromDevice).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task A_fifo_is_refused_without_waiting_for_a_writer()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string fifo = Path.Combine(tmp.Path, "global.json");
        using (var mkfifo = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { fifo }, UseShellExecute = false })!) mkfifo.WaitForExit();
        var clock = Stopwatch.StartNew();

        // Act
        string? text = SmallFile.ReadText(fifo);
        var sdk = DotnetSdk.FindGlobalJson(tmp.Path);

        // Assert
        await Assert.That(text).IsNull();
        await Assert.That(sdk).IsNull();
        await Assert.That(clock.ElapsedMilliseconds).IsLessThan(5000);
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task The_prompt_s_readers_skip_project_files_that_are_links_to_a_device()
    {
        // Arrange: each name the prompt reads, as a link to something that never ends
        using var tmp = new PromptTempDir();
        foreach (string name in (string[])["global.json", "package.json", ".nvmrc", "App.csproj"])
            File.CreateSymbolicLink(Path.Combine(tmp.Path, name), "/dev/zero");
        string gitDir = tmp.Sub(".git");
        File.CreateSymbolicLink(Path.Combine(gitDir, "HEAD"), "/dev/zero");

        // Act
        var sdk = DotnetSdk.FindGlobalJson(tmp.Path);
        string? node = NodeVersion.Wanted(tmp.Path);
        string[] frameworks = DotnetProject.Frameworks(Path.Combine(tmp.Path, "App.csproj"));
        bool dependencies = NodeInstall.HasDependencies(Path.Combine(tmp.Path, "package.json"));
        string? appHost = AspireAppHost.AppHostName(Path.Combine(tmp.Path, "App.csproj"));
        var head = GitHead.Find(tmp.Path);

        // Assert
        await Assert.That(sdk).IsNull();
        await Assert.That(node).IsNull();
        await Assert.That(frameworks).IsEmpty();
        await Assert.That(dependencies).IsFalse();
        await Assert.That(appHost).IsNull();
        await Assert.That(head).IsNull();
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOs)]
    public async Task Git_s_own_files_are_read_the_same_way()
    {
        // Arrange: a repository whose stash log and packed-refs are links to a device
        using var repo = new TempRepo();
        repo.Write("a.txt", "one\n");
        repo.CommitAll("init");
        string git = Path.Combine(repo.Dir, ".git");
        Directory.CreateDirectory(Path.Combine(git, "logs", "refs"));
        File.CreateSymbolicLink(Path.Combine(git, "logs", "refs", "stash"), "/dev/zero");
        File.Delete(Path.Combine(git, "packed-refs"));
        File.CreateSymbolicLink(Path.Combine(git, "packed-refs"), "/dev/zero");
        var head = GitHead.Find(repo.Dir)!;

        // Act
        int stash = PromptGit.StashFromReflog(head.CommonDir);
        var facts = GitFacts.Read(head, wantHost: true);
        string? tag = GitFacts.TagOf(head.CommonDir, repo.Git("rev-parse", "HEAD").Trim());

        // Assert
        await Assert.That(stash).IsEqualTo(0);
        await Assert.That(facts.Host).IsEqualTo(GitHost.None);
        await Assert.That(tag).IsNull();
    }
}
