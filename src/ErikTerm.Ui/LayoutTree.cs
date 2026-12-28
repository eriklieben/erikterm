namespace ErikTerm.Ui;

/// <summary>
/// A leaf that can be hidden: it stays in the tree (its place, its splits, the ratios around it) but takes no room
/// while <see cref="LayoutHidden"/> — its sibling fills the split, and no divider shows. Panes parked as pills
/// (erikterm's agent-team teammates) are such leaves.
/// </summary>
public interface ILayoutLeaf
{
    bool LayoutHidden { get; }
    /// <summary>
    /// Hidden, and no part of the tab's arrangement either (a minimized command pane): presets, rotating and resizing
    /// treat the tree as if it weren't there, and so does the size of other hidden panes.
    /// </summary>
    bool LayoutAside => false;
}

/// <summary>
/// Binary split tree of panes. Leaves hold a pane; inner nodes split their rectangle along an axis
/// at a ratio, leaving a <c>gap</c>-pixel divider between the two children.
/// </summary>
public sealed class LayoutTree<T> where T : class
{
    public sealed class Node
    {
        public Node? Parent { get; set; }
        public T? Pane { get; set; }            // leaf when non-null
        public SplitAxis Axis { get; set; }
        public double Ratio { get; set; } = 0.5; // share of the first child
        public Node? First { get; set; }
        public Node? Second { get; set; }
        public bool IsLeaf => Pane is not null;
    }

    /// <summary>A divider between two children of <see cref="Split"/>; <see cref="Bounds"/> is the split's whole area.</summary>
    public readonly record struct Divider(Node Split, RectI Rect, RectI Bounds);

    public Node Root { get; private set; }

    public LayoutTree(T first) => Root = new Node { Pane = first };

    public int Count => LeafList.Count;

    private List<T>? _leafList;

    /// <summary>
    /// The leaves in order, cached until the tree changes (no allocation per call; iterate it with foreach on the
    /// List for a struct enumerator). Changes build a new list, so iterating while splitting/removing is safe.
    /// Don't modify it.
    /// </summary>
    public List<T> LeafList => _leafList ??= [.. Leaves()];

    public bool Contains(T pane) => LeafList.Contains(pane);

    /// <summary>Panes changed places between leaves (<see cref="LayoutMoves"/>): the leaf list is built again.</summary>
    internal void PanesMoved() => _leafList = null;

    /// <summary>Replaces the whole tree (LayoutPresets builds one); parent links are set here.</summary>
    public void SetRoot(Node root)
    {
        root.Parent = null;
        Link(root);
        Root = root;
        _leafList = null;

        static void Link(Node n)
        {
            if (n.IsLeaf) return;
            n.First!.Parent = n;
            n.Second!.Parent = n;
            Link(n.First);
            Link(n.Second);
        }
    }


