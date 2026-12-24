using ErikTerm.App.Panes;
using ErikTerm.App.Security;
using ErikTerm.App.Ui;

namespace ErikTerm.App.WindowFeatures;

/// <summary>
/// Pastes from the clipboard and the primary selection (the paste keys, the menu, middle click). Several lines into
/// a pane that isn't in bracketed-paste mode are held until the user answers the info bar: "Paste 3 lines into sh?
/// Every line break is sent as Enter. First line: …" with <b>Paste</b> and <b>Cancel</b> (✕ = Cancel); see
/// <see cref="PastePrompt"/> for when and why. Everything else goes straight on to the window's paste
/// (<see cref="IPaneInput.PasteText"/>), which cleans it. One question per pane; it goes away with its pane.
/// </summary>
internal sealed class WindowPasteConfirm(IFeatureWindow window, IPaneInput input, InfoBar infoBar, Lock gate)
{
    /// <summary>The text waiting for an answer, by pane id.</summary>
    private readonly Dictionary<int, string> _waiting = [];
    private readonly List<int> _gone = [];

    private static long Now => Environment.TickCount64;

    /// <summary>
    /// Pastes <paramref name="text"/> into <paramref name="pane"/>, asking first when it should.
    /// <paramref name="copies"/>: the panes that get a copy through broadcast input; one of them without bracketed
    /// paste is reason enough to ask.
    /// </summary>
    public void Paste(Pane pane, string text, IReadOnlyList<Pane> copies)
    {
        if (text.Length == 0) return;
        bool allBracketed;
        lock (gate)
        {
            allBracketed = pane.Term.BracketedPaste;
            for (int i = 0; i < copies.Count; i++) allBracketed &= copies[i].Term.BracketedPaste;
        }
        if (!PastePrompt.Asks(text, allBracketed, window.Settings.PasteConfirmMultiline))
        {
            input.PasteText(pane, text, broadcast: true);
            return;
        }
        int id = pane.Id;
        _waiting[id] = text;
        var (title, detail) = PastePrompt.Texts(pane.Label, copies.Count, text);
        infoBar.Show(new InfoBarMessage
        {
            Key = PastePrompt.Key(id),
            Priority = PastePrompt.Priority,
            Tone = InfoBarTone.Warning,
            Icon = Icons.Paste,
            Text = title,
            Detail = detail,
            Buttons =
            [
                new InfoBarButton(PastePrompt.Answers[0], () => Answer(id, paste: true), primary: true),
                new InfoBarButton(PastePrompt.Answers[1], () => Answer(id, paste: false)),
            ],
            Dismissed = () => Answer(id, paste: false),
        }, window.Theme, Now);
        window.Redraw();
    }

    private void Answer(int paneId, bool paste)
    {
        infoBar.Remove(PastePrompt.Key(paneId), Now);
        window.Redraw();
        if (!_waiting.Remove(paneId, out string? text) || !paste) return;
        if (window.FindPane(paneId) is { } pane) input.PasteText(pane, text, broadcast: true);
    }

    /// <summary>Tick hook: a question about a pane that is gone goes with it.</summary>
    public void Tick(long now)
    {
        if (_waiting.Count == 0) return;
        _gone.AddRange(_waiting.Keys.Where(id => window.FindPane(id) is null));
        if (_gone.Count == 0) return;
        foreach (int id in _gone)
        {
            _waiting.Remove(id);
            infoBar.Remove(PastePrompt.Key(id), now);
        }
        _gone.Clear();
        window.Redraw();
    }
}
