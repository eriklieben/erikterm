using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The hooks <c>erikterm prompt init SHELL</c> prints. Each passes the folder, the last exit status, how long the command
/// ran, the terminal's width, whether it is the shell's first prompt and (inside the request) the shell's PATH and where
/// it runs (<see cref="PromptFacts"/>, found by the hook itself, so the script is the same in every session and can be
/// cached: <see cref="PromptInitCache"/>).
/// <para>
/// zsh and PowerShell 7 ask over a Unix socket in the shell itself, no process started: erikterm's own inside erikterm,
/// elsewhere the prompt service (<see cref="PromptServer"/>), which <c>erikterm prompt print --serve</c> starts the first
/// time it isn't there. bash, fish and Windows PowerShell 5.1 run <c>erikterm prompt print</c>, which asks erikterm or the
/// service the same way, or draws the prompt itself.
/// </para>
/// <para>
/// The answer is LEFT, RIGHT and TRANSIENT, separated by U+001F. The empty line before a prompt (LEFT's leading newline)
/// is printed by the hook, outside the prompt, so the prompt's marks stay on its first line. After Enter the prompt shrinks
/// to TRANSIENT where the shell can redraw it: zsh (zle-line-finish), fish 4.1+ (--final-rendering) and PowerShell
/// (PSReadLine's Enter); bash can't without a line editor of its own. zsh and PowerShell also keep the connection open
/// while the prompt is shown: when the git run it started changes the prompt, the new one comes on it and the prompt is
/// redrawn in place (zsh: zle -F and reset-prompt; PowerShell: an event and InvokePrompt), what is typed staying as it is.
/// </para>
/// <para>
/// Prompt marks: inside erikterm its shell integration marks the prompt (OSC 133) and the hooks here run before it marks
/// PS1. Elsewhere (Windows Terminal, VS Code, any terminal that reads OSC 133) the same integration script, embedded in
/// erikterm, is loaded by the init so the marks are there too; Windows Terminal also gets its own directory sequence
/// (OSC 9;9) for duplicating a tab in the same folder.
/// </para>
/// </summary>
internal static class PromptInit
{
    private const string ExePlaceholder = "@EXE@";
    private const string ServicePlaceholder = "@SERVICE@";

    /// <param name="shell">The shell.</param>
    /// <param name="exe">This erikterm, run for <c>prompt print</c>.</param>
    /// <param name="service">The prompt service's socket outside erikterm; null: none (every prompt drawn by <c>prompt print</c>).</param>
    /// <param name="os">The system's name for the facts (<see cref="PromptFacts.Os"/>): the same in every session of this machine.</param>
    public static string Script(PromptShell shell, string exe, string? service = null, string os = "linux") => shell switch
    {
        PromptShell.Zsh => Zsh.Replace("@WT@", ShWindowsTerminal, StringComparison.Ordinal).Replace(ExePlaceholder, ShQuote(exe), StringComparison.Ordinal)
            .Replace(ServicePlaceholder, ShQuote(service ?? ""), StringComparison.Ordinal)
            .Replace("@OS@", ZshDoubleQuoted(JsonString(os)), StringComparison.Ordinal) + Marks("erikterm.zsh", ShMarks),
        PromptShell.Bash => Bash.Replace("@WT@", ShWindowsTerminal, StringComparison.Ordinal).Replace(ExePlaceholder, ShQuote(exe), StringComparison.Ordinal)
            .Replace(ServicePlaceholder, ShQuote(service ?? ""), StringComparison.Ordinal) + Marks("erikterm.bash", ShMarks),
        PromptShell.Fish => Fish.Replace(ExePlaceholder, FishQuote(exe), StringComparison.Ordinal)
            .Replace(ServicePlaceholder, FishQuote(service ?? ""), StringComparison.Ordinal) + Marks("erikterm.fish", FishMarks),
        PromptShell.Pwsh => Pwsh.Replace(ExePlaceholder, PwshQuote(exe), StringComparison.Ordinal)
            .Replace(ServicePlaceholder, PwshQuote(service ?? ""), StringComparison.Ordinal)
            .Replace("@OS@", JsonString(os), StringComparison.Ordinal) + Marks("erikterm.ps1", PwshMarks),
        _ => "",
    };

