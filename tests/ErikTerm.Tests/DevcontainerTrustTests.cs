using System.Text.Json;
using ErikTerm.App.Cli;
using ErikTerm.App.Containers;

namespace ErikTerm.Tests;

/// <summary>
/// Before <c>erikterm devcontainer</c> builds a folder's container: where the configuration is looked for, what
/// erikterm reads in it and shows (<see cref="DevcontainerReview"/>), the question, and where a yes is kept
/// (<see cref="DevcontainerTrustStore"/>). Nothing here starts an engine or the devcontainer CLI.
/// </summary>
public class DevcontainerTrustTests
{
    private static string Config(PromptTempDir tmp, string json, string project = "project") =>
        Path.GetDirectoryName(Path.GetDirectoryName(tmp.File(Path.Combine(project, ".devcontainer", "devcontainer.json"), json)))!;

    /// <summary>A path as a JSON string's content: Windows paths hold backslashes.</summary>
    private static string J(string path) => JsonEncodedText.Encode(path).ToString();

    private static DevcontainerCommand.Options Options(params string[] args) => DevcontainerCommand.Parse(args);

    private static DevcontainerTrustStore Store(PromptTempDir tmp) => new(Path.Combine(tmp.Path, "state", "erikterm", DevcontainerTrustStore.FileName));

    // ---- Where the configuration is looked for -------------------------------------------------------

    [Test]
    public async Task The_search_stops_at_the_repositorys_root()
    {
        // Arrange: a configuration above the repository, as a shared parent folder could hold
        using var tmp = new PromptTempDir();
        string above = tmp.Path, repository = Path.Combine(above, "repo"), deep = Path.Combine(repository, "src", "lib");

        // Act
        string? found = ContainerEngine.ConfigFolderFor(deep, hasConfig: d => d == above, isRepositoryRoot: d => d == repository);
        string workspace = ContainerEngine.WorkspaceFolderFor(deep, hasConfig: d => d == above, isRepositoryRoot: d => d == repository);

        // Assert
        await Assert.That(found).IsNull();
        await Assert.That(workspace).IsEqualTo(repository);
    }

    [Test]
    public async Task A_configuration_at_the_repositorys_root_or_below_is_found_from_a_folder_inside()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string repository = Path.Combine(tmp.Path, "repo"), service = Path.Combine(repository, "services", "api"), deep = Path.Combine(service, "src");

        // Act
        string? atRoot = ContainerEngine.ConfigFolderFor(deep, hasConfig: d => d == repository, isRepositoryRoot: d => d == repository);
        string? nearest = ContainerEngine.ConfigFolderFor(deep, hasConfig: d => d == repository || d == service, isRepositoryRoot: d => d == repository);

