# erikterm shell integration for fish — OSC 133 semantic prompts and OSC 7.
#
# fish 4.0+ emits OSC 133 by itself, and fish has always reported its directory (OSC 7) to
# terminals it recognises; this file adds both for older versions. Source it from
# ~/.config/fish/config.fish after your prompt is set up:
#
#   test "$TERM_PROGRAM" = erikterm; and source /path/to/erikterm/contrib/shell/erikterm.fish
#
# The key: erikterm starts the pane's shell with a random key in $ERIKTERM_MARK_KEY. It is sent back with the command
# line (133;C;key=…) and the directory, so erikterm knows they come from this shell and not from something a program
# printed (a file, a remote host). The key is kept in a variable that isn't exported: the programs started here, a
# nested shell or ssh included, don't get it. Without a key the marks are sent without one.
#
# Everything is inside an `if`, with no early exit: the file can also be sourced from a function (the automatic
# integration's fish_prompt handler), and what `exit` does there depends on the fish version.

if status is-interactive
    and not set -q __erikterm_integration
    and begin
        not set -q TMUX; or string match -q -- "$ERIKTERM_SOCKET,*" "$TMUX" # real tmux (not the emulation) does nothing
    end
    set -g __erikterm_integration 1
    if set -q ERIKTERM_MARK_KEY
        set -g __erikterm_key $ERIKTERM_MARK_KEY
        set -e ERIKTERM_MARK_KEY
    end

    function __erikterm_osc7 --on-variable PWD
        set -q __erikterm_remote; and return # over `erikterm ssh`: a folder there is none of erikterm's
        set -l key
        set -q __erikterm_key; and set key ";key=$__erikterm_key"
        printf '\e]7;file://%s%s%s\e\\' $hostname (string escape --style=url -- $PWD) "$key"
    end

    set -l major (string split . -- $version)[1]

    # Output starts; $argv[1] is the command line as typed (sent so erikterm knows it even after a transient prompt),
    # with the key. fish 4.0+ marks the command itself, without the key: there this mark is sent only when there is a
    # key to send, and erikterm takes the two for one.
    if test "$major" -lt 4; or set -q __erikterm_key
        function __erikterm_preexec --on-event fish_preexec
            set -l key
            set -q __erikterm_key; and set key "key=$__erikterm_key;"
            printf '\e]133;C;%scmdline_url=%s\e\\' "$key" (string escape --style=url -- (string sub --length 2048 -- "$argv[1]"))
        end
    end

    if test "$major" -lt 4 # 4.0+: native OSC 133; only the key and the directory are left to report.

        function __erikterm_postexec --on-event fish_postexec
            printf '\e]133;D;%d\e\\' $status
        end

        # Wrap the prompt function (a prompt theme's or fish's own) with A … B. The original runs first thing, before any
        # other command, so it sees the command's $status and $pipestatus untouched; its output is captured as is.
        functions -q fish_prompt; and functions -c fish_prompt __erikterm_original_prompt

        function fish_prompt
            if functions -q __erikterm_original_prompt
                set -l prompt (__erikterm_original_prompt | string collect --no-trim-newlines)
                printf '\e]133;A\e\\\\%s\e]133;B\e\\' "$prompt" # with fewer backslashes printf prints "%s" itself
            else
                printf '\e]133;A\e\\> \e]133;B\e\\'
            end
        end
    end

    __erikterm_osc7
end
