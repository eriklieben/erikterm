using ErikTerm.App.Automations;
using ErikTerm.App.Ui;
using ErikTerm.Ui;

namespace ErikTerm.App.Rendering;

/// <summary>A step where it is drawn, its label wrapped.</summary>
internal sealed record AutomationBox(AutomationStep Step, RectF Rect, IReadOnlyList<string> Lines);

/// <summary>A link: straight parts from the first point to the last, which gets the arrow; its label starts at <paramref name="LabelAt"/>.</summary>
internal sealed record AutomationArrow(IReadOnlyList<(float X, float Y)> Points, string Label, (float X, float Y) LabelAt);

/// <summary>
/// Where an automation's diagram goes in a pane: the steps under each other, what holds a run back to the right of its
/// question, the agent as a frame around its step, and the ends next to each other. Places count from the top left.
/// </summary>
internal sealed record AutomationLayout(IReadOnlyList<AutomationBox> Boxes, IReadOnlyList<AutomationArrow> Arrows, RectF Agent, IReadOnlyList<string> AgentLines, float Height)
{
    private const int MaxLines = 4;

    /// <param name="measure">A text's width.</param>
    /// <param name="line">The height of a line of text.</param>
    public static AutomationLayout Of(AutomationGraph graph, Func<string, float> measure, float line, float width)
    {
        var place = new Placing(graph, measure, line, width);
        foreach (var step in graph.Steps.Where(s => s.Kind is AutomationStepKind.Start or AutomationStepKind.Question or AutomationStepKind.Task)) place.Main(step);
        place.Ends(graph.Steps.Where(s => s.Kind == AutomationStepKind.Action).ToList());
        return place.Done();
    }

    private sealed class Placing
    {
        private readonly AutomationGraph _graph;
        private readonly Func<string, float> _measure;
        private readonly float _line, _gap, _pad, _left, _total, _main, _side;
        private readonly List<AutomationBox> _boxes = [];
        private readonly List<AutomationArrow> _arrows = [];
        private RectF _agent;
        private List<string> _agentLines = [];
        private float _y;

        public Placing(AutomationGraph graph, Func<string, float> measure, float line, float width)
        {
            (_graph, _measure, _line) = (graph, measure, line);
            _gap = MathF.Round(line * 1.6f);
            _pad = MathF.Round(line * 0.5f);
            float ch = measure("0");
            _total = MathF.Round(MathF.Min(width, ch * 64));
            _left = MathF.Round((width - _total) / 2);
            float across = measure("yes") + line * 1.8f;
            bool gated = graph.Steps.Any(s => s.Kind == AutomationStepKind.Held);
            _main = gated ? MathF.Round((_total - across) * 0.62f) : MathF.Min(_total, MathF.Round(ch * 46));
            _side = gated ? _total - _main - MathF.Round(across) : 0;
            if (!gated) _left += MathF.Round((_total - _main) / 2);
        }

        private float Middle => _left + MathF.Round(_main / 2);

        private List<string> Wrapped(string text, float width) => NotificationsPanelDetail.Wrap(text, _measure, MathF.Max(1, width - 2 * _pad), MaxLines);

        private float HeightOf(int lines) => MathF.Round(lines * _line + _line * 0.7f);

        /// <summary>The next step of the column, with the link from the one above it; a question also gets what it holds back.</summary>
        public void Main(AutomationStep step)
        {
            float top = _y;
            if (_boxes.Count > 0) top += _gap;
            float inset = 0;
            if (step.Kind == AutomationStepKind.Task)
            {
                inset = _pad;
                _agentLines = Wrapped(_graph.Agent, _main);
                _agent = new RectF(_left, top, _main, 0);
            }
            var lines = Wrapped(step.Label, _main - 2 * inset);
            float y = inset > 0 ? top + _agentLines.Count * _line + _line * 0.6f : top;
            var box = new AutomationBox(step, new RectF(_left + inset, MathF.Round(y), _main - 2 * inset, HeightOf(lines.Count)), lines);
            _boxes.Add(box);
            _y = box.Rect.Bottom;
            if (inset > 0)
            {
                _agent = _agent with { H = box.Rect.Bottom + inset - top };
                _y = _agent.Bottom;
            }
            if (_graph.Links.FirstOrDefault(l => l.To == step.Id) is { } link)
                _arrows.Add(new AutomationArrow([(Middle, top - _gap), (Middle, top)], link.Label, (Middle + _pad, top - _gap / 2)));
            if (step.Kind == AutomationStepKind.Question) Held(step, box);
        }

        private void Held(AutomationStep question, AutomationBox at)
        {
            if (_graph.Links.FirstOrDefault(l => l.From == question.Id && l.To == question.Id + AutomationDiagram.HeldSuffix) is not { } link) return;
            var step = _graph.Steps.First(s => s.Id == link.To);
            var lines = Wrapped(step.Label, _side);
            float h = HeightOf(lines.Count), middle = MathF.Round(at.Rect.Y + at.Rect.H / 2);
            var rect = new RectF(at.Rect.Right + _total - _main - _side, MathF.Round(middle - h / 2), _side, h);
            float above = _boxes.Count > 1 ? _boxes[^2].Rect.Y : 0;
            if (rect.Y < above) rect = rect with { Y = above };
            _boxes.Add(new AutomationBox(step, rect, lines));
            _y = MathF.Max(_y, rect.Bottom - _gap / 2);
            _arrows.Add(new AutomationArrow([(at.Rect.Right, middle), (rect.X, middle)], link.Label, (at.Rect.Right + _line * 0.5f, middle - _line * 0.6f)));
        }

        public void Ends(List<AutomationStep> ends)
        {
            if (ends.Count == 1)
            {
                Main(ends[0]);
                return;
            }
            // Two next to each other, over the whole width: down from the agent, sideways, and down again.
            float left = _graph.Steps.Any(s => s.Kind == AutomationStepKind.Held) ? _left : MathF.Round(Middle - _total / 2);
            float between = _line, w = MathF.Round((_total - between) / 2), from = _y, turn = MathF.Round(from + _line * 0.7f), top = MathF.Round(turn + _line * 1.7f);
            for (int i = 0; i < ends.Count; i++)
            {
                var lines = Wrapped(ends[i].Label, w);
                var rect = new RectF(left + i * (w + between), top, w, HeightOf(lines.Count));
                _boxes.Add(new AutomationBox(ends[i], rect, lines));
                _y = MathF.Max(_y, rect.Bottom);
                float x = MathF.Round(rect.X + w / 2);
                string label = _graph.Links.First(l => l.To == ends[i].Id).Label;
                _arrows.Add(new AutomationArrow([(Middle, from), (Middle, turn), (x, turn), (x, top)], label, (x + _pad, turn + _line * 0.75f)));
            }
        }

        public AutomationLayout Done() => new(_boxes, _arrows, _agent, _agentLines, _y);
    }
}
