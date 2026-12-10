namespace MyDitto.Core;

/// <summary>
/// In-memory history, newest (most recently used) first. Not thread-safe: use from the UI thread.
/// </summary>
public sealed class HistoryStore
{
    private readonly List<ClipItem> _items = new();

    public event Action? Changed;

    public IReadOnlyList<ClipItem> Items => _items;

    public int Count => _items.Count;

    public void Load(IEnumerable<ClipItem> items)
    {
        _items.Clear();
        _items.AddRange(items);
        _items.Sort(static (a, b) =>
        {
            int c = b.LastUsedUtc.CompareTo(a.LastUsedUtc);
            return c != 0 ? c : b.Id.CompareTo(a.Id);
        });
        Changed?.Invoke();
    }

    public ClipItem? Find(long id) => _items.Find(i => i.Id == id);

    /// <summary>Adds a new item at the top, or moves an item with the same id or hash there (CAP-5).</summary>
    public void AddOrMoveToTop(ClipItem item)
    {
        int idx = _items.FindIndex(i => i.Id == item.Id || i.Hash.AsSpan().SequenceEqual(item.Hash));
        if (idx >= 0)
        {
            var existing = _items[idx];
            _items.RemoveAt(idx);
            if (item.LastUsedUtc > existing.LastUsedUtc)
                existing.LastUsedUtc = item.LastUsedUtc;
            _items.Insert(0, existing);
        }
        else
        {
            _items.Insert(0, item);
        }
        Changed?.Invoke();
    }

    /// <summary>Updates the timestamp and moves the item to the top (CAP-5, PST-4).</summary>
    public bool Touch(long id, DateTime lastUsedUtc)
    {
        int idx = _items.FindIndex(i => i.Id == id);
        if (idx < 0) return false;
        var item = _items[idx];
        item.LastUsedUtc = lastUsedUtc;
        _items.RemoveAt(idx);
        _items.Insert(0, item);
        Changed?.Invoke();
        return true;
    }

    public int Remove(IEnumerable<long> ids)
    {
        var set = ids as ISet<long> ?? new HashSet<long>(ids);
        if (set.Count == 0) return 0;
        int n = _items.RemoveAll(i => set.Contains(i.Id));
        if (n > 0) Changed?.Invoke();
        return n;
    }

    public void Clear()
    {
        _items.Clear();
        Changed?.Invoke();
    }

    /// <summary>Removes the oldest items beyond <paramref name="max"/> and returns them (STO-2).</summary>
    public IReadOnlyList<ClipItem> Trim(int max)
    {
        if (_items.Count <= max) return Array.Empty<ClipItem>();
        var removed = _items.GetRange(max, _items.Count - max);
        _items.RemoveRange(max, _items.Count - max);
        Changed?.Invoke();
        return removed;
    }

    public List<ClipItem> Search(SearchQuery query)
    {
        if (query.IsEmpty)
            return new List<ClipItem>(_items);
        var result = new List<ClipItem>();
        foreach (var item in _items)
        {
            if (query.Matches(item))
                result.Add(item);
        }
        return result;
    }
}
