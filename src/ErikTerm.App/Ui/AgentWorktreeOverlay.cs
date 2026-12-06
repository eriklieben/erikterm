using ErikTerm.App.Native;
using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// The New Agent Worktree form: prompt, agent, arguments, branch, base, and a preview of exactly what will run. All
/// state and rules are in <see cref="WorktreeForm"/>; this draws it and turns keys and clicks into edits.
/// Enter creates and switches, Ctrl+Enter creates in the background and stays open, Tab cycles the agent, Up/Down
/// move between the fields, Esc cancels. On the Model and Effort rows (shown when the agent offers choices) Tab and
/// Left/Right cycle that row's choice instead. A <c>#123</c> at the start of the prompt is looked up (<see cref="Resolve"/>) a
/// moment after typing stops, when the prompt loses the focus, or on Tab or Enter; a spinner, then a line under the
/// prompt, shows how it went.
/// </summary>
internal sealed class AgentWorktreeOverlay
{
    private const long LookupDebounceMs = 700;

    private static readonly WorktreeField[] Fields = [WorktreeField.Prompt, WorktreeField.Arguments, WorktreeField.Branch, WorktreeField.Base];

    /// <summary>Each of <see cref="Fields"/>' label and the placeholder its empty box shows.</summary>
    private static readonly (string Label, string Placeholder)[] FieldTexts =
    [
        ("Prompt", "What should the agent do? #123: an issue or PR (empty: it just opens)"),
        ("Arguments", "Extra arguments for this launch"),
        ("Branch", "Branch name"),
        ("Base", "Base branch or commit"),
    ];

    /// <summary>The form's rows: inside <see cref="Panel"/>, <see cref="RowH"/> high, the boxes after a <see cref="LabelW"/> label column.</summary>
    private readonly record struct FormRows(RectF Panel, float RowH, float LabelW, float Pad, float Alpha);

    private WorktreeForm? _form;
    private bool _open;
    private Tween _visible = new(0);
    private long _caretResetAt;
    private long _lookupAt;
    private float _animMs = 160;
    private RectF _panel;
    private float _textPx = 16;
    private DrawList? _measure;
    private readonly RectF[] _fieldRects = new RectF[Fields.Length];
    private readonly float[] _fieldScroll = new float[Fields.Length];
    private readonly List<RectF> _agentRects = [];
    /// <summary>The chips of the Model and Effort rows as drawn, with the field and the choice each picks.</summary>
    private readonly List<(RectF Rect, WorktreeField Field, int Choice)> _choiceRects = [];

    /// <summary>Starts the launch the form describes (form, request, in the background, where it opens).</summary>
    public Action<WorktreeForm, WorktreeRequest, bool, WorktreePlacement>? Launch;

    /// <summary>Looks up the prompt's #123 (form, number); the answer goes to <see cref="WorktreeForm.CompleteLookup"/>.</summary>
    public Action<WorktreeForm, int>? Resolve;

    public bool IsOpen => _open;
    public bool IsShowing(WorktreeForm form) => _open && ReferenceEquals(_form, form);
    public bool IsAnimating(long now) => _open || _visible.IsAnimating(now); // the caret blinks while open

    public void Open(WorktreeForm form, Theme th, long now)
    {
        _form = form;
        _animMs = th.AnimationMs;
        _open = true;
        Array.Clear(_fieldScroll);
        _visible.Set(1, now, _animMs);
        _caretResetAt = now;
        _lookupAt = 0;
    }

    /// <summary>Hook from the window's tick: the debounced lookup of a #123 typed in the prompt.</summary>
    public void Tick(long now)
    {
        if (!_open || _lookupAt == 0 || now < _lookupAt || _form is not { } form) return;
        _lookupAt = 0;
        TryResolve(form);
    }

    /// <summary>Starts looking up the prompt's #123, if it has one not tried yet. True: a lookup is running.</summary>
    private bool TryResolve(WorktreeForm form)
    {
        if (form.ReferenceToResolve() is { } number && Resolve is { } resolve)
        {
            form.BeginLookup(number);
            resolve(form, number);
        }
        return form.Resolving;
    }

    private void MoveFocus(WorktreeForm form, int delta, long now)
    {
        if (form.Focus == WorktreeField.Prompt) TryResolve(form);
        form.MoveFocus(delta);
        _caretResetAt = now;
    }