    /// <summary>A JSON string literal, quotes included.</summary>
    internal static string JsonString(string text) =>
        "\"" + System.Text.Json.JsonEncodedText.Encode(text, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";

    /// <summary>Text for inside a zsh double-quoted string: \, ", $ and ` escaped.</summary>
    internal static string ZshDoubleQuoted(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("$", "\\$", StringComparison.Ordinal).Replace("`", "\\`", StringComparison.Ordinal);

    /// <summary>The integration script, wrapped so it loads only outside erikterm (inside, erikterm loads its own).</summary>
    private static string Marks(string file, string wrapper) =>
        ShellIntegration.ScriptText(file) is { } script ? wrapper.Replace("@SCRIPT@", script.TrimEnd(), StringComparison.Ordinal) : "";

    /// <summary>'…' for sh, zsh and bash: a ' inside becomes '\''.</summary>
    internal static string ShQuote(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>'…' for fish: \ and ' escaped with a backslash.</summary>
    internal static string FishQuote(string s) => "'" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    /// <summary>'…' for PowerShell: a ' inside is doubled, and so are the typographic quotes it reads as one.</summary>
    internal static string PwshQuote(string s) => PowerShellQuote.Literal(s);

    private const string Zsh = """
        # erikterm prompt for zsh: eval "$(erikterm prompt init zsh)"
        typeset -g __erikterm_prompt_exe=@EXE@ __erikterm_prompt_service=@SERVICE@
        typeset -g __erikterm_prompt_ps1='' __erikterm_prompt_rps1='' __erikterm_prompt_t0='' __erikterm_prompt_transient=''
        typeset -g __erikterm_prompt_first=1 __erikterm_prompt_wtpwd='' __erikterm_prompt_wtdir='' __erikterm_prompt_facts=''
        typeset -g __erikterm_prompt_out='' __erikterm_prompt_fd='' __erikterm_prompt_rest='' __erikterm_prompt_tries=0
        typeset -g __erikterm_prompt_shown=''   # exit status, duration and first of the prompt on screen; empty after Enter
        zmodload zsh/datetime 2>/dev/null
        zmodload zsh/net/socket 2>/dev/null
        zmodload zsh/system 2>/dev/null
        setopt prompt_subst prompt_percent
        PS1='${__erikterm_prompt_ps1}'
        RPS1='${__erikterm_prompt_rps1}'

        # $1 as the inside of a JSON string, in REPLY.
        __erikterm_prompt_json() {
          local s=${1//\\/\\\\}
          s=${s//\"/\\\"}
          REPLY=${s//[[:cntrl:]]/}
        }

        # Where this shell runs (root, ssh, a container), sent with each request: a prompt drawn elsewhere describes the shell.
        () {
          local -a f=(false false false false false)
          local user host REPLY
          (( EUID == 0 )) && f[1]=true
          [[ -n $SSH_CONNECTION || -n $SSH_TTY ]] && f[2]=true
          [[ -n $REMOTE_CONTAINERS || -e /.dockerenv || -e /run/.containerenv ]] && f[3]=true
          [[ ${CODESPACES:l} == true ]] && f[4]=true
          [[ $TERM_PROGRAM == erikterm ]] && f[5]=true
          __erikterm_prompt_json "${USER:-$USERNAME}"; user=$REPLY
          __erikterm_prompt_json "${HOST%%.*}"; host=$REPLY
          __erikterm_prompt_facts="{\"elevated\":$f[1],\"ssh\":$f[2],\"container\":$f[3],\"codespaces\":$f[4],\"erikterm\":$f[5],\"user\":\"$user\",\"host\":\"$host\",\"os\":@OS@}"
        }

        # Whether the socket $1 may be asked: itself a socket of this user (not a link to one), in a real folder of this
        # user with nothing for group or others, which is how erikterm makes and checks it. The runtime folder can be
        # under a shared temp directory, where anyone could have made that name first; what answers there would get this
        # shell's folder and PATH and write its prompt. Tests of the shell itself: nothing is started.
        __erikterm_prompt_sock_ok() {
          emulate -L zsh
          [[ -n $1 && ! -L $1 && -S $1 && -O $1 ]] || return 1
          local dir=${1:h}
          [[ ! -L $dir && -d $dir && -O $dir ]] || return 1
          local -a private=( ${dir}(N/f:go-rwx:) )
          (( $#private ))
        }

        # Lets go of the connection kept open for a redraw.
        __erikterm_prompt_close() {
          [[ -n $__erikterm_prompt_fd ]] || return 0
          zle -F $__erikterm_prompt_fd 2>/dev/null
          { exec {__erikterm_prompt_fd}>&- } 2>/dev/null   # braces: a redirect on exec itself would stay for the whole shell
          __erikterm_prompt_fd='' __erikterm_prompt_rest=''
        }

        # $1 holds answers, each ending in \x1e: the last whole one in __erikterm_prompt_out, the start of the next kept.
        # (Split, not ${1%…*}: a pattern is matched again at every position, and the prompt is long.)
        __erikterm_prompt_take() {
          local -a parts=("${(@ps:\x1e:)1}")
          __erikterm_prompt_out=$parts[-2]
          __erikterm_prompt_rest=$parts[-1]
        }

        # Asks the socket $1 for the prompt ($2: the request's fields): the answer in __erikterm_prompt_out. The connection
        # stays open (__erikterm_prompt_fd) for the prompt drawn again once git is done. Fails without an answer in time.
        __erikterm_prompt_ask() {
          local fd buf got='' rc=0 REPLY
          zsocket $1 2>/dev/null || return 1
          fd=$REPLY
          print -rn -u $fd -- "{\"command\":\"prompt\",\"shell_prompt\":{\"shell\":\"zsh\",\"raw\":true,\"redraw\":true,$2,\"facts\":$__erikterm_prompt_facts}}"$'\n' 2>/dev/null
          while :; do
            sysread -i $fd -t 0.1 buf 2>/dev/null
            rc=$?
            (( rc == 0 )) || break
            got+=$buf
            [[ $got == *$'\x1e'* ]] && break
          done
          if [[ $got == *$'\x1e'* ]]; then
            __erikterm_prompt_take "$got"
          elif (( rc == 5 )) && [[ -n $got ]]; then
            __erikterm_prompt_out=$got   # an erikterm from before redraws: the prompt alone
          else
            exec {fd}>&-
            return 1
          fi
          if (( rc == 5 )); then exec {fd}>&-; else __erikterm_prompt_fd=$fd; fi
          return 0
        }

        # LEFT, RIGHT and TRANSIENT of the answer $1.
        __erikterm_prompt_apply() {
          local -a parts=("${(@ps:\x1f:)1}")
          __erikterm_prompt_ps1=$parts[1] __erikterm_prompt_rps1=$parts[2] __erikterm_prompt_transient=$parts[3]
        }

        __erikterm_prompt_preexec() {
          __erikterm_prompt_close
          __erikterm_prompt_t0=$EPOCHREALTIME
        }

        # The prompt for exit status $1, duration $2 (ms) and first $3 (true or false) at the terminal's width now, in
        # __erikterm_prompt_out.
        __erikterm_prompt_fetch() {
          local ret=$1 ms=$2 first=$3 sock='' tried=0 inside=0 qcwd qpath REPLY
          __erikterm_prompt_out=''
          # Inside erikterm its socket, elsewhere the prompt service: asked from here, no process started.
          if __erikterm_prompt_sock_ok "$ERIKTERM_SOCKET"; then
            sock=$ERIKTERM_SOCKET inside=1
          elif __erikterm_prompt_sock_ok "$__erikterm_prompt_service"; then
            sock=$__erikterm_prompt_service
          fi
          if [[ -n $sock ]] && (( ${+builtins[zsocket]} && ${+builtins[sysread]} )); then
            tried=1
            __erikterm_prompt_json "$PWD"; qcwd=$REPLY
            __erikterm_prompt_json "$PATH"; qpath=$REPLY
            __erikterm_prompt_ask $sock "\"first\":$first,\"exit\":$ret,\"duration_ms\":$ms,\"width\":${COLUMNS:-0},\"cwd\":\"$qcwd\",\"path\":\"$qpath\"" \
              && [[ $sock == $__erikterm_prompt_service ]] && __erikterm_prompt_tries=0
          fi
          if [[ -z $__erikterm_prompt_out ]]; then
            local -a opts=(--shell zsh --cwd "$PWD" --exit $ret --duration-ms $ms --width ${COLUMNS:-0})
            (( tried )) && opts+=(--local)
            [[ $first == true ]] && opts+=(--first)
            # Outside erikterm: this prompt drawn by erikterm prompt print, which starts the service for the next ones.
            if [[ -n $__erikterm_prompt_service ]] && (( ! inside && __erikterm_prompt_tries++ < 3 )); then
              opts+=(--serve $__erikterm_prompt_service)
            fi
            __erikterm_prompt_out=$("$__erikterm_prompt_exe" prompt print "${opts[@]}" 2>/dev/null)
          fi
          [[ -n $__erikterm_prompt_out ]] || __erikterm_prompt_out=$'%# \x1f\x1f'
        }

        # While the prompt is shown: the prompt drawn again when git changed it (__erikterm_prompt_redraw).
        __erikterm_prompt_watch() {
          [[ -n $__erikterm_prompt_fd ]] || return 0
          [[ -o zle ]] && zle -F -w $__erikterm_prompt_fd __erikterm_prompt_redraw 2>/dev/null || __erikterm_prompt_close
        }

        __erikterm_prompt_precmd() {
          local ret=$? ms=-1 first=false
          __erikterm_prompt_close
          if [[ -n $__erikterm_prompt_t0 && -n $EPOCHREALTIME ]]; then
            (( ms = (EPOCHREALTIME - __erikterm_prompt_t0) * 1000 ))
            ms=${ms%.*}
          fi
          __erikterm_prompt_t0=''
          (( __erikterm_prompt_first )) && first=true
          __erikterm_prompt_first=0
          __erikterm_prompt_shown="$ret $ms $first"
          __erikterm_prompt_fetch $ret $ms $first
          __erikterm_prompt_apply "$__erikterm_prompt_out"
          # The empty line before the prompt, outside it: the prompt's marks stay on its first line.
          if [[ $__erikterm_prompt_ps1 == $'\n'* ]]; then print; __erikterm_prompt_ps1=${__erikterm_prompt_ps1#$'\n'}; fi
          __erikterm_prompt_watch
          @WT@
          return $ret
        }

        # The terminal changed size while the prompt is shown: the same prompt asked again for the new width and drawn in
        # place, what is typed stays. (zsh has drawn the old one again by now; this replaces it.)
        __erikterm_prompt_winch() {
          [[ -n $__erikterm_prompt_shown ]] && zle || return 0
          __erikterm_prompt_close
          __erikterm_prompt_fetch ${=__erikterm_prompt_shown}
          __erikterm_prompt_apply "${__erikterm_prompt_out#$'\n'}"
          __erikterm_prompt_watch
          zle .reset-prompt 2>/dev/null
          zle -R
        }

        # More on the connection while the prompt is shown: the prompt drawn again (redrawn in place; what is typed stays),
        # or its end.
        __erikterm_prompt_redraw() {
          local buf
          if [[ -z $2 ]] && sysread -i $1 -t 0 buf 2>/dev/null; then
            __erikterm_prompt_rest+=$buf
            [[ $__erikterm_prompt_rest == *$'\x1e'* ]] || return 0
            __erikterm_prompt_take "$__erikterm_prompt_rest"
            __erikterm_prompt_apply "${__erikterm_prompt_out#$'\n'}"
            zle .reset-prompt 2>/dev/null
            zle -R
          else
            __erikterm_prompt_close
          fi
        }

        # After Enter: the prompt shrinks to the marker (the transient prompt); the marks around PS1 stay.
        __erikterm_prompt_line_finish() {
          __erikterm_prompt_close
          __erikterm_prompt_shown=''
          [[ -n $__erikterm_prompt_transient ]] || return 0
          __erikterm_prompt_ps1=$__erikterm_prompt_transient
          __erikterm_prompt_rps1=''
          zle .reset-prompt 2>/dev/null
        }

        autoload -Uz add-zsh-hook
        add-zsh-hook preexec __erikterm_prompt_preexec
        # Before erikterm's shell integration marks the prompt (its last hook), wherever it was loaded.
        precmd_functions=(${precmd_functions:#(__erikterm_prompt_precmd|__erikterm_precmd_last)} __erikterm_prompt_precmd ${(M)precmd_functions:#__erikterm_precmd_last})
        if [[ -o interactive ]] && autoload -Uz add-zle-hook-widget 2>/dev/null; then
          zle -N __erikterm_prompt_redraw
          zle -N __erikterm_prompt_line_finish
          add-zle-hook-widget line-finish __erikterm_prompt_line_finish
          # A TRAPWINCH of your own from before this line keeps running, first.
          if (( ${+functions[TRAPWINCH]} )) && [[ $functions[TRAPWINCH] != *__erikterm_prompt_winch* ]]; then
            functions[__erikterm_prompt_winch_before]=$functions[TRAPWINCH]
          fi
          TRAPWINCH() {
            (( ${+functions[__erikterm_prompt_winch_before]} )) && __erikterm_prompt_winch_before "$@"
            __erikterm_prompt_winch
            return 0
          }
        fi

        """;

    /// <summary>zsh and bash, in the precmd hook.</summary>
    private const string ShWindowsTerminal = """
        # Windows Terminal (WSL): its own directory sequence, for a new tab in the same folder.
          if [[ -n $WT_SESSION ]] && command -v wslpath >/dev/null 2>&1; then
            if [[ $PWD != "$__erikterm_prompt_wtpwd" ]]; then
              __erikterm_prompt_wtpwd=$PWD
              __erikterm_prompt_wtdir=$(wslpath -w "$PWD" 2>/dev/null)
            fi
            # Not for a folder whose name holds a control character: it would end the sequence early.
            [[ -n $__erikterm_prompt_wtdir && $PWD$__erikterm_prompt_wtdir != *[[:cntrl:]]* ]] && printf '\e]9;9;%s\e\\' "$__erikterm_prompt_wtdir"
          fi
        """;

    /// <summary>zsh and bash: prompt marks (OSC 133) and the directory (OSC 7) outside erikterm: erikterm's own shell integration.</summary>
    private const string ShMarks = """
        if [[ $TERM_PROGRAM != erikterm ]]; then
        __erikterm_prompt_marks() {
        @SCRIPT@
        }
        __erikterm_prompt_marks
        unset -f __erikterm_prompt_marks
        fi

        """;

    private const string Bash = """
        # erikterm prompt for bash: eval "$(erikterm prompt init bash)"
        __erikterm_prompt_exe=@EXE@
        __erikterm_prompt_service=@SERVICE@
        __erikterm_prompt_ps1=''
        __erikterm_prompt_t0=''
        __erikterm_prompt_e=''
        __erikterm_prompt_first=1
        __erikterm_prompt_wtpwd=''
        __erikterm_prompt_wtdir=''

        # Whether this shell runs inside erikterm with its socket there: itself a socket of this user (not a link to one)
        # in a real folder of this user. Only decides whether the prompt service is used; erikterm prompt print makes the
        # connection and checks the socket and its folder in full (bash can't read a folder's mode without a process).
        __erikterm_prompt_inside() {
          local s=$ERIKTERM_SOCKET d
          [[ -n $s && ! -L $s && -S $s && -O $s ]] || return 1
          d=${s%/*}
          [[ ! -L $d && -d $d && -O $d ]]
        }

        __erikterm_prompt_precmd() {
          local ret=$? ms=-1 now out left
          if [[ -n $__erikterm_prompt_t0 ]]; then
            if [[ -n $EPOCHREALTIME ]]; then
              now=${EPOCHREALTIME/[.,]/}
              ms=$(( (10#$now - 10#$__erikterm_prompt_t0) / 1000 ))
            else
              ms=$(( (SECONDS - __erikterm_prompt_t0) * 1000 ))
            fi
          fi
          __erikterm_prompt_t0=''
          local -a opts=(--shell bash --cwd "$PWD" --exit "$ret" --duration-ms "$ms" --width "${COLUMNS:-0}")
          (( __erikterm_prompt_first )) && opts+=(--first)
          __erikterm_prompt_first=0
          # Outside erikterm: asks the prompt service (started the first time it isn't there), no git run here.
          if [[ -n $__erikterm_prompt_service ]] && ! __erikterm_prompt_inside; then
            opts+=(--serve "$__erikterm_prompt_service")
          fi
          out=$("$__erikterm_prompt_exe" prompt print "${opts[@]}" 2>/dev/null)
          [[ -n $out ]] || out='$ '
          left=${out%%$'\x1f'*}
          # The empty line before the prompt, outside it: the prompt's marks stay on its first line.
          if [[ $left == $'\n'* ]]; then printf '\n'; left=${left#$'\n'}; fi
          __erikterm_prompt_ps1=$left
          @WT@
          return $ret
        }

        # The prompt is a variable PS1 expands, so a folder named like $(...) is shown, never run.
        shopt -s promptvars
        PS1='${__erikterm_prompt_ps1}'
        # PS0 (bash 4.4+) is expanded as a command starts: note the time there, printing nothing.
        if [[ -n $EPOCHREALTIME ]]; then
          __erikterm_prompt_ps0='${__erikterm_prompt_e:0:$((__erikterm_prompt_t0=10#${EPOCHREALTIME/[.,]/},0))}'
        else
          __erikterm_prompt_ps0='${__erikterm_prompt_e:0:$((__erikterm_prompt_t0=SECONDS,0))}'
        fi
        [[ $PS0 == *__erikterm_prompt_t0* ]] || PS0="${PS0}${__erikterm_prompt_ps0}"
        # First in PROMPT_COMMAND, or just before erikterm's integration marks PS1 when it is already loaded.
        if [[ "$(declare -p PROMPT_COMMAND 2>/dev/null)" == "declare -a"* ]]; then
          if [[ " ${PROMPT_COMMAND[*]} " != *" __erikterm_prompt_precmd "* ]]; then
            if [[ ${PROMPT_COMMAND[${#PROMPT_COMMAND[@]}-1]} == __erikterm_prompt_last ]]; then
              PROMPT_COMMAND=("${PROMPT_COMMAND[@]:0:${#PROMPT_COMMAND[@]}-1}" __erikterm_prompt_precmd __erikterm_prompt_last)
            else
              PROMPT_COMMAND=(__erikterm_prompt_precmd "${PROMPT_COMMAND[@]}")
            fi
          fi
        elif [[ $PROMPT_COMMAND != *__erikterm_prompt_precmd* ]]; then
          if [[ $PROMPT_COMMAND == *'; __erikterm_prompt_last' ]]; then
            PROMPT_COMMAND="${PROMPT_COMMAND%'; __erikterm_prompt_last'}; __erikterm_prompt_precmd; __erikterm_prompt_last"
          else
            PROMPT_COMMAND="__erikterm_prompt_precmd${PROMPT_COMMAND:+; $PROMPT_COMMAND}"
          fi
        fi

        """;

    private const string Fish = """
        # erikterm prompt for fish: erikterm prompt init fish | source
        set -g __erikterm_prompt_exe @EXE@
        set -g __erikterm_prompt_service @SERVICE@
        set -g __erikterm_prompt_left ''
        set -g __erikterm_prompt_right ''
        set -g __erikterm_prompt_transient ''
        set -g __erikterm_prompt_ms -1
        set -g __erikterm_prompt_first 1
        # fish 4.1+: after Enter fish draws the prompt once more with --final-rendering (the transient prompt).
        set -g fish_transient_prompt 1

        # Whether this shell runs inside erikterm with its socket there: itself a socket of this user (not a link to one)
        # in a real folder of this user. Only decides whether the prompt service is used; erikterm prompt print makes the
        # connection and checks the socket and its folder in full.
        function __erikterm_prompt_inside
            set -l s "$ERIKTERM_SOCKET"
            test -n "$s"; and not test -L "$s"; and test -S "$s"; and test -O "$s"; or return 1
            set -l d (string replace -r '/[^/]*$' '' -- "$s")
            not test -L "$d"; and test -d "$d"; and test -O "$d"
        end

        function __erikterm_prompt_postexec --on-event fish_postexec
            set -g __erikterm_prompt_ms $CMD_DURATION
        end

        # erikterm's shell integration on fish before 4 wraps fish_prompt (loaded before config.fish): fill in what it wraps.
        set -l __erikterm_prompt_name fish_prompt
        functions -q __erikterm_original_prompt; and set __erikterm_prompt_name __erikterm_original_prompt

        function $__erikterm_prompt_name
            set -l ret $status
            if contains -- --final-rendering $argv
                if test -n "$__erikterm_prompt_transient"
                    printf '%s' $__erikterm_prompt_transient
                else
                    printf '%s' $__erikterm_prompt_left
                end
                return
            end
            set -l ms $__erikterm_prompt_ms
            set -g __erikterm_prompt_ms -1
            set -l opts --shell fish --cwd "$PWD" --exit $ret --duration-ms $ms --width $COLUMNS
            test "$__erikterm_prompt_first" = 1; and set -a opts --first
            set -g __erikterm_prompt_first 0
            # Outside erikterm: asks the prompt service (started the first time it isn't there), no git run here.
            if test -n "$__erikterm_prompt_service"; and not __erikterm_prompt_inside
                set -a opts --serve $__erikterm_prompt_service
            end
            set -l out ($__erikterm_prompt_exe prompt print $opts 2>/dev/null | string collect --no-trim-newlines)
            test -n "$out"; or set out '> '
            set -l parts (string split -m 2 \x1f -- "$out")
            set -g __erikterm_prompt_left "$parts[1]"
            set -g __erikterm_prompt_right "$parts[2]"
            set -g __erikterm_prompt_transient "$parts[3]"
            printf '%s' $parts[1]
            # Windows Terminal (WSL): its own directory sequence, for a new tab in the same folder.
            # Not for a folder whose name holds a control character: it would end the sequence early.
            if set -q WT_SESSION; and command -q wslpath; and not string match -qr '[[:cntrl:]]' -- "$PWD"
                printf '\e]9;9;%s\e\\' (wslpath -w "$PWD" 2>/dev/null)
            end
        end

        function fish_right_prompt
            contains -- --final-rendering $argv; and return
            printf '%s' $__erikterm_prompt_right
        end

        """;

    private const string FishMarks = """
        # Prompt marks (OSC 133) and the directory (OSC 7) outside erikterm: erikterm's own shell integration.
        if test "$TERM_PROGRAM" != erikterm
        @SCRIPT@
        end

        """;

    private const string Pwsh = """
        # erikterm prompt for PowerShell: erikterm prompt init pwsh | Out-String | Invoke-Expression
        $global:__ErikTermPromptExe = @EXE@
        $global:__ErikTermPromptService = @SERVICE@
        $global:__ErikTermPromptLastId = -1
        $global:__ErikTermPromptFirst = $true
        $global:__ErikTermPromptTransient = $null
        $global:__ErikTermPromptShowTransient = $false
        $global:__ErikTermPromptExtra = -1
        $global:__ErikTermPromptTries = 0
        $global:__ErikTermPromptConn = $null      # the connection kept open for a redraw
        $global:__ErikTermPromptRedrawn = $null   # the prompt drawn again, for the prompt call of the redraw
        $global:__ErikTermPromptReading = $false  # PSReadLine is reading a line: a redraw may happen
        $global:__ErikTermPromptTimer = $null
        # PSReadLine: the console host has it loaded already; imported here otherwise, not found through the command
        # search. Its options are set on the object itself (GetOptions), not through the cmdlets.
        $global:__ErikTermPromptReadLine = $null -ne ('Microsoft.PowerShell.PSConsoleReadLine' -as [type])
        if (-not $global:__ErikTermPromptReadLine) { $global:__ErikTermPromptReadLine = [bool](Import-Module PSReadLine -PassThru -ErrorAction Ignore) }
        # PowerShell 7 (.NET with Unix sockets, Windows 10 and later too) asks erikterm or the prompt service itself; 5.1 runs
        # erikterm prompt print.
        $global:__ErikTermPromptSockets = $PSVersionTable.PSVersion.Major -ge 7

        # The inside of a JSON string. (A control character in a folder's name: the request is refused, prompt print draws it.)
        function global:__ErikTermPromptJson([string]$s) { $s.Replace('\', '\\').Replace('"', '\"') }

        # Where this shell runs (an elevated administrator or root, ssh, a container), sent with each request. PowerShell 7:
        # IsPrivilegedProcess (root, or an elevated administrator); Windows PowerShell 5.1 asks Windows.
        $global:__ErikTermPromptFacts = [string]::Concat('{"elevated":',
            $(if ($global:__ErikTermPromptSockets) { [Environment]::IsPrivilegedProcess } else { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }).ToString().ToLowerInvariant(),
            ',"ssh":', ([bool]($env:SSH_CONNECTION -or $env:SSH_TTY)).ToString().ToLowerInvariant(),
            ',"container":', ([bool]($env:REMOTE_CONTAINERS -or [IO.File]::Exists('/.dockerenv') -or [IO.File]::Exists('/run/.containerenv'))).ToString().ToLowerInvariant(),
            ',"codespaces":', ($env:CODESPACES -eq 'true').ToString().ToLowerInvariant(),
            ',"erikterm":', ($env:TERM_PROGRAM -eq 'erikterm').ToString().ToLowerInvariant(),
            ',"user":"', (__ErikTermPromptJson ([Environment]::UserName)), '","host":"', (__ErikTermPromptJson ([Environment]::MachineName)),
            '","os":@OS@}')

        # Whether the socket $path may be asked. Linux and macOS: itself a socket of this user (not a link to one) in a real
        # folder of this user with nothing for group or others, which is how erikterm makes and checks it; the runtime
        # folder can be under a shared temp directory, where anyone could have made that name first. Who owns a file takes
        # a cmdlet to ask (milliseconds), so that is asked when a socket is first used and again when its folder is
        # another one than it was (its creation time); in between, only that the socket is there and is no link. Windows
        # has no quick way to ask for an owner and keeps the folder in the user's own profile: there only a link is
        # refused. A socket that fails is left to erikterm prompt print, which checks the same.
        $global:__ErikTermPromptSockSeen = @{}
        function global:__ErikTermPromptSockOk([string]$path) {
            if (-not $path -or -not [IO.File]::Exists($path)) { return $false }
            try {
                if ($null -ne [IO.FileInfo]::new($path).LinkTarget) { return $false }
                if ([IO.Path]::DirectorySeparatorChar -eq '\') { return $true }
                $dir = [IO.Path]::GetDirectoryName($path)
                $made = [IO.Directory]::GetCreationTimeUtc($dir).Ticks
                if ($global:__ErikTermPromptSockSeen[$path] -eq $made) { return $true }
                $s = Get-Item -LiteralPath $path -Force
                $d = Get-Item -LiteralPath $dir -Force
                $me = [Environment]::UserName
                if ("$($s.UnixStat.ItemType)" -ne 'Socket' -or $s.User -cne $me) { return $false }
                if ("$($d.UnixStat.ItemType)" -ne 'Directory' -or $d.User -cne $me -or -not "$($d.UnixMode)".EndsWith('------')) { return $false }
                $global:__ErikTermPromptSockSeen[$path] = $made
                return $true
            } catch { return $false }
        }

        # Lets go of the connection kept open for a redraw.
        function global:__ErikTermPromptClose {
            $global:__ErikTermPromptReading = $false
            if ($global:__ErikTermPromptTimer) { $global:__ErikTermPromptTimer.Stop() }
            if ($global:__ErikTermPromptConn) { try { $global:__ErikTermPromptConn.Dispose() } catch { } }
            $global:__ErikTermPromptConn = $null
        }

        # What comes on $conn up to an answer's end mark (0x1e) or the end of the connection, as text; $null when nothing came.
        # (Few constructs: each first use costs a new shell milliseconds.)
        function global:__ErikTermPromptRead($conn) {
            $buf = [byte[]]::new(65536)
            $got = 0
            $n = 1
            while ($n -gt 0 -and ($got -eq 0 -or $buf[$got - 1] -ne 30) -and $got -lt $buf.Length) {
                $n = $conn.Receive($buf, $got, $buf.Length - $got, [Net.Sockets.SocketFlags]::None)
                $got += $n
            }
            if ($got -gt 0) { [Text.Encoding]::UTF8.GetString($buf, 0, $got) }
        }

        # Asks the socket $path for the prompt; the connection stays open for the prompt drawn again once git is done.
        function global:__ErikTermPromptAsk([string]$path, [string]$request) {
            $conn = $null
            try {
                $conn = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::Unix, [Net.Sockets.SocketType]::Stream, [Net.Sockets.ProtocolType]::Unspecified)
                $conn.Connect([Net.Sockets.UnixDomainSocketEndPoint]::new($path))
                $conn.ReceiveTimeout = 100
                [void]$conn.Send([Text.Encoding]::UTF8.GetBytes($request))
                $text = __ErikTermPromptRead $conn
                if ($text -and $text[-1] -eq [char]30) {
                    $global:__ErikTermPromptConn = $conn
                    return $text.Split([char]30)[-2] # the newest, should a redraw have come too
                }
                $conn.Dispose()
                return $text # an erikterm from before redraws: the prompt alone, then the end
            } catch {
                if ($conn) { $conn.Dispose() }
                return $null
            }
        }

        # The timer's tick while the prompt is shown: the prompt drawn again came, redraw it in place.
        function global:__ErikTermPromptPoll {
            $conn = $global:__ErikTermPromptConn
            if (-not $conn -or -not $global:__ErikTermPromptReading) { __ErikTermPromptClose; return }
            try {
                if (-not $conn.Poll(0, [Net.Sockets.SelectMode]::SelectRead)) { return }
                $text = __ErikTermPromptRead $conn # the redraw, then the end: the only one
                __ErikTermPromptClose
                if (-not $text -or $text[-1] -ne [char]30) { return }
                # Only while nothing is typed yet: PSReadLine doesn't redraw a line being edited from an event.
                $line = $null
                [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$null)
                if ($line) { return }
                $global:__ErikTermPromptRedrawn = $text.Split([char]30)[-2]
                [Microsoft.PowerShell.PSConsoleReadLine]::InvokePrompt()
            } catch { __ErikTermPromptClose }
        }

        # Watches the kept connection while PSReadLine reads the line: a timer's event, set up at the second prompt (setting up
        # events is slow, and the first prompt shouldn't wait for it). The first prompt isn't redrawn.
        function global:__ErikTermPromptWatch([bool]$first) {
            if (-not $global:__ErikTermPromptReadLine -or $first) { __ErikTermPromptClose; return }
            if (-not $global:__ErikTermPromptTimer) {
                $global:__ErikTermPromptTimer = [Timers.Timer]::new(50)
                $null = Register-ObjectEvent -InputObject $global:__ErikTermPromptTimer -EventName Elapsed -SourceIdentifier ErikTermPromptRedraw -Action { __ErikTermPromptPoll }
                # A command starts however it was entered (the line goes to the history): no redraw while it runs.
                $options = [Microsoft.PowerShell.PSConsoleReadLine]::GetOptions()
                $global:__ErikTermPromptHistory = $options.AddToHistoryHandler
                $options.AddToHistoryHandler = {
                    param([string]$line)
                    __ErikTermPromptClose
                    $original = $global:__ErikTermPromptHistory
                    if ($original -is [scriptblock]) { & $original $line } elseif ($original) { $original.Invoke($line) } else { $true }
                }
            }
            $global:__ErikTermPromptReading = $true
            $global:__ErikTermPromptTimer.Start()
        }

        # Enter: no redraw once the line is accepted. When the prompt has a transient part (transient = true) it shrinks to it
        # first, then the line runs. Bound here, so an Enter binding of your own after this line in $PROFILE wins.
        if ($global:__ErikTermPromptReadLine) {
            [Microsoft.PowerShell.PSConsoleReadLine]::SetKeyHandler('Enter', {
                try {
                    $parseErrors = $null
                    [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$null, [ref]$null, [ref]$parseErrors, [ref]$null)
                    if ($parseErrors.Count -eq 0) {
                        __ErikTermPromptClose
                        if ($global:__ErikTermPromptTransient) {
                            $global:__ErikTermPromptShowTransient = $true
                            [Microsoft.PowerShell.PSConsoleReadLine]::InvokePrompt()
                        }
                    }
                } finally {
                    $global:__ErikTermPromptShowTransient = $false
                    [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
                }
            }, 'ErikTermTransientPrompt', 'Shrinks the prompt to its marker, then runs the line')
        }

        # The answer as the prompt: LEFT (its empty line before it printed outside it), TRANSIENT kept for after Enter.
        function global:__ErikTermPromptShow([string]$out, [string]$cwd, [bool]$again) {
            $parts = $out.Split([char]0x1f)
            $left = $parts[0]
            $global:__ErikTermPromptTransient = if ($parts.Length -ge 3 -and $parts[2]) { $parts[2] } else { $null }
            if ($left.StartsWith("`n")) {
                if (-not $again) { [Console]::Write("`n") }
                $left = $left.Substring(1)
            }
            # erikterm's own empty line (only after a command that printed something) goes out before the prompt too:
            # PSReadLine would count it into the width of a one-line prompt.
            $gap = "$([char]27)]7502;gap$([char]27)\"
            if ($left.Contains($gap)) {
                if (-not $again) { [Console]::Write($gap) }
                $left = $left.Replace($gap, '')
            }
            # PSReadLine redraws a prompt of more than one line only when told how many more it has.
            $extra = $left.Split("`n").Length - 1
            if ($global:__ErikTermPromptReadLine -and $extra -ne $global:__ErikTermPromptExtra) {
                $global:__ErikTermPromptExtra = $extra
                [Microsoft.PowerShell.PSConsoleReadLine]::GetOptions().ExtraPromptLineCount = $extra
            }
            # Windows Terminal: its own directory sequence, for a new tab in the same folder.
            # Not for a folder whose name holds a control character: it would end the sequence early.
            if ($env:WT_SESSION -and $cwd -notmatch '\p{Cc}') { $left = "$([char]27)]9;9;`"$cwd`"$([char]27)\" + $left }
            $left
        }

        # The prompt from erikterm prompt print: asks erikterm or the prompt service (starting it), or draws it itself.
        function global:__ErikTermPromptPrint([object[]]$opts) {
            $encoding = [Console]::OutputEncoding
            try {
                [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
                $out = & $global:__ErikTermPromptExe @opts 2>$null
                if ($null -ne $out) { return ($out -join "`n") }
            } catch {
            } finally {
                try { [Console]::OutputEncoding = $encoding } catch { }
            }
            $null
        }

        function global:prompt {
            $ok = $?
            $code = $global:LASTEXITCODE
            if ($global:__ErikTermPromptShowTransient) {
                $global:__ErikTermPromptShowTransient = $false
                return $global:__ErikTermPromptTransient
            }
            $cwd = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
            if ($null -ne $global:__ErikTermPromptRedrawn) {
                $again = $global:__ErikTermPromptRedrawn
                $global:__ErikTermPromptRedrawn = $null
                return (__ErikTermPromptShow $again $cwd $true)
            }
            __ErikTermPromptClose
            $exit = if ($ok) { 0 } elseif ($code -is [int] -and $code -ne 0) { $code } else { 1 }
            $ms = -1
            if ($global:__ErikTermPromptLastId -lt 0) {
                $global:__ErikTermPromptLastId = 0 # the first prompt: no command of its own to time (and no Get-History to pay for)
            } else {
                $last = Get-History -Count 1
                if ($last -and $last.Id -ne $global:__ErikTermPromptLastId) {
                    $ms = [long]($last.EndExecutionTime - $last.StartExecutionTime).TotalMilliseconds
                    $global:__ErikTermPromptLastId = $last.Id
                }
            }
            $width = try { $Host.UI.RawUI.WindowSize.Width } catch { 0 }
            $first = $global:__ErikTermPromptFirst
            $global:__ErikTermPromptFirst = $false
            # Inside erikterm its socket, elsewhere the prompt service: asked from here, no process started.
            $inside = __ErikTermPromptSockOk $env:ERIKTERM_SOCKET
            $sock = if ($inside) { $env:ERIKTERM_SOCKET } elseif (__ErikTermPromptSockOk $global:__ErikTermPromptService) { $global:__ErikTermPromptService } else { $null }
            $out = $null
            if ($sock -and $global:__ErikTermPromptSockets) {
                $request = '{"command":"prompt","shell_prompt":{"shell":"pwsh","raw":true,"redraw":true,"first":' + "$first".ToLowerInvariant() +
                    ',"exit":' + $exit + ',"duration_ms":' + $ms + ',"width":' + $width + ',"cwd":"' + (__ErikTermPromptJson $cwd) +
                    '","path":"' + (__ErikTermPromptJson $env:PATH) + '","facts":' + $global:__ErikTermPromptFacts + "}}`n"
                $out = __ErikTermPromptAsk $sock $request
                if ($null -ne $out -and -not $inside) { $global:__ErikTermPromptTries = 0 }
            }
            if ($null -eq $out) {
                $opts = @('prompt', 'print', '--shell', 'pwsh', '--cwd', $cwd, '--exit', $exit, '--duration-ms', $ms, '--width', $width)
                if ($first) { $opts += '--first' }
                if ($sock -and $global:__ErikTermPromptSockets) { $opts += '--local' }
                # Outside erikterm: this prompt drawn by erikterm prompt print, which starts the service for the next ones.
                if ($global:__ErikTermPromptService -and -not $inside -and $global:__ErikTermPromptTries -lt 3) {
                    $global:__ErikTermPromptTries++
                    $opts += @('--serve', $global:__ErikTermPromptService)
                }
                $out = __ErikTermPromptPrint $opts
            }
            $global:LASTEXITCODE = $code
            if ($null -eq $out) { return "PS $cwd> " }
            if ($global:__ErikTermPromptConn) { __ErikTermPromptWatch $first }
            __ErikTermPromptShow $out $cwd $false
        }

        """;

    private const string PwshMarks = """
        # Prompt marks (OSC 133) and the directory (OSC 7) outside erikterm: erikterm's own shell integration.
        if ($env:TERM_PROGRAM -ne 'erikterm') {
        & {
        @SCRIPT@
        }
        }

        """;
}
