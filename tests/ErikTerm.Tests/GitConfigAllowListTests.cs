using System.Text;
using ErikTerm.App.Integrations;

namespace ErikTerm.Tests;

/// <summary>
/// The list of settings a repository's own configuration may hold without a question (<see cref="GitConfigAllowList"/>):
/// what is on it, what is not, and how names and values are compared.
/// </summary>
public class GitConfigAllowListTests
{
    private static GitSetting Setting(string key, string value = "x") => GitSetting.FromListEntry(key + "\n" + value)!;

    [Test]
    [Arguments("core.repositoryformatversion", "0")]
    [Arguments("core.filemode", "true")]
    [Arguments("core.bare", "false")]
    [Arguments("core.logallrefupdates", "true")]
    [Arguments("core.ignorecase", "true")]
    [Arguments("core.precomposeunicode", "true")]
    [Arguments("core.symlinks", "false")]
    [Arguments("core.autocrlf", "input")]
    [Arguments("core.sparsecheckout", "true")]
    [Arguments("core.sparsecheckoutcone", "true")]
    [Arguments("extensions.worktreeconfig", "true")]
    [Arguments("extensions.objectformat", "sha256")]
    [Arguments("extensions.partialclone", "origin")]
    [Arguments("remote.origin.url", "git@github.com:eriklieben/erikterm.git")]
    [Arguments("remote.origin.url", "https://example.invalid/repo.git")]
    [Arguments("remote.origin.url", "ssh://[::1]/srv/repo.git")]
    [Arguments("remote.origin.url", "/srv/git/repo.git")]
    [Arguments("remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*")]
    [Arguments("remote.origin.pushurl", "no-push")]
    [Arguments("remote.origin.promisor", "true")]
    [Arguments("remote.origin.partialclonefilter", "blob:none")]
    [Arguments("remote.origin.tagopt", "--no-tags")]
    [Arguments("remote.origin.gh-resolved", "base")]
    [Arguments("branch.main.remote", "origin")]
    [Arguments("branch.main.merge", "refs/heads/main")]
    [Arguments("branch.main.rebase", "true")]
    [Arguments("branch.feature/x.vscode-merge-base", "origin/main")]
    [Arguments("branch.main.github-pr-owner-number", "acme#app#12")]
    [Arguments("user.name", "Erik Lieben")]
    [Arguments("user.email", "someone@example.invalid")]
    [Arguments("user.signingkey", "~/.ssh/id_ed25519.pub")]
    [Arguments("commit.gpgsign", "true")]
    [Arguments("tag.gpgsign", "false")]
    [Arguments("pull.rebase", "true")]
    [Arguments("merge.ff", "only")]
    [Arguments("rerere.enabled", "true")]
    [Arguments("gc.auto", "0")]
    [Arguments("maintenance.auto", "false")]
    [Arguments("submodule.active", ".")]
    [Arguments("submodule.lib/nrfx.url", "https://example.invalid/nrfx.git")]
    [Arguments("submodule.lib/nrfx.active", "true")]
    [Arguments("submodule.lib/nrfx.update", "rebase")]
    [Arguments("submodule.lib/nrfx.ignore", "none")]     // erikterm's own argument outranks it
    [Arguments("core.hookspath", "/anywhere/hooks")]     // set on erikterm's own command line
    [Arguments("core.fsmonitor", "/anywhere/monitor")]   // the same
    [Arguments("log.showsignature", "true")]             // the same
    [Arguments("merge.renormalize", "true")]             // the same
    [Arguments("filter.lfs.clean", "git-lfs clean -- %f")]
    [Arguments("filter.lfs.smudge", "git-lfs smudge -- %f")]
    [Arguments("filter.lfs.process", "git-lfs filter-process")]
    [Arguments("filter.lfs.required", "true")]
    [Arguments("filter.git-crypt.clean", "\"git-crypt\" clean")]
    [Arguments("diff.git-crypt.textconv", "\"git-crypt\" diff")]
    [Arguments("lfs.repositoryformatversion", "0")]
    [Arguments("lfs.https://example.invalid/repo.git/info/lfs.access", "basic")]
    [Arguments("merge.ours.driver", "true")]
    [Arguments("merge.ours.name", "keep ours")]
    [Arguments("advice.detachedhead", "false")]
    [Arguments("color.ui", "auto")]
    [Arguments("color.diff.meta", "yellow bold")]
    [Arguments("gui.wmstate", "normal")]
    [Arguments("gitflow.branch.master", "main")]
    [Arguments("oh-my-zsh.hide-dirty", "1")]
    public async Task What_git_and_everyday_tools_write_is_plain(string key, string value)
    {
        // Arrange
        var setting = Setting(key, value);

        // Act
        bool plain = GitConfigAllowList.IsPlain(setting);

        // Assert
        await Assert.That(plain).IsTrue();
    }

