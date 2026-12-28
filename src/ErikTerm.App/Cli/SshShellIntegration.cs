using System.IO.Compression;
using ErikTerm.App.Integrations;
using ErikTerm.Config;

namespace ErikTerm.App.Cli;

/// <summary>
/// Shell integration for the remote shell of <c>erikterm ssh</c> (ssh_shell_integration, off by default). The scripts
/// travel in the remote command line of the one connection you asked for, compressed, so there is no extra connection
/// and nothing is installed: <see cref="LaunchScript"/> puts the two a shell needs in a private temporary folder and
/// starts your login shell with them, the way <see cref="ShellIntegration"/> does here; the shell reads them and removes
/// the folder before your own startup files run.
/// <para>
/// The remote shell never gets the pane's key (<see cref="PaneKey"/>) or one of its own: its marks count like any other
/// output's. Its copy of the scripts also leaves out the directory (OSC 7), which says nothing about this machine.
/// </para>
/// </summary>
internal static class SshShellIntegration
{
    public const string SettingKey = "ssh_shell_integration";
    public const string OnFlag = "--shell-integration";
    public const string OffFlag = "--no-shell-integration";

    /// <summary>
    /// Names the temporary folder to the inject scripts (contrib/shell/inject): they were put there for this one shell,
    /// so they remove it once read.
    /// </summary>
    internal const string OnceVariable = "ERIKTERM_INJECT_ONCE";

    /// <summary>
    /// Options with which ssh gives no ordinary login shell in this terminal: no command, no tty, forwarding stdio, a
    /// subsystem, the background, stdin from /dev/null, a control command, or only printing something.
    /// </summary>
    private const string NoShellOptions = "NTWsfnOGQV";

    /// <summary>erikterm's own flags in front of ssh's options (ssh has none with two dashes): the last one, or null for the setting; and the rest.</summary>
    public static (bool? Wanted, IReadOnlyList<string> Args) TakeFlags(IReadOnlyList<string> args)
    {
        bool? wanted = null;
        int i = 0;
        for (; i < args.Count && args[i] is OnFlag or OffFlag; i++) wanted = args[i] == OnFlag;
        return (wanted, i == 0 ? args : [.. args.Skip(i)]);
    }

