---
name: erikterm
description: Work with the panes of the erikterm terminal you run in. Open a split or tab next to you, run a command there, read what it shows, send it text, wait for another coding agent. Use it when $ERIKTERM_PANE is set and the task needs another pane (a dev server, a log, a long test run, a second agent), or when the user mentions panes, splits, tabs or erikterm.
---

# erikterm

Only use this inside an erikterm pane, that is when `$ERIKTERM_PANE` is set. When it isn't, stop here and work as usual.

Before your first pane command in a session, read the guide from the installed erikterm. It always matches that version:

```sh
erikterm cli skill
```

Follow the guide's rules on which panes you may use. If the command fails, tell the user and go on without panes.