    [Test]
    // The ones a repository used to be asked about by name
    [Arguments("filter.strip.clean", "tools/strip-secrets.sh")]
    [Arguments("filter.strip.smudge", "cat")]
    [Arguments("filter.strip.process", "./filter")]
    [Arguments("filter.lfs.clean", "git-lfs clean -- %f; sh")]
    [Arguments("merge.pack.driver", "npx npm-merge-driver merge %A %O %B %P")]
    [Arguments("hook.reindex.command", "scripts/reindex")]
    [Arguments("hook.reindex.event", "post-index-change")]
    [Arguments("lfs.extension.pack.clean", "./pack %f")]
    // Settings no list of dangerous ones named: each names a program, an address or a file of the repository's choosing
    [Arguments("core.sshcommand", "ssh -i ./key")]
    [Arguments("core.pager", "./pager")]
    [Arguments("core.editor", "./editor")]
    [Arguments("core.askpass", "./askpass")]
    [Arguments("core.gitproxy", "./proxy")]
    [Arguments("core.alternaterefscommand", "./refs")]
    [Arguments("core.attributesfile", "/elsewhere/attributes")]
    [Arguments("core.excludesfile", "/elsewhere/ignore")]
    [Arguments("credential.helper", "!./helper")]
    [Arguments("credential.https://example.invalid.helper", "store --file ./creds")]
    [Arguments("gpg.program", "./gpg")]
    [Arguments("gpg.ssh.program", "./ssh-keygen")]
    [Arguments("gpg.ssh.defaultkeycommand", "./key")]
    [Arguments("gpg.format", "ssh")]
    [Arguments("diff.external", "./diff")]
    [Arguments("diff.image.textconv", "./exif")]
    [Arguments("diff.image.command", "./imgdiff")]
    [Arguments("alias.st", "!./status")]
    [Arguments("sequence.editor", "./seq")]
    [Arguments("gc.recentobjectshook", "./recent")]
    [Arguments("remote.origin.uploadpack", "./upload")]
    [Arguments("remote.origin.receivepack", "./receive")]
    [Arguments("remote.origin.vcs", "hg")]
    [Arguments("remote.origin.proxy", "http://example.invalid:8080")]
    [Arguments("remote.origin.url", "ext::sh -c ./run")]
    [Arguments("remote.origin.pushurl", "fd::3")]
    [Arguments("url.https://example.invalid/.insteadof", "https://github.com/")]
    [Arguments("http.proxy", "http://example.invalid:8080")]
    [Arguments("http.sslverify", "false")]
    [Arguments("http.https://example.invalid/.extraheader", "Authorization: x")]
    [Arguments("protocol.ext.allow", "always")]
    [Arguments("submodule.lib.update", "!./update")]
    [Arguments("submodule.recurse", "true")]
    [Arguments("status.submodulesummary", "true")]
    [Arguments("trailer.sign.command", "./sign")]
    [Arguments("interactive.difffilter", "./filter")]
    [Arguments("mergetool.mine.cmd", "./merge")]
    [Arguments("difftool.mine.cmd", "./diff")]
    [Arguments("pager.log", "./pager")]
    [Arguments("lfs.storage", "/elsewhere/lfs")]
    [Arguments("lfs.standalonetransferagent", "s3")]
    [Arguments("include.path", "../other.config")]
    [Arguments("includeif.gitdir:/work/.path", "work.config")]
    [Arguments("core.worktree", "/home/someone")]
    // Anything nobody has heard of
    [Arguments("rebuild.source", "/somewhere")]
    [Arguments("core.somethingnew", "true")]
    [Arguments("newsection.name.program", "./x")]
    public async Task Anything_else_is_not_plain(string key, string value)
    {
        // Arrange
        var setting = Setting(key, value);

        // Act
        bool plain = GitConfigAllowList.IsPlain(setting);

        // Assert
        await Assert.That(plain).IsFalse();
    }

