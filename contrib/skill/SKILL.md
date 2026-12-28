---
name: erikterm
description: Let the user follow your work in the erikterm terminal you run in. Run tests, builds, installs, dev servers and other commands that take longer than about ten seconds in a pane next to you, keep a todo list in a pane, ask the user to decide with a web page, and work with splits, tabs and other coding agents. Use it when $ERIKTERM_PANE is set and you are about to run such a command, start a task of several steps, or need the user to review or decide something. Also when the user mentions panes, splits, tabs or erikterm.
---

# erikterm

Only use this inside an erikterm pane, that is when `$ERIKTERM_PANE` is set. When it isn't, stop here and work as usual.

Before your first pane command in a session, read the guide from the installed erikterm. It always matches that version:

```sh
erikterm cli skill
```

It has three things to use without being asked: `run` for commands that take longer than about ten seconds, `todo` for a task
of several steps, and `ask` for questions that need pictures or several answers.

Follow the guide's rules on which panes you may use. If the command fails, tell the user and go on without panes.
