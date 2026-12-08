using ErikTerm.App.Integrations;

namespace ErikTerm.App.Prompt;

/// <summary>
/// The hooks <c>erikterm prompt init SHELL</c> prints. Each passes the folder, the last exit status, how long the command
/// ran, the terminal's width, whether it is the shell's first prompt and (inside the request) the shell's PATH. zsh talks
/// to erikterm's socket itself (zsh/net/socket, no process started); bash, fish and PowerShell run <c>erikterm prompt
/// print</c>, which asks erikterm or draws the prompt itself.
/// <para>
/// The answer is LEFT, RIGHT and TRANSIENT, separated by U+001F. The empty line before a prompt (LEFT's leading newline)
/// is printed by the hook, outside the prompt, so the prompt's marks stay on its first line. After Enter the prompt shrinks
/// to TRANSIENT where the shell can redraw it: zsh (zle-line-finish), fish 4.1+ (--final-rendering) and PowerShell
/// (PSReadLine's Enter); bash can't without a line editor of its own.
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

    public static string Script(PromptShell shell, string exe, bool twoLines, bool transient = true, PromptFacts? facts = null) => shell switch
    {
        PromptShell.Zsh => Zsh.Replace(ExePlaceholder, ShQuote(exe), StringComparison.Ordinal)
            .Replace("@FACTS@", ZshDoubleQuoted(FactsJson(facts ?? new PromptFacts())), StringComparison.Ordinal) + Marks("erikterm.zsh", ZshMarks),
        PromptShell.Bash => Bash.Replace(ExePlaceholder, ShQuote(exe), StringComparison.Ordinal) + Marks("erikterm.bash", BashMarks),
        PromptShell.Fish => Fish.Replace(ExePlaceholder, FishQuote(exe), StringComparison.Ordinal) + Marks("erikterm.fish", FishMarks),
        PromptShell.Pwsh => Pwsh.Replace(ExePlaceholder, PwshQuote(exe), StringComparison.Ordinal)
            .Replace("@EXTRA@", twoLines ? "1" : "0", StringComparison.Ordinal)
            .Replace("@TRANSIENT@", transient ? "$true" : "$false", StringComparison.Ordinal) + Marks("erikterm.ps1", PwshMarks),
        _ => "",
    };

    /// <summary>
    /// The facts as JSON. zsh asks the instance straight over the socket without starting a process, so where it runs is
    /// found once, by <c>prompt init</c> in the shell's own environment, and sent with every request.
    /// </summary>
    internal static string FactsJson(PromptFacts facts) => System.Text.Json.JsonSerializer.Serialize(facts, Ipc.IpcJson.Default.PromptFacts);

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

    /// <summary>'…' for PowerShell: a ' inside is doubled.</summary>
    internal static string PwshQuote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";

    private const string Zsh = """
        # erikterm prompt for zsh: eval "$(erikterm prompt init zsh)"
        typeset -g __erikterm_prompt_exe=@EXE@
        typeset -g __erikterm_prompt_ps1='' __erikterm_prompt_rps1='' __erikterm_prompt_t0='' __erikterm_prompt_transient=''
        typeset -g __erikterm_prompt_first=1 __erikterm_prompt_wtpwd='' __erikterm_prompt_wtdir=''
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

        __erikterm_prompt_preexec() {
          __erikterm_prompt_t0=$EPOCHREALTIME
        }

        __erikterm_prompt_precmd() {
          local ret=$? ms=-1 out='' tried=0 rc=0 fd buf REPLY qcwd qpath first=false left rest
          if [[ -n $__erikterm_prompt_t0 && -n $EPOCHREALTIME ]]; then
            (( ms = (EPOCHREALTIME - __erikterm_prompt_t0) * 1000 ))
            ms=${ms%.*}
          fi
          __erikterm_prompt_t0=''
          (( __erikterm_prompt_first )) && first=true
          __erikterm_prompt_first=0
          # Inside erikterm: ask the running instance over its socket, no process started.
          if [[ -n $ERIKTERM_SOCKET && -S $ERIKTERM_SOCKET ]] && (( ${+builtins[zsocket]} && ${+builtins[sysread]} )); then
            tried=1
            if zsocket $ERIKTERM_SOCKET 2>/dev/null; then
              fd=$REPLY
              __erikterm_prompt_json "$PWD"; qcwd=$REPLY
              __erikterm_prompt_json "$PATH"; qpath=$REPLY
              print -rn -u $fd -- "{\"command\":\"prompt\",\"shell_prompt\":{\"shell\":\"zsh\",\"raw\":true,\"first\":$first,\"exit\":$ret,\"duration_ms\":$ms,\"width\":${COLUMNS:-0},\"cwd\":\"$qcwd\",\"path\":\"$qpath\",\"facts\":@FACTS@}}"$'\n' 2>/dev/null
              while :; do
                sysread -i $fd -t 0.1 buf 2>/dev/null
                rc=$?
                (( rc == 0 )) || break
                out+=$buf
              done
              (( rc == 5 )) || out=''   # 5: the end of the answer; anything else (a timeout) and it is drawn below
              exec {fd}>&-
            fi
          fi
          if [[ -z $out ]]; then
            local -a opts=(--shell zsh --cwd "$PWD" --exit $ret --duration-ms $ms --width ${COLUMNS:-0})
            (( tried )) && opts+=(--local)
            [[ $first == true ]] && opts+=(--first)
            out=$("$__erikterm_prompt_exe" prompt print "${opts[@]}" 2>/dev/null)
          fi
          [[ -n $out ]] || out=$'%# \x1f\x1f'
          left=${out%%$'\x1f'*}
          rest=${out#*$'\x1f'}
          __erikterm_prompt_rps1=${rest%%$'\x1f'*}
          __erikterm_prompt_transient=${rest#*$'\x1f'}
          # The empty line before the prompt, outside it: the prompt's marks stay on its first line.
          if [[ $left == $'\n'* ]]; then print; left=${left#$'\n'}; fi
          __erikterm_prompt_ps1=$left
          # Windows Terminal (WSL): its own directory sequence, for a new tab in the same folder.
          if [[ -n $WT_SESSION ]] && (( ${+commands[wslpath]} )); then
            if [[ $PWD != $__erikterm_prompt_wtpwd ]]; then
              __erikterm_prompt_wtpwd=$PWD
              __erikterm_prompt_wtdir=$(wslpath -w "$PWD" 2>/dev/null)
            fi
            [[ -n $__erikterm_prompt_wtdir ]] && printf '\e]9;9;%s\e\\' "$__erikterm_prompt_wtdir"
          fi
          return $ret
        }

        # After Enter: the prompt shrinks to the marker (the transient prompt); the marks around PS1 stay.
        __erikterm_prompt_line_finish() {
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
          zle -N __erikterm_prompt_line_finish
          add-zle-hook-widget line-finish __erikterm_prompt_line_finish
        fi

        """;

    private const string ZshMarks = """
        # Prompt marks (OSC 133) and the directory (OSC 7) outside erikterm: erikterm's own shell integration.
        if [[ $TERM_PROGRAM != erikterm ]]; then
        __erikterm_prompt_marks() {
        @SCRIPT@
        }
        __erikterm_prompt_marks
        unfunction __erikterm_prompt_marks
        fi

        """;

    private const string Bash = """
        # erikterm prompt for bash: eval "$(erikterm prompt init bash)"
        __erikterm_prompt_exe=@EXE@
        __erikterm_prompt_ps1=''
        __erikterm_prompt_t0=''
        __erikterm_prompt_e=''
        __erikterm_prompt_first=1
        __erikterm_prompt_wtpwd=''
        __erikterm_prompt_wtdir=''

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
          out=$("$__erikterm_prompt_exe" prompt print "${opts[@]}" 2>/dev/null)
          [[ -n $out ]] || out='$ '
          left=${out%%$'\x1f'*}
          # The empty line before the prompt, outside it: the prompt's marks stay on its first line.
          if [[ $left == $'\n'* ]]; then printf '\n'; left=${left#$'\n'}; fi
          __erikterm_prompt_ps1=$left
          # Windows Terminal (WSL): its own directory sequence, for a new tab in the same folder.
          if [[ -n $WT_SESSION ]] && command -v wslpath >/dev/null 2>&1; then
            if [[ $PWD != "$__erikterm_prompt_wtpwd" ]]; then
              __erikterm_prompt_wtpwd=$PWD
              __erikterm_prompt_wtdir=$(wslpath -w "$PWD" 2>/dev/null)
            fi
            [[ -n $__erikterm_prompt_wtdir ]] && printf '\e]9;9;%s\e\\' "$__erikterm_prompt_wtdir"
          fi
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

    private const string BashMarks = """
        # Prompt marks (OSC 133) and the directory (OSC 7) outside erikterm: erikterm's own shell integration.
        if [[ $TERM_PROGRAM != erikterm ]]; then
        __erikterm_prompt_marks() {
        @SCRIPT@
        }
        __erikterm_prompt_marks
        unset -f __erikterm_prompt_marks
        fi

        """;

    private const string Fish = """
        # erikterm prompt for fish: erikterm prompt init fish | source
        set -g __erikterm_prompt_exe @EXE@
        set -g __erikterm_prompt_left ''
        set -g __erikterm_prompt_right ''
        set -g __erikterm_prompt_transient ''
        set -g __erikterm_prompt_ms -1
        set -g __erikterm_prompt_first 1
        # fish 4.1+: after Enter fish draws the prompt once more with --final-rendering (the transient prompt).
        set -g fish_transient_prompt 1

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
            set -l out ($__erikterm_prompt_exe prompt print $opts 2>/dev/null | string collect --no-trim-newlines)
            test -n "$out"; or set out '> '
            set -l parts (string split -m 2 \x1f -- "$out")
            set -g __erikterm_prompt_left "$parts[1]"
            set -g __erikterm_prompt_right "$parts[2]"
            set -g __erikterm_prompt_transient "$parts[3]"
            printf '%s' $parts[1]
            # Windows Terminal (WSL): its own directory sequence, for a new tab in the same folder.
            if set -q WT_SESSION; and command -q wslpath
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
        $global:__ErikTermPromptLastId = -1
        $global:__ErikTermPromptFirst = $true
        $global:__ErikTermPromptTransient = $null
        $global:__ErikTermPromptShowTransient = $false
        if (Get-Command Set-PSReadLineOption -ErrorAction Ignore) { Set-PSReadLineOption -ExtraPromptLineCount @EXTRA@ }

        function global:prompt {
            if ($global:__ErikTermPromptShowTransient) {
                $global:__ErikTermPromptShowTransient = $false
                return $global:__ErikTermPromptTransient
            }
            $ok = $?
            $code = $global:LASTEXITCODE
            $exit = if ($ok) { 0 } elseif ($code -is [int] -and $code -ne 0) { $code } else { 1 }
            $ms = -1
            $last = Get-History -Count 1
            if ($last -and $last.Id -ne $global:__ErikTermPromptLastId) {
                if ($global:__ErikTermPromptLastId -ge 0) { $ms = [long]($last.EndExecutionTime - $last.StartExecutionTime).TotalMilliseconds }
                $global:__ErikTermPromptLastId = $last.Id
            } elseif (-not $last -and $global:__ErikTermPromptLastId -lt 0) { $global:__ErikTermPromptLastId = 0 }
            $cwd = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
            $width = try { $Host.UI.RawUI.WindowSize.Width } catch { 0 }
            $opts = @('prompt', 'print', '--shell', 'pwsh', '--cwd', $cwd, '--exit', $exit, '--duration-ms', $ms, '--width', $width)
            if ($global:__ErikTermPromptFirst) { $opts += '--first'; $global:__ErikTermPromptFirst = $false }
            $encoding = [Console]::OutputEncoding
            $out = $null
            try {
                [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
                $out = & $global:__ErikTermPromptExe @opts 2>$null
            } catch {
            } finally {
                try { [Console]::OutputEncoding = $encoding } catch { }
            }
            $global:LASTEXITCODE = $code
            if ($null -eq $out) { return "PS $cwd> " }
            $parts = ($out -join "`n").Split([char]0x1f)
            $left = $parts[0]
            $global:__ErikTermPromptTransient = if ($parts.Length -ge 3 -and $parts[2]) { $parts[2] } else { $null }
            # The empty line before the prompt, outside it: the prompt's marks stay on its first line.
            if ($left.StartsWith("`n")) { [Console]::Write("`n"); $left = $left.Substring(1) }
            # Windows Terminal: its own directory sequence, for a new tab in the same folder.
            if ($env:WT_SESSION) { $left = "$([char]27)]9;9;`"$cwd`"$([char]27)\" + $left }
            $left
        }

        # After Enter (a complete command): the prompt shrinks to the marker (the transient prompt), then the line runs.
        if (@TRANSIENT@ -and (Get-Command Set-PSReadLineKeyHandler -ErrorAction Ignore)) {
            Set-PSReadLineKeyHandler -Key Enter -BriefDescription 'ErikTermTransientPrompt' -ScriptBlock {
                try {
                    $parseErrors = $null
                    [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$null, [ref]$null, [ref]$parseErrors, [ref]$null)
                    if ($parseErrors.Count -eq 0 -and $global:__ErikTermPromptTransient) {
                        $global:__ErikTermPromptShowTransient = $true
                        [Microsoft.PowerShell.PSConsoleReadLine]::InvokePrompt()
                    }
                } finally {
                    $global:__ErikTermPromptShowTransient = $false
                    [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
                }
            }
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
