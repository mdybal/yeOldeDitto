using System;
using System.Collections.Generic;
using System.Windows.Media;
using MyDitto.Core;

namespace MyDitto.App.Services;

/// <summary>Lazily decoded thumbnails with LRU eviction (IMG-4). UI thread only.</summary>
public sealed class ThumbnailCache
{
    private readonly int _capacity;
    private readonly Dictionary<long, LinkedListNode<(long Id, ImageSource Image)>> _map = new();
    private readonly LinkedList<(long Id, ImageSource Image)> _lru = new();

    public ThumbnailCache(int capacity) => _capacity = capacity;

    public ImageSource? Get(ClipItem item)
    {
        if (item.Thumbnail == null) return null;
        if (_map.TryGetValue(item.Id, out var node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Image;
        }
        ImageSource image;
        try
        {
            image = ImageCodec.LoadForDisplay(item.Thumbnail);
        }
        catch (Exception ex)
        {
            Log.Warn($"Thumbnail of item {item.Id} could not be decoded: {ex.Message}");
            return null;
        }
        _map[item.Id] = _lru.AddFirst((item.Id, image));
        while (_lru.Count > _capacity)
        {
            var last = _lru.Last!;
            _lru.RemoveLast();
            _map.Remove(last.Value.Id);
        }
        return image;
    }

    public void Remove(long id)
    {
        if (_map.Remove(id, out var node)) _lru.Remove(node);
    }

    public void Clear()
    {
        _map.Clear();
        _lru.Clear();
    }
}
