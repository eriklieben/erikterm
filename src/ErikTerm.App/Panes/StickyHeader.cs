using System.Globalization;
using ErikTerm.App.Rendering;
using ErikTerm.Core;
using ErikTerm.Ui;

namespace ErikTerm.App.Panes;

/// <summary>
/// A pane's sticky command header (sticky_command_header): the command it showed in the last frame and where, for the
/// mouse, and the texts drawn for it. The texts are worked out again only when the command shown changes (another
/// prompt, a status that arrived, a reflow), so drawing it every frame allocates nothing.
/// </summary>
internal sealed class StickyHeader
{
    /// <summary>The prompt line of the command shown in the last frame, or -1 when the header was hidden.</summary>
    public long Prompt { get; private set; } = -1;

    /// <summary>Where it was drawn (window pixels), valid while <see cref="Prompt"/> &gt;= 0.</summary>
    public RectF Bounds { get; private set; }

    /// <summary>The pointer is over it (WindowStickyHeaders).</summary>
    public bool Hovered { get; set; }

    public StickyCommandStatus Status { get; private set; }

    /// <summary>The command line, or "" when it isn't known.</summary>
    public string Command { get; private set; } = "";

    /// <summary>"exit 2" for a failed command, else null.</summary>
    public string? ExitText { get; private set; }

    /// <summary>"1m 12s", or null when not known.</summary>
    public string? Duration { get; private set; }

    // What the texts were worked out from.
    private Row? _row;
    private long _line = -1;
    private int _reflow = -1, _exitCode;
    private StickyCommandStatus _status;

    // The command shortened to the width it was drawn in.
    private string _fitted = "";
    private float _fittedWidth = -1, _fittedPx;

    public void Hide()
    {
        Prompt = -1;
        Hovered = false;
    }

    /// <summary>The header shows the command at <paramref name="prompt"/> in <paramref name="bounds"/> (terminal locked).</summary>
    public void Show(Terminal t, long prompt, RectF bounds)
    {
        Prompt = prompt;
        Bounds = bounds;
        var row = t.GetLine(prompt);
        var status = StickyCommand.StatusOf(t, prompt);
        int exitCode = row?.ExitCode ?? Row.NoExitCode;
        if (prompt == _line && ReferenceEquals(row, _row) && t.ReflowCount == _reflow && exitCode == _exitCode && status == _status) return;
        _line = prompt;
        _row = row;
        _reflow = t.ReflowCount;
        _exitCode = exitCode;
        _status = Status = status;
        Command = t.PromptCommandText(prompt);
        ExitText = status == StickyCommandStatus.Failed ? "exit " + exitCode.ToString(CultureInfo.InvariantCulture) : null;
        Duration = status == StickyCommandStatus.Running ? "running" : StickyCommand.Duration(t.CommandDurationMs(prompt));
        _fittedWidth = -1;
    }

    /// <summary>The command, ellipsized to <paramref name="maxWidth"/> at <paramref name="px"/>; cached until either changes.</summary>
    public string Fitted(DrawList dl, float px, float maxWidth)
    {
#pragma warning disable S1244 // A cache key: the exact last width and size, and any difference means fit again.
        if (maxWidth == _fittedWidth && px == _fittedPx) return _fitted;
#pragma warning restore S1244
        _fittedWidth = maxWidth;
        _fittedPx = px;
        _fitted = maxWidth <= 0 ? "" : dl.Ellipsize(Command, px, maxWidth);
        return _fitted;
    }
}