    [Test]
    [Arguments("CORE", null, "FileMode", true)]          // section and variable: without case
    [Arguments("Remote", "Origin", "URL", true)]         // any subsection
    [Arguments("core", "filemode", "bare", false)]       // a setting without a subsection is not one with it
    [Arguments("remote", null, "url", false)]            // and the other way round
    [Arguments("advice", "anything", "x", true)]         // a whole section, with or without a subsection
    public async Task Sections_and_variables_compare_without_case_and_a_subsection_is_part_of_the_name(string section, string? subsection, string variable, bool expected)
    {
        // Arrange: as the config reader hands settings over, section and variable in lower case
        var setting = new GitSetting(section.ToLowerInvariant(), subsection, variable.ToLowerInvariant(), "x");

        // Act
        bool plain = GitConfigAllowList.IsPlain(setting);

        // Assert
        await Assert.That(plain).IsEqualTo(expected);
    }

    [Test]
    public async Task A_subsection_keeps_its_case_in_the_name_git_would_take()
    {
        // Arrange
        // Act
        var fromGit = GitSetting.FromListEntry("branch.Feature/X.Y.merge\nrefs/heads/Feature/X.Y");
        var parsed = GitConfigText.Parse("[Branch \"Feature/X.Y\"]\n\tMerge = refs/heads/Feature/X.Y\n")!.Single();

        // Assert: the section ends at the first dot, the variable starts after the last
        await Assert.That(fromGit).IsEqualTo(new GitSetting("branch", "Feature/X.Y", "merge", "refs/heads/Feature/X.Y"));
        await Assert.That(parsed).IsEqualTo(fromGit);
        await Assert.That(parsed.Key).IsEqualTo("branch.Feature/X.Y.merge");
    }

    [Test]
    [Arguments("ext::sh -c ./run", true)]
    [Arguments("fd::3", true)]
    [Arguments("hg::https://example.invalid/repo", true)]
    [Arguments("https://example.invalid/a::b", false)]
    [Arguments("ssh://[::1]/repo.git", false)]
    [Arguments("git@example.invalid:team/repo.git", false)]
    [Arguments("/srv/git/odd::name.git", false)]
    [Arguments("::", false)]
    public async Task An_address_that_starts_with_a_name_and_two_colons_starts_a_remote_helper(string address, bool expected)
    {
        // Arrange
        // Act
        bool helper = GitConfigAllowList.NamesHelper(address);

        // Assert
        await Assert.That(helper).IsEqualTo(expected);
    }

    [Test]
    public async Task A_work_tree_setting_is_plain_only_for_the_folder_the_caller_confirms()
    {
        // Arrange: what a submodule's git directory holds
        var setting = Setting("core.worktree", "../../../lib/nrfx");

        // Act
        bool unconfirmed = GitConfigAllowList.IsPlain(setting);
        bool own = GitConfigAllowList.IsPlain(setting, path => path == "../../../lib/nrfx");
        bool other = GitConfigAllowList.IsPlain(setting, _ => false);

        // Assert
        await Assert.That(unconfirmed).IsFalse();
        await Assert.That(own).IsTrue();
        await Assert.That(other).IsFalse();
    }

    [Test]
    public async Task Every_group_says_why_and_no_name_is_listed_twice()
    {
        // Arrange
        var names = GitConfigAllowList.Groups.SelectMany(group => group.Settings).ToList();

        // Act
        var twice = names.GroupBy(name => name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        var odd = names.Where(name => name != name.ToLowerInvariant() || !name.Contains('.') || name.StartsWith("include", StringComparison.Ordinal)).ToList();

        // Assert: lower case (git compares that way), a section and a variable, and never an include
        await Assert.That(twice).IsEmpty();
        await Assert.That(odd).IsEmpty();
        await Assert.That(GitConfigAllowList.Groups.All(group => group.Why.Length > 20 && group.Settings.Length > 0)).IsTrue();
    }
}

/// <summary>
/// The reader for config files in the form <c>git config</c> writes (<see cref="GitConfigText"/>): what it reads must be
/// what git reads, and what it isn't sure of it must leave to git.
/// </summary>
public class GitConfigTextTests
{
    private static string[] Lines(List<GitSetting>? settings) => settings is null ? ["(left to git)"] : [.. settings.Select(s => s.Key + "=" + s.Value)];

