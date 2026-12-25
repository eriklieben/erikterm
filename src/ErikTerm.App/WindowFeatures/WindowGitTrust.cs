using ErikTerm.App.Integrations;
using ErikTerm.App.Panes;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// "Trust this repository's git configuration?" on the window's info bar. A repository whose own configuration holds
/// more than plain settings shows its branch only (<see cref="GitTrust"/>); the first time the focused pane is in such
/// a repository the bar asks, with what was found: <b>Trust</b> (the full status from then on),
/// <b>Show all</b> (every such setting, in the palette's list; nothing is opened or run) and <b>Keep branch only</b>
/// (not asked again). ✕ leaves it unanswered until the next start. It is asked once per repository, whatever the
/// number of panes, tabs and windows in it, only while nothing else is on the bar, and it takes neither the keyboard
/// nor the focus. The same choices are in the menu of the pane's git pill (right click) and in the palette, where a
/// change of mind goes too, and a click on the mark in erikterm's prompt brings the question back.
/// <para>
/// It also notes the repositories in which the user ran git themselves (git_trust_after_command), from command lines
/// that carried the pane's own shell key (<see cref="GitTypedCommand"/>): those count as trusted without a question.
/// </para>
/// </summary>
internal sealed class WindowGitTrust(IFeatureWindow window, InfoBar infoBar, RepoScan scan, Lock gate)
{
    /// <summary>The repositories asked about since this process started, in any window: once is enough.</summary>
    private static readonly HashSet<string> Asked = new(StringComparer.Ordinal);

    /// <summary>The window's menu, and the pane whose git pill is under a point (null: none), set by the window that owns both.</summary>
    public Action<List<ContextMenu.Item>, float, float>? OpenMenu;
    public Func<float, float, Pane?>? PillAt;

    /// <summary>For each pane, how many of its commands had finished at the last look.</summary>
    private Dictionary<int, long> _finished = [];
    private Dictionary<int, long> _finishedNow = [];
    private readonly List<Pane> _ranGit = [];
    private string? _shown; // the repository the bar asks about
    private int _epoch = GitTrustStore.Epoch;
    private long _lookAt;

    private const int LookMs = 250;

    private static long Now => Environment.TickCount64;

    /// <summary>Tick hook (main thread): the answers given elsewhere, the git commands typed since, and the question when it is due.</summary>
    public void Tick(long now)
    {
        if (now < _lookAt) return;
        _lookAt = now + LookMs;
        if (_epoch != GitTrustStore.Epoch)
        {
            _epoch = GitTrustStore.Epoch;
            AnswersChanged(now);
        }
        NoteTypedGit();
        if (window.Settings.GitStatus && window.IsCurrentWindow && infoBar.Current is null
            && scan.Tracks.Of(window.Focused)?.Repo is { Trust: { Kind: GitTrustKind.Asks, Repository: { } repository } trust }
            && Asked.Add(repository))
            Show(trust, now);
    }

    // ---- The question ----------------------------------------------------------------------------------------------

    private void Show(GitTrustState trust, long now)
    {
        if (trust.Repository is not { } repository) return;
        _shown = repository;
        var (text, detail) = GitTrustQuestion.Texts(trust.Settings);
        infoBar.Show(new InfoBarMessage
        {
            Key = GitTrustQuestion.Key,
            Priority = GitTrustQuestion.Priority,
            Tone = InfoBarTone.Warning,
            Icon = Icons.Warning,
            Text = text,
            Detail = detail,
            Buttons =
            [
                new InfoBarButton(GitTrustQuestion.Answers[0], () => Trust(trust)),
                new InfoBarButton(GitTrustQuestion.Answers[1], () => ShowSettings(trust)),
                new InfoBarButton(GitTrustQuestion.Answers[2], () => KeepBranchOnly(trust)),
            ],
            Dismissed = () => Hide(Now),
        }, window.Theme, now);
        window.Redraw();
    }

    private void Hide(long now)
    {
        if (_shown is null) return;
        _shown = null;
        infoBar.Remove(GitTrustQuestion.Key, now);
        window.Redraw();
    }