    public void Close(long now)
    {
        if (!_open) return;
        _open = false;
        _visible.Set(0, now, _animMs * 0.75f);
    }

    // ---- Input ------------------------------------------------------------------------------

    public void HandleText(string text, long now)
    {
        if (!_open || _form is not { } form || WorktreeForm.IsChoice(form.Focus)) return;
        form.Field(form.Focus).Insert(text);
        Edited(form, now);
    }

    public void HandleKey(uint key, ushort mod, long now)
    {
        if (!_open || _form is not { } form) return;
        bool ctrl = (mod & (Sdl.KMOD_CTRL | Sdl.KMOD_GUI)) != 0, shift = (mod & Sdl.KMOD_SHIFT) != 0;
        if (WorktreeForm.IsChoice(form.Focus) && ChoiceKey(form, key, shift, now)) return;
        var field = form.Field(form.Focus);
        switch (key)
        {
            case Sdl.K_ESCAPE: Close(now); return;
            case Sdl.K_RETURN or Sdl.K_KP_ENTER: Submit(form, background: ctrl, alternate: (mod & Sdl.KMOD_LALT) != 0, now); return;
            case Sdl.K_TAB: Tab(form, shift, now); return;
            case Sdl.K_UP: MoveFocus(form, -1, now); return;
            case Sdl.K_DOWN: MoveFocus(form, 1, now); return;
            case Sdl.K_LEFT: field.Left(ctrl); _caretResetAt = now; return;
            case Sdl.K_RIGHT: field.Right(ctrl); _caretResetAt = now; return;
            case Sdl.K_HOME: field.Home(); _caretResetAt = now; return;
            case Sdl.K_END: field.End(); _caretResetAt = now; return;
            case Sdl.K_BACKSPACE: field.Backspace(ctrl); Edited(form, now); return;
            case Sdl.K_DELETE: field.Delete(); Edited(form, now); return;
        }
        if (!ctrl) return; // text arrives via HandleText
        switch (key)
        {
            case 'a': field.Home(); _caretResetAt = now; break;
            case 'e': field.End(); _caretResetAt = now; break;
            case 'u': field.Clear(); Edited(form, now); break;
            case 'w': field.Backspace(word: true); Edited(form, now); break;
            case 'v': field.Insert(Sdl.GetClipboardText()); Edited(form, now); break;
        }
    }

    /// <summary>On the Model or Effort row: Tab and Left/Right cycle its choice; other keys act as on any field.</summary>
    private bool ChoiceKey(WorktreeForm form, uint key, bool shift, long now)
    {
        int delta = key switch
        {
            Sdl.K_TAB => shift ? -1 : 1,
            Sdl.K_RIGHT => 1,
            Sdl.K_LEFT => -1,
            _ => 0,
        };
        if (delta == 0) return false;
        form.CycleChoice(form.Focus, delta);
        _caretResetAt = now;
        return true;
    }

    /// <summary>Tab cycles the agent, unless the prompt has a #123 to look up first.</summary>
    private void Tab(WorktreeForm form, bool shift, long now)
    {
        _caretResetAt = now;
        if (form.Focus == WorktreeField.Prompt && form.ReferenceToResolve() is not null) { _lookupAt = 0; TryResolve(form); return; }
        form.CycleAgent(shift ? -1 : 1);
    }

    private void Edited(WorktreeForm form, long now)
    {
        form.Changed(form.Focus);
        _caretResetAt = now;
        if (form.Focus == WorktreeField.Prompt) _lookupAt = now + LookupDebounceMs;
    }

    /// <summary>A #123 not looked up yet is looked up first (Enter again launches); nothing launches while it is.</summary>
    private void Submit(WorktreeForm form, bool background, bool alternate, long now)
    {
        _caretResetAt = now;
        _lookupAt = 0;
        if (TryResolve(form)) return;
        if (form.TrySubmit() is { } request) Launch?.Invoke(form, request, background, form.PlacementFor(alternate));
    }

