# erikterm automatic shell integration for fish (shell_integration = "auto"). erikterm starts fish with this
# directory's parent on XDG_DATA_DIRS, so fish reads this file as vendor configuration. It puts XDG_DATA_DIRS
# back (fish has its vendor paths by now) and loads the integration at the first prompt, after config.fish,
# as kitty and ghostty do; the name makes it among the first conf.d files read.

if set -q ERIKTERM_ORIG_XDG_DATA_DIRS
    set -gx XDG_DATA_DIRS "$ERIKTERM_ORIG_XDG_DATA_DIRS"
    set -e ERIKTERM_ORIG_XDG_DATA_DIRS
else
    set -e XDG_DATA_DIRS
end

# The key for the marks (see erikterm.fish) leaves the environment here, before config.fish starts a program.
if set -q ERIKTERM_MARK_KEY
    set -g __erikterm_key $ERIKTERM_MARK_KEY
    set -e ERIKTERM_MARK_KEY
end

# `erikterm ssh` puts these scripts in a temporary folder on the remote, for this shell alone, and names it here: what is
# needed is read now and the folder removed, before config.fish can start another program instead.
if set -q ERIKTERM_INJECT_ONCE
    set -g __erikterm_remote 1
    if test "$ERIKTERM_INJECT_ONCE/fish-data/fish/vendor_conf.d" = (status dirname)
        set -g __erikterm_load_text (command cat "$ERIKTERM_INJECT_ONCE/erikterm.fish")
        command rm -rf -- "$ERIKTERM_INJECT_ONCE"
    end
    set -e ERIKTERM_INJECT_ONCE
end

if status is-interactive
    set -g __erikterm_load_script (status dirname)/../../../erikterm.fish
    function __erikterm_deferred_init --on-event fish_prompt
        functions -e __erikterm_deferred_init
        if set -q __erikterm_load_text
            printf '%s\n' $__erikterm_load_text | source
            set -e __erikterm_load_text
        else if test -r "$__erikterm_load_script"
            source "$__erikterm_load_script"
        end
        set -e __erikterm_load_script
    end
end