    public IEnumerable<T> Leaves()
    {
        var stack = new Stack<Node>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.IsLeaf) { yield return n.Pane!; continue; }
            stack.Push(n.Second!);
            stack.Push(n.First!);
        }
    }

    public Node? Find(T pane)
    {
        var stack = new Stack<Node>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.IsLeaf)
            {
                if (ReferenceEquals(n.Pane, pane)) return n;
                continue;
            }
            stack.Push(n.Second!);
            stack.Push(n.First!);
        }
        return null;
    }

    /// <summary>Splits <paramref name="target"/>'s area; the new pane goes right (Horizontal) or below (Vertical), or before it when <paramref name="newFirst"/>.</summary>
    public void Split(T target, T newPane, SplitAxis axis, bool newFirst = false, double ratio = 0.5)
    {
        var leaf = Find(target) ?? throw new ArgumentException("pane is not in this layout", nameof(target));
        _leafList = null;
        var existing = new Node { Pane = leaf.Pane };
        var added = new Node { Pane = newPane };
        leaf.Pane = null;
        leaf.Axis = axis;
        leaf.Ratio = newFirst ? 1 - ratio : ratio;
        leaf.First = newFirst ? added : existing;
        leaf.Second = newFirst ? existing : added;
        existing.Parent = leaf;
        added.Parent = leaf;
    }

    /// <summary>Removes a pane; its sibling takes the space. Returns the pane that should get focus, or null if the layout is now empty.</summary>
    public T? Remove(T pane)
    {
        var leaf = Find(pane) ?? throw new ArgumentException("pane is not in this layout", nameof(pane));
        var parent = leaf.Parent;
        if (parent is null) return null;
        _leafList = null;

        var sibling = ReferenceEquals(parent.First, leaf) ? parent.Second! : parent.First!;
        // Hoist the sibling into the parent's slot.
        parent.Pane = sibling.Pane;
        parent.Axis = sibling.Axis;
        parent.Ratio = sibling.Ratio;
        parent.First = sibling.First;
        parent.Second = sibling.Second;
        if (parent.First is not null) parent.First.Parent = parent;
        if (parent.Second is not null) parent.Second.Parent = parent;

        // Focus the pane nearest to where the removed one was.
        var n = parent;
        bool removedWasFirst = ReferenceEquals(sibling, parent.Second); // sibling was second → removed was first
        while (!n.IsLeaf) n = removedWasFirst ? n.First! : n.Second!;
        return n.Pane;
    }

    /// <summary>
    /// Where a pane sits in its split, kept from before it is removed so <see cref="PutBack"/> can undo the removal:
    /// the split's node (which holds the pane's sibling once the pane is gone), the split's axis and first child's
    /// share, and whether the pane was the first child.
    /// </summary>
    public readonly record struct Slot(Node Node, SplitAxis Axis, double Ratio, bool First);

    /// <summary>The place of <paramref name="pane"/> in its split; null for the tree's only pane or a pane that isn't in it.</summary>
    public Slot? SlotOf(T pane)
    {
        if (Find(pane) is not { Parent: { } parent } leaf) return null;
        return new Slot(parent, parent.Axis, parent.Ratio, ReferenceEquals(parent.First, leaf));
    }

    /// <summary>
    /// Puts <paramref name="pane"/> back where a removed pane was: next to everything that took its place, on the side
    /// and with the share it had. False (and no change) when that place is gone: the panes there closed too.
    /// </summary>
    public bool PutBack(Slot slot, T pane)
    {
        var node = slot.Node;
        if (!Holds(node)) return false;
        _leafList = null;
        var moved = new Node { Pane = node.Pane, Axis = node.Axis, Ratio = node.Ratio, First = node.First, Second = node.Second };
        var added = new Node { Pane = pane };
        node.Pane = null;
        node.Axis = slot.Axis;
        node.Ratio = slot.Ratio;
        node.First = slot.First ? added : moved;
        node.Second = slot.First ? moved : added;
        added.Parent = node;
        moved.Parent = node;
        if (moved.First is not null) moved.First.Parent = moved;
        if (moved.Second is not null) moved.Second.Parent = moved;
        return true;
    }

    /// <summary>Whether <paramref name="node"/> is still part of this tree (a node of a removed pane keeps its stale parent link).</summary>
    private bool Holds(Node node)
    {
        var n = node;
        while (n.Parent is { } parent)
        {
            if (!ReferenceEquals(parent.First, n) && !ReferenceEquals(parent.Second, n)) return false;
            n = parent;
        }
        return ReferenceEquals(n, Root) && (node.IsLeaf || (node.First is not null && node.Second is not null));
    }

    /// <summary>
    /// The rectangles of the shown panes (hidden leaves take no room: see <see cref="ILayoutLeaf"/>), or with
    /// <paramref name="includeHidden"/> of every pane as if none were hidden — where a hidden pane would be
    /// (but not of those set aside).
    /// </summary>
    public void Layout(RectI bounds, int gap, List<(T Pane, RectI Rect)> panes, List<Divider>? dividers = null, bool includeHidden = false) =>
        Layout(bounds, gap, panes, includeHidden ? s_notAside : s_shown, dividers);

    /// <summary>The rectangles as they would be if exactly the panes <paramref name="shown"/> says took room.</summary>
    public void Layout(RectI bounds, int gap, List<(T Pane, RectI Rect)> panes, Func<T, bool> shown, List<Divider>? dividers = null)
    {
        panes.Clear();
        dividers?.Clear();
        Walk(Root, bounds, new Walked(gap, panes, dividers, shown));
    }

    private static readonly Func<T, bool> s_shown = p => !IsHidden(p), s_notAside = p => !IsAside(p);

    private readonly record struct Walked(int Gap, List<(T Pane, RectI Rect)> Panes, List<Divider>? Dividers, Func<T, bool> Shown);

    private static void Walk(Node n, RectI r, in Walked into)
    {
        if (n.IsLeaf)
        {
            if (into.Shown(n.Pane!)) into.Panes.Add((n.Pane!, r));
            return;
        }
        bool first = Any(n.First!, into.Shown), second = Any(n.Second!, into.Shown);
        if (!first || !second)
        {
            if (first) Walk(n.First!, r, into);
            else if (second) Walk(n.Second!, r, into);
            return;
        }
        var (a, d, b) = SplitRect(r, n.Axis, n.Ratio, into.Gap);
        into.Dividers?.Add(new Divider(n, d, r));
        Walk(n.First!, a, into);
        Walk(n.Second!, b, into);
    }

    private static bool Any(Node n, Func<T, bool> pane) => n.IsLeaf ? pane(n.Pane!) : Any(n.First!, pane) || Any(n.Second!, pane);

    private static bool IsAside(T pane) => pane is ILayoutLeaf { LayoutAside: true };

    /// <summary>Whether every leaf of the subtree is set aside (<see cref="ILayoutLeaf.LayoutAside"/>).</summary>
    public static bool Aside(Node n) => !Any(n, s_notAside);

    /// <summary>
    /// Runs <paramref name="arrange"/> on the tree without the panes that are set aside, then puts each back beside the
    /// pane it was next to, on the same side and with the same share.
    /// </summary>
    public void Arrange(Action arrange)
    {
        var aside = LeafList.Where(IsAside).ToList();
        if (aside.Count == 0 || aside.Count == LeafList.Count)
        {
            arrange();
            return;
        }
        var places = aside.ConvertAll(TakeAside);
        try { arrange(); }
        finally
        {
            for (int i = places.Count - 1; i >= 0; i--)
            {
                var (pane, beside, slot) = places[i];
                Split(beside, pane, slot.Axis, slot.First, slot.Ratio);
            }
        }
    }

    private (T Pane, T Beside, Slot Slot) TakeAside(T pane)
    {
        var slot = SlotOf(pane)!.Value;
        var node = Find(pane)!;
        T? beside;
        do
        {
            var parent = node.Parent!; // some pane isn't aside, so one is found before the root's parent
            beside = FirstNotAside(ReferenceEquals(parent.First, node) ? parent.Second! : parent.First!);
            node = parent;
        }
        while (beside is null);
        Remove(pane);
        return (pane, beside, slot);
    }

    private static T? FirstNotAside(Node n)
    {
        if (!n.IsLeaf) return FirstNotAside(n.First!) ?? FirstNotAside(n.Second!);
        return IsAside(n.Pane!) ? null : n.Pane;
    }

    private static bool IsHidden(T pane) => pane is ILayoutLeaf { LayoutHidden: true };

    /// <summary>Whether any leaf of the subtree is shown (takes room).</summary>
    public static bool Shows(Node n) => Any(n, s_shown);

    /// <summary>The smallest subtree holding all of <paramref name="panes"/> (null when one isn't in the tree).</summary>
    public Node? CommonAncestor(IReadOnlyList<T> panes)
    {
        Node? common = null;
        foreach (var p in panes)
        {
            var n = Find(p);
            if (n is null) return null;
            if (common is null) { common = n; continue; }
            while (!IsWithin(n, common)) common = common.Parent!;
        }
        return common;

        static bool IsWithin(Node n, Node ancestor)
        {
            for (var x = n; x is not null; x = x.Parent) if (ReferenceEquals(x, ancestor)) return true;
            return false;
        }
    }

    /// <summary>Puts <paramref name="replacement"/> where <paramref name="node"/> was (LayoutPresets on part of the tree).</summary>
    public void Replace(Node node, Node replacement)
    {
        if (node.Parent is not { } parent) { SetRoot(replacement); return; }
        if (ReferenceEquals(parent.First, node)) parent.First = replacement; else parent.Second = replacement;
        SetRoot(Root); // relinks parents
    }

    public static (RectI First, RectI Divider, RectI Second) SplitRect(RectI r, SplitAxis axis, double ratio, int gap)
    {
        if (axis == SplitAxis.Horizontal)
        {
            int avail = Math.Max(0, r.W - gap);
            int w1 = (int)Math.Round(avail * Math.Clamp(ratio, 0, 1));
            return (r with { W = w1 }, r with { X = r.X + w1, W = gap }, r with { X = r.X + w1 + gap, W = avail - w1 });
        }
        else
        {
            int avail = Math.Max(0, r.H - gap);
            int h1 = (int)Math.Round(avail * Math.Clamp(ratio, 0, 1));
            return (r with { H = h1 }, r with { Y = r.Y + h1, H = gap }, r with { Y = r.Y + h1 + gap, H = avail - h1 });
        }
    }

    /// <summary>The pane adjacent to <paramref name="from"/> in a direction: overlapping on the other axis, nearest edge, most overlap.</summary>
    public T? Neighbor(T from, Direction dir, RectI bounds, int gap)
    {
        var panes = new List<(T Pane, RectI Rect)>();
        Layout(bounds, gap, panes);
        var src = panes.FirstOrDefault(p => ReferenceEquals(p.Pane, from));
        if (src.Pane is null) return null;
        var s = src.Rect;

        T? best = null;
        int bestDistance = int.MaxValue, bestOverlap = 0;
        foreach (var (pane, r) in panes)
        {
            if (ReferenceEquals(pane, from)) continue;
            int distance, overlap;
            switch (dir)
            {
                case Direction.Left: distance = s.X - r.Right; overlap = Overlap(s.Y, s.Bottom, r.Y, r.Bottom); break;
                case Direction.Right: distance = r.X - s.Right; overlap = Overlap(s.Y, s.Bottom, r.Y, r.Bottom); break;
                case Direction.Up: distance = s.Y - r.Bottom; overlap = Overlap(s.X, s.Right, r.X, r.Right); break;
                default: distance = r.Y - s.Bottom; overlap = Overlap(s.X, s.Right, r.X, r.Right); break;
            }
            if (distance < 0 || overlap <= 0) continue;
            if (distance < bestDistance || (distance == bestDistance && overlap > bestOverlap))
            {
                best = pane;
                bestDistance = distance;
                bestOverlap = overlap;
            }
        }
        return best;
    }

    private static int Overlap(int a0, int a1, int b0, int b1) => Math.Min(a1, b1) - Math.Max(a0, b0);

    /// <summary>
    /// Moves the nearest divider on <paramref name="pane"/>'s side in <paramref name="dir"/> by
    /// <paramref name="pixels"/> (wezterm's AdjustPaneSize). Returns false when there is no such divider.
    /// </summary>
    public bool Adjust(T pane, Direction dir, int pixels, RectI bounds, int gap, int minSize)
    {
        var axis = dir is Direction.Left or Direction.Right ? SplitAxis.Horizontal : SplitAxis.Vertical;
        var target = DividerToAdjust(Find(pane), axis, dir);
        if (target is null) return false;

        var area = BoundsOf(target, bounds, gap);
        int size = (axis == SplitAxis.Horizontal ? area.W : area.H) - gap;
        if (size <= 0) return false;
        int delta = dir is Direction.Right or Direction.Down ? pixels : -pixels;
        SetDivider(target, (int)Math.Round(target.Ratio * size) + delta, size, minSize);
        return true;
    }

    /// <summary>The divider on the side being pushed toward; failing that, any divider on this axis that's on screen.</summary>
    private static Node? DividerToAdjust(Node? node, SplitAxis axis, Direction dir)
    {
        Node? target = null;
        for (var n = node; n?.Parent is { } p; n = p)
        {
            if (p.Axis != axis) continue;
            bool isFirst = ReferenceEquals(p.First, n);
            if (!Shows(isFirst ? p.Second! : p.First!)) continue; // a divider that isn't on screen
            bool sideMatches = dir is Direction.Right or Direction.Down ? isFirst : !isFirst;
            target ??= p;
            if (sideMatches) return p;
        }
        return target;
    }

    /// <summary>Places a split's divider at <paramref name="offset"/> pixels into its area, keeping both sides ≥ minSize.</summary>
    public static void SetDivider(Node split, int offset, int size, int minSize)
    {
        int lo = Math.Min(minSize, size / 2), hi = Math.Max(size - minSize, size / 2);
        split.Ratio = Math.Clamp(offset, lo, hi) / (double)size;
    }

    public RectI BoundsOf(Node target, RectI bounds, int gap)
    {
        var path = new Stack<Node>();
        for (var n = target; n.Parent is { } p; n = p) path.Push(n);
        var r = bounds;
        var cur = Root;
        while (path.Count > 0)
        {
            var next = path.Pop();
            var other = ReferenceEquals(cur.First, next) ? cur.Second! : cur.First!;
            if (Shows(other)) // a hidden sibling takes no room (see Layout)
            {
                var (a, _, b) = SplitRect(r, cur.Axis, cur.Ratio, gap);
                r = ReferenceEquals(cur.First, next) ? a : b;
            }
            cur = next;
        }
        return r;
    }
}