    public void HandleMouseDown(float x, float y, long now)
    {
        if (!_open || _form is not { } form) return;
        if (!_panel.Contains(x, y)) { Close(now); return; }
        for (int i = 0; i < _agentRects.Count && i < form.Agents.Count; i++)
            if (_agentRects[i].Contains(x, y)) { form.SelectAgent(i); return; }
        foreach (var (rect, choiceField, choice) in _choiceRects)
        {
            if (!rect.Contains(x, y)) continue;
            if (form.Focus == WorktreeField.Prompt) TryResolve(form);
            form.Focus = choiceField;
            form.SelectChoice(choiceField, choice);
            _caretResetAt = now;
            return;
        }
        for (int i = 0; i < Fields.Length; i++)
        {
            if (!_fieldRects[i].Contains(x, y)) continue;
            if (form.Focus == WorktreeField.Prompt && Fields[i] != WorktreeField.Prompt) TryResolve(form);
            form.Focus = Fields[i];
            PlaceCaret(form.Field(Fields[i]), x - _fieldRects[i].X - FieldPad + _fieldScroll[i]);
            _caretResetAt = now;
            return;
        }
    }

    private float FieldPad => _textPx * 0.55f;

    /// <summary>Puts the caret at the character boundary nearest to <paramref name="offset"/> pixels into the text.</summary>
    private void PlaceCaret(TextInput field, float offset)
    {
        if (_measure is not { } dl) return;
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int i = 0; i <= field.Text.Length; i++)
        {
            if (i < field.Text.Length && char.IsLowSurrogate(field.Text[i])) continue;
            float distance = MathF.Abs(dl.Measure(field.Text[..i], _textPx) - offset);
            if (distance >= bestDistance) break;
            (best, bestDistance) = (i, distance);
        }
        field.MoveTo(best);
    }

    // ---- Drawing ----------------------------------------------------------------------------

    /// <summary>Draws the preview and status lines one under the other.</summary>
    private struct InfoPen
    {
        public DrawList Dl;
        public float Left, TextW, Small, LineH, Alpha, Y;

        public void Line(string text, uint color, bool mono = false)
        {
            float b = Widgets.Baseline(Dl, Small, Y, LineH);
            Dl.Text(mono ? text : Dl.Ellipsize(text, Small, TextW), Left, b, Small, color, Alpha);
            Y += LineH;
        }
    }

    public void Draw(DrawList dl, Theme th, RectF window, long now)
    {
        float v = _visible.Value(now);
        if (v <= 0.001f || _form is not { } form) return;
        _measure = dl;

        dl.Rect(window, 0x000000, 0.28f * v);

        float px = th.UiPx, small = px * 0.85f;
        _textPx = px;
        float rowH = MathF.Round(px * 2.4f), headerH = MathF.Round(px * 3.1f), footerH = MathF.Round(px * 2.3f), lineH = MathF.Round(px * 1.45f);
        float width = MathF.Round(Widgets.FitWidth(px * 50, th.S(420), window.W - th.S(48)));
        float pad = th.S(18), labelW = MathF.Round(px * 6.2f);
        float textW = width - 2 * pad;

        var previewLines = WrapPreview(dl, form.Preview, small, textW - dl.Measure("$ ", small));
        string? status = form.Busy ? "Creating the worktree…" : form.Error ?? form.Warning;
        var statusLines = status is null ? null : Wrap(dl, status, small, textW - px * 1.4f, 3);
        int infoLines = 1 + previewLines.Count + (form.Setup is null ? 0 : 1) + (statusLines?.Count ?? 0);
        bool linkLine = form.Resolving || form.LinkNote is not null;
        int choiceRows = (form.IsShown(WorktreeField.Model) ? 1 : 0) + (form.IsShown(WorktreeField.Effort) ? 1 : 0);
        float panelH = headerH + (5 + choiceRows) * rowH + (linkLine ? lineH : 0) + th.S(10) + infoLines * lineH + th.S(10) + footerH;

        float slide = (1 - Ease.OutCubic(v)) * th.S(-14);
        var panel = new RectF(MathF.Round(window.X + (window.W - width) / 2), MathF.Round(window.Y + MathF.Max(th.S(12), window.H * 0.10f) + slide), width, panelH);
        Widgets.FloatingPanel(dl, th, panel, th.S(14), v);
        _panel = panel;

        DrawHeader(dl, th, form, panel, headerH, pad, v);

        // Fields and the agent picker, in reading order.
        float y = panel.Y + headerH + th.S(4);
        var rows = new FormRows(panel, rowH, labelW, pad, v);
        DrawField(dl, th, form, 0, in rows, y, now);
        y += rowH;
        if (linkLine)
        {
            DrawLinkLine(dl, th, form, in rows, y, lineH, now);
            y += lineH;
        }
        DrawAgents(dl, th, form, in rows, y);
        y += rowH;
        _choiceRects.Clear();
        foreach (var choiceField in (ReadOnlySpan<WorktreeField>)[WorktreeField.Model, WorktreeField.Effort])
        {
            if (!form.IsShown(choiceField)) continue;
            DrawChoices(dl, th, form, choiceField, in rows, y);
            y += rowH;
        }
        DrawField(dl, th, form, 1, in rows, y, now);
        y += rowH;
        DrawField(dl, th, form, 2, in rows, y, now);
        y += rowH;
        DrawField(dl, th, form, 3, in rows, y, now);
        y += rowH + th.S(6);

        // What will happen, in full.
        var pen = new InfoPen { Dl = dl, Left = panel.X + pad, TextW = textW, Small = small, LineH = lineH, Alpha = v, Y = y };
        DrawInfo(ref pen, th, form, previewLines, statusLines);

        DrawFooter(dl, th, form, panel, pad, footerH, v);
    }

    private static void DrawHeader(DrawList dl, Theme th, WorktreeForm form, RectF panel, float headerH, float pad, float v)
    {
        float px = th.UiPx, small = px * 0.85f;
        float baseline = Widgets.Baseline(dl, px * 1.1f, panel.Y, headerH);
        float x = panel.X + pad;
        x += dl.Glyph(Icons.Sparkle, x, baseline, px * 1.1f, th.Accent, v) + th.S(10);
        dl.Text("New Agent Worktree", x, baseline, px * 1.1f, th.PanelFg, v);
        string repo = dl.Ellipsize(form.RepoName, small, panel.W * 0.4f);
        dl.Text(repo, panel.Right - pad - dl.Measure(repo, small), baseline, small, th.Muted, v);
        dl.Rect(new RectF(panel.X + th.S(1), panel.Y + headerH - 1, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
    }

    /// <summary>Under the prompt: a spinner while #123 is looked up, then "✓ #123 Title", or quietly why it stays as typed.</summary>
    private static void DrawLinkLine(DrawList dl, Theme th, WorktreeForm form, in FormRows rows, float y, float lineH, long now)
    {
        var (panel, _, labelW, pad, v) = rows;
        float small = th.UiPx * 0.85f, x = panel.X + pad + labelW + th.S(4), width = panel.Right - pad - x;
        float b = Widgets.Baseline(dl, small, y, lineH);
        if (form.Resolving)
        {
            // About the text's cap height (0.8 em across), centred on the caps.
            float outer = small * 0.4f;
            Spinner.DrawEm(dl, th, x + outer, b - small * 0.36f, small, new SpinnerInk(th.Accent, v, now));
            dl.Text("Looking up on GitHub…", x + 2 * outer + th.S(6), b, small, th.Muted, v);
            return;
        }
        if (form.LinkNote is not { } note) return;
        dl.Text(dl.Ellipsize(note, small, width), x, b, small, form.Linked is null ? th.Muted : th.Success, v);
    }

    /// <summary>The busy, error or warning text; its first line has the icon.</summary>
    /// <summary>Under the fields: the directory, the setup command, the command line and the status.</summary>
    private static void DrawInfo(ref InfoPen pen, Theme th, WorktreeForm form, List<string> previewLines, List<string>? statusLines)
    {
        pen.Line(form.Directory.Length > 0 ? "in " + form.Directory : "", th.Muted);
        if (form.Setup is { } setup) pen.Line("setup: " + setup, th.Muted);
        for (int i = 0; i < previewLines.Count; i++)
            pen.Line((i == 0 ? "$ " : "  ") + previewLines[i], th.PanelFg, mono: true);
        if (statusLines is not null) DrawStatus(ref pen, th, form, statusLines);
    }

    private static void DrawStatus(ref InfoPen pen, Theme th, WorktreeForm form, List<string> statusLines)
    {
        bool error = !form.Busy && form.Error is not null;
        uint color = th.Muted;
        if (!form.Busy) color = error ? th.Danger : th.Warning;
        for (int i = 0; i < statusLines.Count; i++)
        {
            float b = Widgets.Baseline(pen.Dl, pen.Small, pen.Y, pen.LineH);
            if (i == 0) pen.Dl.Glyph(error ? Icons.Error : Icons.Warning, pen.Left, b, pen.Small, color, pen.Alpha);
            pen.Dl.Text(statusLines[i], pen.Left + th.UiPx * 1.4f, b, pen.Small, color, pen.Alpha);
            pen.Y += pen.LineH;
        }
    }

    private static void DrawFooter(DrawList dl, Theme th, WorktreeForm form, RectF panel, float pad, float footerH, float v)
    {
        float fy = panel.Bottom - footerH;
        dl.Rect(new RectF(panel.X + th.S(1), fy, panel.W - th.S(2), MathF.Max(1, th.S(1))), th.Border, v);
        float fb = Widgets.Baseline(dl, th.UiPx * 0.82f, fy, footerH);
        var hints = new FooterHints(dl, th, panel.X + pad, fy + footerH / 2, fb, v, th.S(16));
        hints.Add(["↵"], "create");
        hints.Add(["Ctrl", "↵"], "in background");
        hints.Add(["Alt", "↵"], form.Placement == WorktreePlacement.Tab ? "in a split" : "in a tab");
        hints.Add(["Tab"], form.Focus switch
        {
            WorktreeField.Model => "model",
            WorktreeField.Effort => "effort",
            _ => "agent",
        });
        hints.Add(["↑", "↓"], "field");
        hints.Add(["esc"], "cancel");
    }

    private void DrawField(DrawList dl, Theme th, WorktreeForm form, int index, in FormRows rows, float y, long now)
    {
        var (panel, rowH, labelW, pad, v) = rows;
        var (label, placeholder) = FieldTexts[index];
        float px = th.UiPx;
        var kind = Fields[index];
        var field = form.Field(kind);
        bool focused = form.Focus == kind;
        float baseline = Widgets.Baseline(dl, px, y, rowH);
        bool dangerous = kind == WorktreeField.Arguments && WorktreeLauncher.BypassesPermissions(field.Text);
        uint labelRgb = focused ? th.PanelFg : th.Muted;
        if (dangerous) labelRgb = th.Warning;
        dl.Text(label, panel.X + pad, baseline, px * 0.92f, labelRgb, v);

        float inset = th.S(4);
        var box = new RectF(panel.X + pad + labelW, y + inset, panel.W - 2 * pad - labelW, rowH - 2 * inset);
        _fieldRects[index] = box;
        dl.Panel(box, th.S(6), Colors.Mix(th.PanelBg, th.PanelFg, 0.05f), v, focused ? th.Accent : th.Border, v);

        float textPad = FieldPad, inner = box.W - 2 * textPad;
        float caretX = dl.Measure(field.Text[..field.Caret], px);
        ref float scroll = ref _fieldScroll[index];
        if (caretX - scroll > inner) scroll = caretX - inner;
        if (caretX < scroll) scroll = caretX;
        scroll = MathF.Max(0, MathF.Min(scroll, MathF.Max(0, dl.Measure(field.Text, px) - inner)));

        dl.PushClip(box);
        float tx = box.X + textPad - scroll;
        if (field.Text.Length == 0) dl.Text(placeholder, box.X + textPad, baseline, px * 0.92f, th.Muted, v * 0.8f);
        else dl.Text(field.Text, tx, baseline, px, th.PanelFg, v);
        if (focused && _open && (now - _caretResetAt) % 1060 < 600)
        {
            var m = dl.MetricsFor(px);
            dl.Rect(new RectF(tx + caretX, baseline - m.Ascender + th.S(1), MathF.Max(1, th.S(2)), m.Height - th.S(2)), th.Accent, v);
        }
        dl.PopClip();
    }

    private void DrawAgents(DrawList dl, Theme th, WorktreeForm form, in FormRows rows, float y)
    {
        var (panel, rowH, labelW, pad, v) = rows;

        float px = th.UiPx, chipPad = px * 0.7f;
        float baseline = Widgets.Baseline(dl, px, y, rowH);
        dl.Text("Agent", panel.X + pad, baseline, px * 0.92f, th.Muted, v);
        float x = panel.X + pad + labelW, right = panel.Right - pad, inset = th.S(4);
        _agentRects.Clear();
        if (form.Agents.Count == 0) { dl.Text("none found on PATH", x, baseline, px * 0.92f, th.Danger, v); return; }
        for (int i = 0; i < form.Agents.Count; i++)
        {
            string name = form.Agents[i].Name;
            float w = dl.Measure(name, px * 0.92f) + 2 * chipPad;
            if (x + w > right) break; // more agents than room: Tab still reaches them
            var chip = new RectF(x, y + inset, w, rowH - 2 * inset);
            _agentRects.Add(chip);
            bool selected = i == form.AgentIndex;
            if (selected)
            {
                dl.RoundRect(chip, th.S(6), th.Accent, 0.22f * v);
                dl.RoundRect(new RectF(chip.X + th.S(4), chip.Bottom - th.S(3), chip.W - th.S(8), th.S(2)), th.S(1), th.Accent, v);
            }
            dl.Text(name, x + chipPad, baseline, px * 0.92f, selected ? th.PanelFg : th.Muted, v);
            x += w + th.S(6);
        }
    }

    /// <summary>The Model or Effort row: "default" (the agent's own) and each configured choice as chips, the chosen one marked.</summary>
    private void DrawChoices(DrawList dl, Theme th, WorktreeForm form, WorktreeField field, in FormRows rows, float y)
    {
        var (panel, rowH, labelW, pad, v) = rows;
        float px = th.UiPx, chipPad = px * 0.7f;
        bool focused = form.Focus == field;
        float baseline = Widgets.Baseline(dl, px, y, rowH);
        dl.Text(field == WorktreeField.Model ? "Model" : "Effort", panel.X + pad, baseline, px * 0.92f, focused ? th.PanelFg : th.Muted, v);
        float x = panel.X + pad + labelW, right = panel.Right - pad, inset = th.S(4);
        var choices = form.Choices(field);
        string? chosen = form.Choice(field);
        for (int i = 0; i < choices.Count; i++)
        {
            string name = choices[i] ?? "default";
            float w = dl.Measure(name, px * 0.92f) + 2 * chipPad;
            if (x + w > right) break; // more choices than room: Tab and the arrows still reach them
            var chip = new RectF(x, y + inset, w, rowH - 2 * inset);
            _choiceRects.Add((chip, field, i));
            bool selected = choices[i] == chosen;
            if (selected)
            {
                dl.RoundRect(chip, th.S(6), th.Accent, (focused ? 0.32f : 0.18f) * v);
                dl.RoundRect(new RectF(chip.X + th.S(4), chip.Bottom - th.S(3), chip.W - th.S(8), th.S(2)), th.S(1), th.Accent, v);
            }
            dl.Text(name, x + chipPad, baseline, px * 0.92f, selected ? th.PanelFg : th.Muted, v);
            x += w + th.S(6);
        }
    }

    /// <summary>The command in up to three lines. The prompt was shortened in the form, so arguments stay readable.</summary>
    private static List<string> WrapPreview(DrawList dl, string preview, float px, float width) =>
        preview.Length == 0 ? [""] : Wrap(dl, preview, px, width, 3);

    /// <summary>Greedy character wrap to <paramref name="maxLines"/>; what doesn't fit ends in an ellipsis.</summary>
    private static List<string> Wrap(DrawList dl, string text, float px, float width, int maxLines)
    {
        var lines = new List<string>(maxLines);
        int start = 0;
        while (start < text.Length && lines.Count < maxLines)
        {
            if (lines.Count == maxLines - 1)
            {
                lines.Add(dl.Ellipsize(text[start..], px, width));
                break;
            }
            int end = LineEnd(dl, text, start, px, width);
            lines.Add(text[start..end].TrimEnd());
            start = end;
        }
        return lines.Count > 0 ? lines : [""];
    }

    /// <summary>Where the line starting at <paramref name="start"/> ends: after the last space that fits, else at the last character that does.</summary>
    private static int LineEnd(DrawList dl, string text, int start, float px, float width)
    {
        int end = start, lastSpace = -1;
        while (end < text.Length && dl.Measure(text[start..(end + 1)], px) <= width)
        {
            if (text[end] == ' ') lastSpace = end;
            end++;
        }
        if (end < text.Length && lastSpace > start) end = lastSpace + 1;
        if (end == start) end = start + 1; // a glyph wider than the line
        return end;
    }
}
