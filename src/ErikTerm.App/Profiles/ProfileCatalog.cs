using ErikTerm.Config;

namespace ErikTerm.App.Profiles;

/// <summary>
/// The profiles a user can pick: the detected shells (<see cref="ProfileDetection"/>, found once per process) merged
/// with the config's <c>[[profile]]</c> tables (<see cref="Merge"/>), and <c>default_profile</c>. Detection that is
/// slow (WSL's distributions on Windows) runs on a worker thread from <see cref="Prime"/>; until it is done the
/// menus show what is known, and only a profile asked for by name waits for it (a few seconds at most).
/// </summary>
internal sealed class ProfileCatalog(Func<List<ShellProfile>> fast, Func<List<ShellProfile>>? slow, Func<string, bool> fileExists)
{
    /// <summary>How long a lookup by name waits for slow detection (wsl.exe) before giving up on the name.</summary>
    private const int WaitMs = 6000;

    /// <summary>This machine's: /etc/shells (Linux, macOS), or the Windows shells plus WSL.</summary>
    public static ProfileCatalog Shared { get; } = OperatingSystem.IsWindows()
        ? new ProfileCatalog(ProfileDetection.DetectWindows, ProfileDetection.DetectWsl, File.Exists)
        : new ProfileCatalog(ProfileDetection.DetectUnix, null, File.Exists);

    private readonly Lock _gate = new();
    private List<ShellProfile>? _fast;
    private Task<List<ShellProfile>>? _slow;
    private (Settings? Settings, bool SlowDone, List<ShellProfile> List) _merged = (null, false, []);

    /// <summary>Starts detection (the slow part on a worker thread), so the menus have it by the time they open.</summary>
    public void Prime()
    {
        lock (_gate)
        {
            if (slow is not null) _slow ??= Task.Run(() =>
            {
                try { return slow(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return new List<ShellProfile>(); }
            });
        }
    }

    /// <summary>The shells found on this machine so far, as a new list.</summary>
    public List<ShellProfile> DetectedProfiles()
    {
        Prime();
        lock (_gate)
        {
            _fast ??= fast();
            return _slow is { IsCompletedSuccessfully: true } done ? [.. _fast, .. done.Result] : [.. _fast];
        }
    }

    private bool SlowDone
    {
        get
        {
            lock (_gate) return _slow is null or { IsCompleted: true };
        }
    }

    /// <summary>Every profile to offer, in order: the configured ones, then the detected ones they don't change or hide.</summary>
    public List<ShellProfile> All(Settings settings)
    {
        bool slowDone = SlowDone;
        var cached = _merged;
        if (ReferenceEquals(cached.Settings, settings) && cached.SlowDone == slowDone) return cached.List;
        var list = Merge(DetectedProfiles(), settings.Profiles, fileExists);
        _merged = (settings, slowDone, list);
        return list;
    }

    /// <summary>The profile named <paramref name="name"/> (any case); waits for slow detection when it isn't known yet.</summary>
    public ShellProfile? Find(Settings settings, string name)
    {
        if (FindIn(All(settings), name) is { } found) return found;
        Task? pending;
        lock (_gate) pending = _slow;
        if (pending is null || pending.IsCompleted) return null;
        try { pending.Wait(WaitMs); }
        catch (AggregateException) { return null; }
        return FindIn(All(settings), name);
    }

    public static ShellProfile? FindIn(IEnumerable<ShellProfile> profiles, string name) =>
        profiles.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>default_profile, when it names a profile; null keeps the behavior from before profiles (default_prog, else the shell).</summary>
    public ShellProfile? Default(Settings settings) => settings.DefaultProfile is { Length: > 0 } name ? Find(settings, name) : null;

    /// <summary>What a new pane runs when nothing else is asked for: the default profile's program, else default_prog, else the platform's shell.</summary>
    public string[] DefaultShell(Settings settings) => Default(settings)?.Argv ?? settings.DefaultProg?.ToArray() ?? Pty.Pty.DefaultShellCommand();

    /// <summary>
    /// The detected profiles with the configured ones applied: a configured profile named like a detected one changes it
    /// (what it leaves out, such as the command, stays the detected one's) or, with hidden = true, takes it out; any
    /// other configured profile is added, and needs a command. Configured profiles come first, in the config's order.
    /// A command written as one string that is an existing file (a path with spaces) runs as one word.
    /// </summary>
    public static List<ShellProfile> Merge(IReadOnlyList<ShellProfile> detected, IReadOnlyList<ProfileSettings> configured, Func<string, bool> fileExists)
    {
        var result = new List<ShellProfile>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in configured)
        {
            var found = FindIn(detected, c.Name);
            if (found is not null) taken.Add(found.Name);
            if (!c.Hidden && Configure(c, found, fileExists) is { } profile) result.Add(profile);
        }
        foreach (var d in detected.Where(d => !taken.Contains(d.Name) && FindIn(result, d.Name) is null)) result.Add(d);
        return result;
    }

    /// <summary>
    /// The profile <paramref name="c"/> configures, over the detected one by its name (<paramref name="found"/>, if
    /// any); null when there is nothing to start: no command, and no detected shell by that name.
    /// </summary>
    private static ShellProfile? Configure(ProfileSettings c, ShellProfile? found, Func<string, bool> fileExists)
    {
        string[]? argv = c.CommandText is { } text && fileExists(text) ? [text] : c.Command?.ToArray();
        argv ??= found?.Argv;
        if (argv is not { Length: > 0 } || argv[0].Length == 0) return null;
        return new ShellProfile
        {
            Name = c.Name,
            Argv = argv,
            Cwd = c.Cwd ?? found?.Cwd,
            Environment = c.Environment.Count > 0 ? c.Environment : found?.Environment ?? new Dictionary<string, string>(),
            Scheme = c.Scheme ?? found?.Scheme,
            Icon = c.Icon ?? found?.Icon,
            Color = c.Color ?? found?.Color,
            Detected = found is not null,
        };
    }
}