    /// <summary>
    /// The question for <paramref name="pane"/>'s repository, again: from a click on the prompt's mark. Also after
    /// "keep branch only", which is how one changes one's mind from the prompt.
    /// </summary>
    public void AskAgain(Pane pane)
    {
        if (scan.Tracks.Of(pane)?.Repo?.Trust is { } known)
        {
            AskAbout(known);
            return;
        }
        // git_status is off, or its first answer isn't in yet: asked here, off the UI thread (it starts git).
        if (scan.Tracks.Cwd(pane) is not { } cwd) return;
        scan.Jobs.Run(() => GitTrust.WorkTree(cwd).Trust, trust => AskAbout(trust), wakeLoop: true);
    }

    private void AskAbout(GitTrustState? trust)
    {
        if (GitTrustQuestion.CanTrust(trust)) Show(trust!, Now);
        else window.Toast(ToastKind.Info, "Nothing to decide here", "erikterm's git status is on for this repository");
    }

    private void Trust(GitTrustState trust) =>
        Answer(trust, GitTrustAnswer.Trusted, "Trusted this repository", "Its git status is on. The pill's menu takes it back.");

    private void KeepBranchOnly(GitTrustState trust) =>
        Answer(trust, GitTrustAnswer.Declined, "Keeping the branch only", "Not asked again. The pill's menu changes that.");

    private void StopTrusting(GitTrustState trust) =>
        Answer(trust, GitTrustAnswer.Declined, "No longer trusted", "Branch only from now on. The pill's menu changes that.");

    private void Answer(GitTrustState trust, GitTrustAnswer answer, string title, string detail)
    {
        if (trust.Repository is not { } repository) return;
        Asked.Add(repository);
        if (!GitTrustStore.Default.Answer(repository, answer))
        {
            window.Toast(ToastKind.Error, "Couldn't keep that answer", $"{GitTrustStore.Default.Path} can't be written");
            return;
        }
        window.Toast(answer == GitTrustAnswer.Trusted ? ToastKind.Success : ToastKind.Info, title, detail);
        long now = Now;
        _epoch = GitTrustStore.Epoch;
        AnswersChanged(now);
    }

    /// <summary>An answer was given (here, or in another window): the question about that repository goes, and every status is read again.</summary>
    private void AnswersChanged(long now)
    {
        if (_shown is { } repository && GitTrustStore.Default.Lookup(repository) is not null) Hide(now);
#pragma warning disable S3267 // State is a struct in a field of the repo: it is changed in place, which a Select would do to a copy.
        foreach (var repo in scan.Git.Repos.Values)
        {
            repo.State.BlockedUntil = 0;
            RefreshPolicy.Request(ref repo.State);
        }
#pragma warning restore S3267
        scan.Tracks.ScanSoon();
        window.Redraw();
    }

    /// <summary>
    /// "Show all": every setting that isn't plain, in the palette's list: the repository's own text, shown here and nowhere else
    /// (no editor is started, no git is run for it). Enter copies the line.
    /// </summary>
    private void ShowSettings(GitTrustState trust)
    {
        var list = new List<Command>(trust.Settings.Count);
        for (int i = 0; i < trust.Settings.Count; i++)
        {
            string line = GitTrustQuestion.Line(trust.Settings[i]);
            list.Add(new Command
            {
                Id = "git-trust-setting:" + i, Category = "", Title = line, Icon = Icons.Gear, TitleIsPayload = true,
                Run = () => Clipboard.Copy(window, line, "Copied the setting"),
            });
        }
        window.OpenPalette(list, new CommandPalette.Options
        {
            Placeholder = "Settings in its git config that aren't plain…",
            Noun = "settings", Hints = SettingHints,
        });
    }

    private static readonly (string[] Keys, string Label)[] SettingHints = [(["↵"], "copy")];

    // ---- The pill's menu and the palette ---------------------------------------------------------------------------