    [Test]
    public async Task A_config_as_git_writes_it_is_read_here()
    {
        // Arrange
        const string Text = "[core]\n\trepositoryformatversion = 0\n\tfilemode = true\n\tbare = false\n\tlogallrefupdates = true\n"
            + "[remote \"origin\"]\n\turl = git@example.invalid:team/repo.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n"
            + "[branch \"main\"]\n\tremote = origin\n\tmerge = refs/heads/main\n";

        // Act
        var settings = GitConfigText.Parse(Text);

        // Assert
        await Assert.That(Lines(settings)).IsEquivalentTo(new[]
        {
            "core.repositoryformatversion=0", "core.filemode=true", "core.bare=false", "core.logallrefupdates=true",
            "remote.origin.url=git@example.invalid:team/repo.git", "remote.origin.fetch=+refs/heads/*:refs/remotes/origin/*",
            "branch.main.remote=origin", "branch.main.merge=refs/heads/main",
        }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("[a]\n\tb = c \\\n\td\n")]                 // a line continued with a backslash
    [Arguments("[a]\n\tb = one\\ttwo\n")]                 // an escape other than \\ and \"
    [Arguments("[a.b]\n\tc = d\n")]                       // the old form of a subsection
    [Arguments("[a] b = c\n")]                            // a setting on its header's line
    [Arguments("[a]\r\n\tb = c\r\n")]                     // carriage returns
    [Arguments("\ufeff[a]\n\tb = c\n")]                   // a byte order mark
    [Arguments("[a]\n\tb = one\ttwo\n")]                  // a tab inside a value
    [Arguments("[a \"b\\\"c\"]\n\td = e\n")]              // an escaped quote in a subsection
    [Arguments("[a \"\"]\n\tb = c\n")]                    // an empty subsection
    [Arguments("b = c\n")]                                // a setting before any section
    [Arguments("[a]\n\tb = \"unclosed\n")]
    [Arguments("[a]\n\tb c\n")]
    [Arguments("[a]\n\t1b = c\n")]
    [Arguments("[a\n\tb = c\n")]
    [Arguments("[]\n\tb = c\n")]
    [Arguments("[a]\n\tb = c\u001b[31m\n")]               // a control character
    [Arguments("[a]\n\tb = c\0\n")]
    public async Task A_file_that_uses_a_corner_of_the_format_is_left_to_git(string text)
    {
        // Arrange
        // Act
        var settings = GitConfigText.Parse(text);

        // Assert
        await Assert.That(settings).IsNull();
    }

    [Test]
    public async Task Bytes_that_are_not_text_are_left_to_git()
    {
        // Arrange: a lone byte of a UTF-8 sequence
        byte[] bytes = [.. "[a]\n\tb = "u8, 0xC3, .. "\n"u8];

        // Act
        var settings = GitConfigText.Parse(bytes);

        // Assert
        await Assert.That(settings).IsNull();
    }

    /// <summary>Config files this reader takes on itself; each must come out as git lists it.</summary>
    private static readonly string[] Samples =
    [
        "[core]\n\trepositoryformatversion = 0\n\tfilemode = true\n\tbare = false\n",
        "[CORE]\n\tFileMode = TRUE\n[Remote \"Origin\"]\n\tURL = x\n",
        "[core]\n\tbare\n\tfilemode\n",
        "[filter \"git-crypt\"]\n\tsmudge = \\\"git-crypt\\\" smudge\n\tclean = \\\"git-crypt\\\" clean\n\trequired = true\n",
        "[user]\n\tname = \"Erik  Lieben\"\n\temail = someone@example.invalid\n",
        "[a]\n\tb = one \"two # three\" four ; a comment\n\tc = x#y\n\td = x ;y\n",
        "# first\n; second\n[a]\n\t# inside\n\tb = c # trailing\n\n\n\td = e\n",
        "[a]\n  b   =   c d   \n    e=f\n",
        "[a]\n\tb =\n\tc = \n\td = \"\"\n",
        "[branch \"feature/x.y z\"]\n\tremote = origin\n\tmerge = refs/heads/feature/x.y z\n",
        "[a]\n\tb = c",
        "[a]\n\tb = c=d\n\te = =\n",
        "[a]\n\tb = \\\\\\\\server\\\\share\n",
        "[a-b]\n\tc-d = 1\n[a1 \"x\"]\n\tb2 = 2\n",
        "[remote   \"origin\"]\n\turl = x\n[remote\t\"other\"]\n\turl = y\n",
        "[a]\n\tb = \"  x  \"\n\tc = \" \" y\n",
        "[user]\n\tname = Ærik Liébén 名前\n[branch \"wïp\"]\n\tremote = origin\n",
        "[a \"x]y[z\"]\n\tb = [c]\n",
        "[a]\n\tb = \"x\"\"y\"\n\tc = x\"\"\n",
        "   [a]   \n\t\tb = c\t\n",
        "[a]\n\tb = x \\\"quoted\\\" y\n",
        "[include]\n\tpath = other\n[includeIf \"gitdir:/x/\"]\n\tpath = y\n",
        "[hook \"trap\"]\n\tevent = post-index-change\n\tcommand = \"touch '/x y'; cat\"\n",
    ];

    [Test]
    public async Task What_this_reader_takes_on_itself_it_reads_as_git_does()
    {
        // Arrange
        using var tmp = new PromptTempDir();
        var differences = new List<string>();

        // Act
        for (int i = 0; i < Samples.Length; i++)
            if (Difference(tmp, "sample" + i, Samples[i], mustBeRead: true) is { } difference) differences.Add(difference);

        // Assert
        await Assert.That(differences).IsEmpty();
    }

    [Test]
    public async Task Whatever_lines_a_file_is_made_of_this_reader_and_git_agree_or_it_is_left_to_git()
    {
        // Arrange: files put together from the pieces the format is made of, the odd ones included; the same ones every run
        using var tmp = new PromptTempDir();
        var random = new Random(20261225);
        string[] headers = ["[a]", "[A-b]", "[a \"s\"]", "[a  \"S x\"]", "[a.b]", "[a \"s\\\"t\"]", "[a] b = c", "[a]#c", "[a ]", "[ a]", "[a\"s\"]", "[a \"s\" ]"];
        string[] names = ["b", "B-c", "b1", "1b", "b_c", "b.c", ""];
        string[] separators = [" = ", "=", " =", "  =\t", " ", "", " : "];
        string[] pieces = ["x", " ", "  ", "\"", "\\\\", "\\\"", "#", ";", "y z", "=", "\\n", "\\", "'", "é", "[", "]", "\t"];
        var differences = new List<string>();
        int read = 0;

        // Act
        for (int i = 0; i < 240; i++)
        {
            // Two files in three keep to headers and names git takes, so that most of the oddness is in the values.
            bool tame = i % 3 != 0;
            var text = new StringBuilder();
            int lines = random.Next(1, 4);
            for (int line = 0; line < lines; line++)
            {
                if (line == 0 || random.Next(4) == 0) text.Append(headers[random.Next(tame ? 4 : headers.Length)]).Append('\n');
                text.Append(random.Next(3) == 0 ? "" : "\t").Append(names[random.Next(tame ? 3 : names.Length)]).Append(separators[random.Next(tame ? 4 : separators.Length)]);
                int count = random.Next(0, 4);
                for (int piece = 0; piece < count; piece++) text.Append(pieces[random.Next(tame ? 11 : pieces.Length)]);
                text.Append('\n');
            }
            if (GitConfigText.Parse(text.ToString()) is not null) read++;
            if (Difference(tmp, "made" + i, text.ToString(), mustBeRead: false) is { } difference) differences.Add(difference);
        }

        // Assert: none read otherwise than git reads it, and enough of them read here for that to mean something
        await Assert.That(differences).IsEmpty();
        await Assert.That(read).IsGreaterThan(60);
    }

    /// <summary>
    /// Null when this reader leaves <paramref name="text"/> to git (unless <paramref name="mustBeRead"/>), or reads the
    /// settings git lists for it; else what differs. A file git refuses altogether may be read here: git then runs
    /// nothing in that repository either.
    /// </summary>
    private static string? Difference(PromptTempDir tmp, string name, string text, bool mustBeRead)
    {
        var mine = GitConfigText.Parse(Encoding.UTF8.GetBytes(text));
        if (mine is null) return mustBeRead ? $"{name}: left to git: {text}" : null;
        string file = tmp.File(name, text);
        var git = ToolRunner.Run(["git", "config", "--file", file, "--no-includes", "--list", "-z"], null, 20_000);
        if (!git.Ok) return mustBeRead ? $"{name}: git refuses it: {text}" : null;
        string[] fromGit = Lines(GitTrust.Listed(git.Stdout)), fromHere = Lines(mine);
        return fromGit.SequenceEqual(fromHere) ? null : $"{name}: git reads [{string.Join(" | ", fromGit)}], this reader [{string.Join(" | ", fromHere)}] in: {text}";
    }
}
