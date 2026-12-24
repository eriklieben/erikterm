namespace ErikTerm.App.Session;

/// <summary>
/// The panes and tabs a window closed last, newest first, for Reopen Closed Pane (Windowing/WindowReopen.cs). Kept in
/// memory only and never saved: each entry holds a pane's text, and a window that closes takes its entries with it.
/// </summary>
internal sealed class ClosedItems<T>(int capacity = ClosedItems<T>.DefaultCapacity) where T : class
{
    /// <summary>How many closes a window remembers; an older one is dropped for a newer one.</summary>
    public const int DefaultCapacity = 10;

    private readonly List<T> _items = [];

    public int Count => _items.Count;

    /// <summary>The close that <see cref="Take"/> would bring back: the latest one. Null when there is none.</summary>
    public T? Latest => _items.Count > 0 ? _items[^1] : null;

    public void Remember(T item)
    {
        _items.Add(item);
        if (_items.Count > Math.Max(1, capacity)) _items.RemoveAt(0);
    }

    /// <summary>The latest close, which is then forgotten; null when there is none.</summary>
    public T? Take()
    {
        if (_items.Count == 0) return null;
        var item = _items[^1];
        _items.RemoveAt(_items.Count - 1);
        return item;
    }
}