    /// <summary>A right click on a pane's git pill: its menu, when there is something to decide about the repository; false otherwise.</summary>
    public bool PillMenu(float x, float y)
    {
        if (PillAt?.Invoke(x, y) is not { } pane || scan.Tracks.Of(pane)?.Repo?.Trust is not { } trust) return false;
        var items = new List<ContextMenu.Item>();
        foreach (var (title, icon, run) in Choices(trust)) items.Add(new ContextMenu.Item(title, icon, null, run));
        if (items.Count == 0) return false;
        OpenMenu?.Invoke(items, x, y);
        return true;
    }

    /// <summary>Palette hook: the same choices for the focused pane's repository.</summary>
    public void AddCommands(List<Command> list)
    {
        if (scan.Tracks.Of(window.Focused)?.Repo?.Trust is not { } trust) return;
        foreach (var (title, icon, run) in Choices(trust))
            list.Add(new Command { Id = "git-trust:" + title, Category = "Git", Title = title, Icon = icon, Run = run });
    }

    /// <summary>What can be done about a repository's standing: nothing for a plain one, or one a trusted folder covers.</summary>
    private IEnumerable<(string Title, int Icon, Action Run)> Choices(GitTrustState trust)
    {
        if (GitTrustQuestion.CanTrust(trust))
        {
            yield return ("Trust This Repository", Icons.Check, () => Trust(trust));
            if (trust.Kind == GitTrustKind.Asks) yield return ("Keep Branch Only for This Repository", Icons.Close, () => KeepBranchOnly(trust));
        }
        else if (GitTrustQuestion.CanStopTrusting(trust)) yield return ("Stop Trusting This Repository", Icons.Close, () => StopTrusting(trust));
        else yield break;
        yield return ("Show the Settings That Aren't Plain…", Icons.Eye, () => ShowSettings(trust));
    }

    // ---- git_trust_after_command -----------------------------------------------------------------------------------

    /// <summary>
    /// Looks at what each pane's shell finished since the last look. One command, and none started since: the folder
    /// the pane is in now is the folder that command ran in, which is what makes it count.
    /// </summary>
    private void NoteTypedGit()
    {
        if (!window.Settings.GitTrustAfterCommand) return;
        window.SyncActiveTab();
        var tabs = window.Tabs;
        lock (gate)
        {
            for (int t = 0; t < tabs.Count; t++)
                if (tabs.Items[t].Layout is { } layout) NotePanes(layout.LeafList);
            if (tabs.Count == 0) NotePanes(window.Layout.LeafList);
        }
        (_finished, _finishedNow) = (_finishedNow, _finished);
        _finishedNow.Clear();
        if (_ranGit.Count == 0) return;
        foreach (var pane in _ranGit)
        {
            // Outside the terminals' lock: the folder may be read from /proc, and git is asked about it in the background.
            if (pane.BelievedDirectory is not { } cwd) continue;
            scan.Jobs.Run(() => GitTrust.WorkTree(cwd).Trust, NoteUsed);
        }
        _ranGit.Clear();
    }

    /// <summary>With the terminals locked.</summary>
    private void NotePanes(IReadOnlyList<Pane> panes)
    {
        for (int i = 0; i < panes.Count; i++)
        {
            var pane = panes[i];
            long finished = pane.Term.CommandsFinished;
            _finishedNow[pane.Id] = finished;
            if (!_finished.TryGetValue(pane.Id, out long seen) || finished != seen + 1 || pane.Term.CommandRunning) continue;
            if (pane.Term.TryGetFinishedCommand(seen, out var command) && command.CommandLine is { } line && GitTypedCommand.Counts(line, command.ExitCode))
                _ranGit.Add(pane);
        }
    }

    /// <summary>Only a repository that would be asked about is noted: a plain one needs no answer, and one the user answered about keeps it.</summary>
    private static void NoteUsed(GitTrustState? trust)
    {
        if (trust is { Kind: GitTrustKind.Asks, Repository: { } repository }) GitTrustStore.Default.NoteUsed(repository);
    }
}