    /// <summary>The setting in the config file (the one <c>erikterm prompt</c> reads); off when it can't be read.</summary>
    public static bool SettingOn(string configPath)
    {
        try { return SettingsLoader.Load(configPath).Settings.SshShellIntegration; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Whether this is a plain login: a destination without a command, none of <see cref="NoShellOptions"/>, and nothing
    /// in ssh's own configuration (<paramref name="resolved"/>, from <c>ssh -G</c>) that a command would clash with: ssh
    /// refuses one next to a RemoteCommand. Without that output it can't be told, so no.
    /// </summary>
    public static bool IsPlainLogin(SshCommand.Arguments a, string? resolved)
    {
        if (a.Destination is null || a.Command.Count > 0 || SshCommand.HasOption(a.Options, NoShellOptions)) return false;
        if (string.IsNullOrWhiteSpace(resolved)) return false;
        foreach (var raw in resolved.Split('\n'))
        {
            string line = raw.Trim();
            int sp = line.IndexOf(' ');
            if (sp > 0 && ForbidsShell(line[..sp], line[(sp + 1)..])) return false;
        }
        return true;
    }

    private static bool ForbidsShell(string key, string value) => key switch
    {
        "remotecommand" => value != "none",
        "sessiontype" => value != "default",
        "requesttty" => value is "no" or "false",
        "stdinnull" or "forkafterauthentication" => value is "yes" or "true",
        _ => false,
    };

    /// <summary>The ssh to run: the user's arguments, a tty (ssh gives a command none by itself), and the command. Null: a script is missing.</summary>
    public static List<string>? Argv(string ssh, IReadOnlyList<string> args) =>
        RemoteCommand() is { } command ? [ssh, "-t", .. args, command] : null;

    /// <summary>
    /// What the remote login shell is given to run, in the form the terminfo connection has shown to work there:
    /// <c>sh -c '…' erikterm-ssh BLOB…</c>. Everything in it is erikterm's own: a script without a single quote, and
    /// base64. No host name, folder or setting is in it.
    /// </summary>
    internal static string? RemoteCommand()
    {
        if (ShellIntegration.Payload() is not { } files) return null;
        var words = new List<string> { "sh -c '" + LaunchScript + "'", "erikterm-ssh" };
        foreach (string path in SentFiles)
        {
            int i = files.FindIndex(f => f.Path == path);
            if (i < 0) return null;
            words.Add(Pack(files[i].Content));
        }
        return string.Join(' ', words);
    }

    /// <summary>The files sent, as <see cref="LaunchScript"/>'s $1 to $6: per shell the way in, then the integration.</summary>
    private static readonly string[] SentFiles =
    [
        "bash/erikterm-inject.bash", "erikterm.bash",
        "zsh/.zshenv", "erikterm.zsh",
        "fish-data/fish/vendor_conf.d/00-erikterm.fish", "erikterm.fish",
    ];

    private static string Pack(byte[] content)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(content);
        return Convert.ToBase64String(packed.GetBuffer(), 0, (int)packed.Length);
    }

    /// <summary>
    /// Run on the remote by <c>sh</c>. On one line and without a single quote, a double backslash or an exclamation mark,
    /// so that sh, bash, zsh, fish and csh all pass it on unchanged.
    /// <list type="bullet">
    /// <item>The message of the day: sshd leaves it out when there is a command.</item>
    /// <item><c>r</c> becomes the user's shell as sshd starts it, a login shell by the dash in front of its name. That takes
    /// an <c>exec -a</c>: sh's own, else bash's or zsh's; without one, <c>-l</c> for the shells known to have it.</item>
    /// <item><c>u</c> unpacks one file; gzip's checksum tells a wrong or cut off one apart.</item>
    /// <item>A ZDOTDIR from the user's own ~/.zshenv (the zsh that ran this script has read it) is dropped, so that the
    /// login shell starts from ~/.zshenv too.</item>
    /// <item>The folder comes from <c>mktemp -d</c> (0700), the files get 0600. The shell removes it as soon as it has read
    /// them; a watcher does when the shell never got to it (an /etc/zshenv that sets ZDOTDIR, an old fish).</item>
    /// <item>Another shell, or anything that fails before the shell starts: the shell as it is, nothing set.</item>
    /// </list>
    /// </summary>
    internal static readonly string LaunchScript = OneLine("""
        s=${SHELL:-/bin/sh}; [ -x "$s" ] || s=/bin/sh; k=${s##*/}; d=; f=; g=;
        r() {
          unset SHLVL;
          if (exec -a x true) >/dev/null 2>&1; then exec -a "-$k" "$s" "$@"; fi;
          if command -v bash >/dev/null 2>&1; then exec bash -c "n=\$1; s=\$2; shift 2; unset SHLVL; exec -a \"\$n\" \"\$s\" \"\$@\"" sh "-$k" "$s" "$@"; fi;
          if command -v zsh >/dev/null 2>&1; then exec zsh -f -c "n=\$1; s=\$2; shift 2; unset SHLVL; exec -a \"\$n\" \"\$s\" \"\$@\"" sh "-$k" "$s" "$@"; fi;
          case $k in sh|ash|dash|ksh|mksh|csh|tcsh|bash|zsh|fish) exec "$s" "$@" -l;; esac;
          exec "$s" "$@";
        };
        u() {
          for c in "base64 -d" "base64 -D" "openssl base64 -d -A"; do
            if printf %s "$1" | $c 2>/dev/null | gzip -dc >"$2" 2>/dev/null && [ -s "$2" ]; then return 0; fi;
          done;
          return 1;
        };
        [ -e "$HOME/.hushlogin" ] || cat /run/motd.dynamic /etc/motd 2>/dev/null;
        if [ "$k" = zsh ] && [ -n "${ZDOTDIR:-}" ] && grep ZDOTDIR "$HOME/.zshenv" >/dev/null 2>&1; then unset ZDOTDIR; fi;
        case $k in
          bash) f=bash/erikterm-inject.bash; g=erikterm.bash; shift 0;;
          zsh) f=zsh/.zshenv; g=erikterm.zsh; shift 2;;
          fish) f=fish-data/fish/vendor_conf.d/00-erikterm.fish; g=erikterm.fish; shift 4;;
        esac;
        [ -z "$f" ] || d=$(mktemp -d "${TMPDIR:-/tmp}/erikterm-ssh.XXXXXX" 2>/dev/null) || d=;
        [ -n "$d" ] || r;
        if (umask 077; mkdir -p "$d/${f%/*}" && u "$1" "$d/$f" && u "$2" "$d/$g") 2>/dev/null; then :; else rm -rf "$d"; r; fi;
        ( ( trap "" HUP INT; i=0; while [ -d "$d" ] && [ "$i" -lt 30 ]; do sleep 1; i=$((i+1)); done; rm -rf "$d" ) </dev/null >/dev/null 2>&1 & );
        export ERIKTERM_INJECT_ONCE="$d";
        case $k in
          bash)
            if [ -n "${ENV+x}" ]; then export ERIKTERM_ORIG_ENV="$ENV"; fi;
            export ENV="$d/$f";
            if [ -z "${HISTFILE+x}" ]; then export HISTFILE="$HOME/.bash_history" ERIKTERM_BASH_UNEXPORT_HISTFILE=1; fi;
            r --posix;;
          zsh)
            if [ -n "${ZDOTDIR+x}" ]; then export ERIKTERM_ORIG_ZDOTDIR="$ZDOTDIR"; fi;
            export ZDOTDIR="$d/zsh";
            r;;
          fish)
            if [ -n "${XDG_DATA_DIRS:-}" ]; then export ERIKTERM_ORIG_XDG_DATA_DIRS="$XDG_DATA_DIRS"; fi;
            export XDG_DATA_DIRS="$d/fish-data:${XDG_DATA_DIRS:-/usr/local/share:/usr/share}";
            r;;
        esac
        """);

    private static string OneLine(string script) =>
        string.Join(' ', script.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