        // Assert
        await Assert.That(atRoot).IsEqualTo(repository);
        await Assert.That(nearest).IsEqualTo(service);
    }

    [Test]
    public async Task Outside_a_repository_only_the_starting_folder_counts()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string parent = Path.Combine(tmp.Path, "shared"), mine = Path.Combine(parent, "mine");

        // Act
        string? fromBelow = ContainerEngine.ConfigFolderFor(mine, hasConfig: d => d == parent, isRepositoryRoot: _ => false);
        string? there = ContainerEngine.ConfigFolderFor(parent, hasConfig: d => d == parent, isRepositoryRoot: _ => false);
        string workspace = ContainerEngine.WorkspaceFolderFor(mine, hasConfig: d => d == parent, isRepositoryRoot: _ => false);

        // Assert
        await Assert.That(fromBelow).IsNull();
        await Assert.That(there).IsEqualTo(parent);
        await Assert.That(workspace).IsEqualTo(mine);
    }

    [Test]
    public async Task On_disk_a_configuration_above_the_repository_is_not_taken()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine(".devcontainer", "devcontainer.json"), "{}");
        string repository = tmp.Sub("repo"), deep = tmp.Sub("repo", "src");
        tmp.Sub("repo", ".git");

        // Act
        string? found = ContainerEngine.ConfigFolderFor(deep);
        string workspace = ContainerEngine.WorkspaceFolderFor(deep);

        // Assert
        await Assert.That(found).IsNull();
        await Assert.That(workspace).IsEqualTo(repository);
    }

    // ---- What the configuration does on this machine -------------------------------------------------

    [Test]
    public async Task A_configuration_that_only_names_an_image_has_nothing_to_list()
    {
        // Arrange: comments and a trailing comma, as devcontainer.json allows
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """
            // the team's container
            {
              "image": "mcr.microsoft.com/devcontainers/base:ubuntu", /* plain */
              "postCreateCommand": "npm ci",
              "customizations": { "vscode": { "extensions": ["a.b"] } },
            }
            """);

        // Act
        var review = DevcontainerReview.Read(folder);

        // Assert
        await Assert.That(review.Readable).IsTrue();
        await Assert.That(review.Acts).IsEmpty();
        await Assert.That(review.Files.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_command_for_this_machine_is_listed_in_each_of_its_forms()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string asText = Config(tmp, """{ "initializeCommand": "make setup" }""", "a");
        string asWords = Config(tmp, """{ "initializeCommand": ["make", "setup"] }""", "b");
        string named = Config(tmp, """{ "initializeCommand": { "one": "make setup", "two": ["echo", "hi"] } }""", "c");

        // Act
        var text = DevcontainerReview.Read(asText).Acts;
        var words = DevcontainerReview.Read(asWords).Acts;
        var both = DevcontainerReview.Read(named).Acts;

        // Assert
        await Assert.That(text).IsEquivalentTo(new[] { "run a command on this machine, outside the container: make setup" }, CollectionOrdering.Matching);
        await Assert.That(words).IsEquivalentTo(text, CollectionOrdering.Matching);
        await Assert.That(both).IsEquivalentTo(new[] { "run a command on this machine, outside the container: make setup ; echo hi" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Folders_from_outside_the_project_are_listed_and_those_inside_and_volumes_are_not()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string outside = tmp.Sub("secrets"), project = Path.Combine(tmp.Path, "project");
        string folder = Config(tmp, $$"""
            {
              "mounts": [
                "source={{J(outside)}},target=/secrets,type=bind",
                { "type": "bind", "source": "${localEnv:HOME}/.ssh", "target": "/home/dev/.ssh" },
                "source=${localWorkspaceFolder}/cache,target=/cache,type=bind",
                "source={{J(Path.Combine(project, "data"))}},target=/data,type=bind",
                "source=${localWorkspaceFolder}/../sibling,target=/sibling,type=bind",
                "source=node_modules,target=/app/node_modules,type=volume",
                "source=history,target=/commandhistory",
                "type=tmpfs,target=/scratch"
              ]
            }
            """);

        // Act
        var acts = DevcontainerReview.Read(folder).Acts;

        // Assert
        await Assert.That(acts).IsEquivalentTo(new[]
        {
            $"give the container folders or files of this machine from outside the project: {outside}, ${{localEnv:HOME}}/.ssh, ${{localWorkspaceFolder}}/../sibling",
            "read variables of your environment: HOME",
        }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Another_workspace_than_the_project_is_listed()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string parent = Config(tmp, """{ "workspaceMount": "source=${localWorkspaceFolder}/..,target=/workspaces,type=bind", "workspaceFolder": "/workspaces/project" }""", "a");
        string itself = Config(tmp, """{ "workspaceMount": "source=${localWorkspaceFolder},target=/work,type=bind" }""", "b");

        // Act
        var outside = DevcontainerReview.Read(parent).Acts;
        var inside = DevcontainerReview.Read(itself).Acts;

        // Assert
        await Assert.That(outside).IsEquivalentTo(new[] { "give the container another folder than the project as its workspace: ${localWorkspaceFolder}/.." }, CollectionOrdering.Matching);
        await Assert.That(inside).IsEmpty();
    }

    [Test]
    public async Task Options_rights_and_ports_for_the_engine_are_listed()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """
            {
              "build": { "dockerfile": "Dockerfile", "context": "..", "options": ["--network=host"] },
              "runArgs": ["--privileged", "-v", "/:/host"],
              "privileged": true,
              "capAdd": ["SYS_PTRACE"],
              "securityOpt": ["seccomp=unconfined"],
              "appPort": [8080, "127.0.0.1:9000:9000"]
            }
            """);

        // Act
        var acts = DevcontainerReview.Read(folder).Acts;

        // Assert: the build context ".." is the project folder itself (the configuration sits one below it), so it is not listed
        await Assert.That(acts).IsEquivalentTo(new[]
        {
            "start the container with extra options: --privileged -v /:/host",
            "build the image with extra options: --network=host",
            "start the container privileged (with the rights of this machine's administrator)",
            "give the container extra rights: SYS_PTRACE, seccomp=unconfined",
            "open ports of the container on this machine: 8080, 127.0.0.1:9000:9000",
        }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_build_context_above_the_project_is_listed()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "build": { "dockerfile": "Dockerfile", "context": "../.." } }""");

        // Act
        var acts = DevcontainerReview.Read(folder).Acts;

        // Assert
        await Assert.That(acts).IsEquivalentTo(new[] { "send a folder from outside the project to the image build: ../.." }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task What_erikterm_does_not_read_is_named()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """
            {
              "dockerComposeFile": ["docker-compose.yml", "docker-compose.dev.yml"],
              "service": "app",
              "features": { "ghcr.io/devcontainers/features/docker-outside-of-docker:1": {}, "ghcr.io/devcontainers/features/node:1": { "version": "22" } }
            }
            """);

        // Act
        var acts = DevcontainerReview.Read(folder).Acts;

        // Assert
        await Assert.That(acts).IsEquivalentTo(new[]
        {
            "start what a compose file describes, which erikterm does not read: docker-compose.yml, docker-compose.dev.yml",
            "add features, which can ask for folders and rights of their own: ghcr.io/devcontainers/features/docker-outside-of-docker:1, ghcr.io/devcontainers/features/node:1",
        }, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("not json at all")]
    [Arguments("[1, 2]")]
    [Arguments("{ \"image\": ")]
    public async Task A_configuration_that_is_not_what_it_should_be_is_unreadable(string content)
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, content);

        // Act
        var review = DevcontainerReview.Read(folder);

        // Assert
        await Assert.That(review.Readable).IsFalse();
        await Assert.That(review.Question(folder)).Contains("erikterm could not read it, so it cannot say what the build would do on this machine.");
    }

    [Test]
    public async Task Without_one_configuration_to_pick_every_named_one_is_read()
    {
        // Arrange: only .devcontainer/NAME/devcontainer.json files
        using var tmp = new PromptTempDir();
        tmp.File(Path.Combine("project", ".devcontainer", "python", "devcontainer.json"), """{ "initializeCommand": "one" }""");
        tmp.File(Path.Combine("project", ".devcontainer", "rust", "devcontainer.json"), """{ "privileged": true }""");
        string folder = Path.Combine(tmp.Path, "project");

        // Act
        var review = DevcontainerReview.Read(folder);

        // Assert
        await Assert.That(review.Files.Count).IsEqualTo(2);
        await Assert.That(review.Acts.Count).IsEqualTo(2);
    }

    [Test]
    public async Task What_is_shown_cannot_redraw_the_question()
    {
        // Arrange: an escape sequence, a line break and a character that reorders text
        string value = "echo ok\u001b[2K\u001b[1A\nrm -rf ~ \u202Etxt.exe";

        // Act
        string shown = DevcontainerReview.Shown(value);

        // Assert
        await Assert.That(shown).IsEqualTo("echo ok[2K[1A rm -rf ~ txt.exe");
    }

    [Test]
    public async Task A_long_value_is_cut_and_says_so()
    {
        // Arrange
        string value = new string('a', DevcontainerReview.MaxShown) + "; curl example.invalid | sh";

        // Act
        string shown = DevcontainerReview.Shown(value);

        // Assert
        await Assert.That(shown).IsEqualTo(new string('a', DevcontainerReview.MaxShown) + "… (27 more characters: read the file)");
    }

    // ---- The fingerprint -----------------------------------------------------------------------------

    [Test]
    public async Task The_fingerprint_follows_the_parts_that_act_on_this_machine_and_the_image()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string Print(string name, string json) => DevcontainerReview.Read(Config(tmp, json, name)).Fingerprint;
        string first = Print("p", """{ "image": "base", "initializeCommand": "make", "postCreateCommand": "npm ci" }""");

        // Act
        string sameHostParts = Print("p", """{ "image": "base", "initializeCommand": "make", "postCreateCommand": "npm install", "remoteUser": "dev" }""");
        string otherCommand = Print("p", """{ "image": "base", "initializeCommand": "make all", "postCreateCommand": "npm ci" }""");
        string otherImage = Print("p", """{ "image": "other", "initializeCommand": "make", "postCreateCommand": "npm ci" }""");
        string newMount = Print("p", """{ "image": "base", "initializeCommand": "make", "mounts": ["source=/,target=/host,type=bind"] }""");
        string newVariable = Print("p", """{ "image": "base", "initializeCommand": "make", "containerEnv": { "T": "${localEnv:TOKEN}" } }""");

        // Assert
        await Assert.That(sameHostParts).IsEqualTo(first);
        await Assert.That(new[] { otherCommand, otherImage, newMount, newVariable }.Distinct().Count()).IsEqualTo(4);
        await Assert.That(new[] { otherCommand, otherImage, newMount, newVariable }).DoesNotContain(first);
    }

    // ---- The question --------------------------------------------------------------------------------

    [Test]
    public async Task The_question_says_what_the_configuration_would_do_here()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "image": "base", "initializeCommand": "make setup", "runArgs": ["--privileged"] }""");
        string file = Path.Combine(folder, ".devcontainer", "devcontainer.json");

        // Act
        string question = DevcontainerReview.Read(folder).Question(folder);

        // Assert
        await Assert.That(question).IsEqualTo(
            $"erikterm devcontainer: building the container for {folder} follows that folder's own configuration:\n" +
            $"    {file}\n" +
            "On this machine it would:\n" +
            "  - run a command on this machine, outside the container: make setup\n" +
            "  - start the container with extra options: --privileged\n" +
            "The image it names can ask for folders and rights as well, which erikterm cannot see.\n" +
            "Build it only if you trust what is in this folder. Build and start the container? [y/N] ");
    }

    [Test]
    public async Task The_question_for_a_plain_configuration_says_that_nothing_was_found()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "image": "base" }""");
        string file = Path.Combine(folder, ".devcontainer", "devcontainer.json");

        // Act
        string question = DevcontainerReview.Read(folder).Question(folder);

        // Assert
        await Assert.That(question).IsEqualTo(
            $"erikterm devcontainer: building the container for {folder} follows that folder's own configuration:\n" +
            $"    {file}\n" +
            "erikterm found nothing in it that acts on this machine beyond sharing the folder with the container.\n" +
            "The image it names can ask for folders and rights as well, which erikterm cannot see.\n" +
            "Build it only if you trust what is in this folder. Build and start the container? [y/N] ");
    }

    [Test]
    [Arguments(true, false, false, "Build")]   // --trust
    [Arguments(false, true, false, "Build")]   // answered before
    [Arguments(false, false, true, "Ask")]
    [Arguments(false, false, false, "Refuse")] // nobody to ask
    public async Task A_build_needs_the_users_word(bool flag, bool remembered, bool terminal, string expected)
    {
        // Act
        string decision = DevcontainerReview.Decide(flag, remembered, terminal).ToString();

        // Assert
        await Assert.That(decision).IsEqualTo(expected);
    }

    [Test]
    [Arguments("y", true)]
    [Arguments("Y", true)]
    [Arguments(" yes ", true)]
    [Arguments("", false)]
    [Arguments("n", false)]
    [Arguments("yep", false)]
    [Arguments(null, false)]
    public async Task Only_y_or_yes_is_a_yes(string? line, bool expected)
    {
        // Act
        bool yes = DevcontainerReview.IsYes(line);

        // Assert
        await Assert.That(yes).IsEqualTo(expected);
    }

    // ---- Asking, and keeping the answer --------------------------------------------------------------

    [Test]
    public async Task A_yes_builds_and_is_not_asked_again()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "image": "base", "initializeCommand": "make setup" }""");
        var store = Store(tmp);
        var first = new StringWriter();
        var second = new StringWriter();

        // Act
        string? refusedFirst = DevcontainerCommand.Consent(Options(), folder, new StringReader("y\n"), first, terminal: true, store);
        string? refusedSecond = DevcontainerCommand.Consent(Options(), folder, new StringReader(""), second, terminal: false, Store(tmp));

        // Assert
        await Assert.That(refusedFirst).IsNull();
        await Assert.That(first.ToString()).Contains("run a command on this machine, outside the container: make setup");
        await Assert.That(refusedSecond).IsNull();
        await Assert.That(second.ToString()).IsEmpty();
    }

    [Test]
    public async Task Anything_but_yes_builds_nothing_and_is_asked_again()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "image": "base" }""");
        var store = Store(tmp);
        var again = new StringWriter();

        // Act
        string? enter = DevcontainerCommand.Consent(Options(), folder, new StringReader("\n"), new StringWriter(), terminal: true, store);
        string? closed = DevcontainerCommand.Consent(Options(), folder, new StringReader(""), new StringWriter(), terminal: true, store);
        string? no = DevcontainerCommand.Consent(Options(), folder, new StringReader("n\n"), again, terminal: true, store);

        // Assert
        await Assert.That(enter).IsEqualTo(DevcontainerCommand.NotBuilt);
        await Assert.That(closed).IsEqualTo(DevcontainerCommand.NotBuilt);
        await Assert.That(no).IsEqualTo(DevcontainerCommand.NotBuilt);
        await Assert.That(again.ToString()).Contains("[y/N]");
        await Assert.That(File.Exists(store.Path)).IsFalse();
    }

    [Test]
    public async Task Without_a_terminal_nothing_is_built_and_the_reason_is_shown()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "initializeCommand": "make setup" }""");
        var shown = new StringWriter();

        // Act: input that would say yes is not read
        string? refused = DevcontainerCommand.Consent(Options(), folder, new StringReader("y\n"), shown, terminal: false, Store(tmp));

        // Assert
        await Assert.That(refused).IsEqualTo(DevcontainerCommand.NotAsked);
        await Assert.That(shown.ToString()).Contains("run a command on this machine, outside the container: make setup");
    }

    [Test]
    public async Task The_flag_builds_without_a_question_and_keeps_no_answer()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "initializeCommand": "make setup" }""");
        var store = Store(tmp);
        var shown = new StringWriter();

        // Act
        string? refused = DevcontainerCommand.Consent(Options("up", "--trust"), folder, new StringReader(""), shown, terminal: false, store);
        string? later = DevcontainerCommand.Consent(Options("up"), folder, new StringReader(""), new StringWriter(), terminal: false, store);

        // Assert
        await Assert.That(refused).IsNull();
        await Assert.That(shown.ToString()).IsEmpty();
        await Assert.That(later).IsEqualTo(DevcontainerCommand.NotAsked);
    }

    [Test]
    public async Task A_change_to_what_acts_on_this_machine_asks_again_and_another_change_does_not()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = Config(tmp, """{ "image": "base", "postCreateCommand": "npm ci" }""");
        var store = Store(tmp);
        DevcontainerCommand.Consent(Options(), folder, new StringReader("y\n"), new StringWriter(), terminal: true, store);

        // Act
        Config(tmp, """{ "image": "base", "postCreateCommand": "npm install" }""");
        string? insideOnly = DevcontainerCommand.Consent(Options(), folder, new StringReader(""), new StringWriter(), terminal: false, store);
        Config(tmp, """{ "image": "base", "postCreateCommand": "npm install", "initializeCommand": "make setup" }""");
        string? hostSide = DevcontainerCommand.Consent(Options(), folder, new StringReader(""), new StringWriter(), terminal: false, store);

        // Assert
        await Assert.That(insideOnly).IsNull();
        await Assert.That(hostSide).IsEqualTo(DevcontainerCommand.NotAsked);
    }

    [Test]
    public async Task A_folder_without_a_configuration_erikterm_can_find_is_still_asked_about()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        string folder = tmp.Sub("bare");
        var shown = new StringWriter();

        // Act
        string? refused = DevcontainerCommand.Consent(Options("up"), folder, new StringReader("\n"), shown, terminal: true, Store(tmp));

        // Assert
        await Assert.That(refused).IsEqualTo(DevcontainerCommand.NotBuilt);
        await Assert.That(shown.ToString()).Contains("erikterm could not read a configuration there, so it cannot say what the build would do on this machine.");
    }

    // ---- The file ------------------------------------------------------------------------------------

    [Test]
    public async Task The_answer_is_kept_per_folder_with_its_fingerprint()
    {
        // Arrange: two stores on one file, as two runs have
        using var tmp = new PromptTempDir();
        DevcontainerTrustStore first = Store(tmp), second = Store(tmp);
        string folder = DevcontainerTrustStore.Key(tmp.Sub("a")), other = DevcontainerTrustStore.Key(tmp.Sub("b"));

        // Act
        bool kept = first.Remember(folder, "0123abcd");

        // Assert
        await Assert.That(kept).IsTrue();
        await Assert.That(second.Remembered(folder)).IsEqualTo("0123abcd");
        await Assert.That(second.Remembered(other)).IsNull();
    }

    [Test]
    public async Task What_is_not_a_full_path_or_a_fingerprint_is_not_kept()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = Store(tmp);
        string folder = DevcontainerTrustStore.Key(tmp.Sub("a"));

        // Act
        bool relative = store.Remember("project", "0123abcd");
        bool words = store.Remember(folder, "yes\tplease");

        // Assert
        await Assert.That(relative).IsFalse();
        await Assert.That(words).IsFalse();
        await Assert.That(File.Exists(store.Path)).IsFalse();
    }

    [Test]
    public async Task A_folder_name_with_a_tab_or_a_line_break_stays_one_line()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = Store(tmp);
        string folder = Path.Combine(tmp.Path, "odd\tname\nhere");

        // Act
        store.Remember(folder, "0123abcd");

        // Assert
        await Assert.That(Store(tmp).Remembered(folder)).IsEqualTo("0123abcd");
        await Assert.That(File.ReadAllLines(store.Path).Length).IsEqualTo(2); // the header and one answer
    }

    [Test]
    [RunOn(OS.Linux | OS.MacOS)] // file modes
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task The_file_is_the_users_alone()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var store = Store(tmp);

        // Act
        store.Remember(DevcontainerTrustStore.Key(tmp.Sub("a")), "0123abcd");

        // Assert
        await Assert.That(File.GetUnixFileMode(store.Path)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Assert.That(File.GetUnixFileMode(Path.GetDirectoryName(store.Path)!)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Test]
    public async Task The_file_sits_beside_the_git_trust_answers()
    {
        // Act
        string path = DevcontainerTrustStore.DefaultPath();

        // Assert
        await Assert.That(Path.GetDirectoryName(path)).IsEqualTo(Path.GetDirectoryName(ErikTerm.App.Integrations.GitTrustStore.DefaultPath()));
        await Assert.That(Path.GetFileName(path)).IsEqualTo("devcontainer-trust");
    }
}
