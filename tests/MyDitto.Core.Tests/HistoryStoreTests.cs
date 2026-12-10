using MyDitto.Core;

namespace MyDitto.Core.Tests;

public class HistoryStoreTests
{
    private static ClipItem Item(long id, string text, int minute) => new()
    {
        Id = id,
        Kind = ClipKind.Text,
        PlainText = text,
        Hash = ClipHash.ForText(text),
        LastUsedUtc = new DateTime(2026, 12, 10, 12, minute, 0, DateTimeKind.Utc),
    };

    [Fact]
    public void Load_orders_newest_first()
    {
        var store = new HistoryStore();
        store.Load(new[] { Item(1, "a", 1), Item(2, "b", 3), Item(3, "c", 2) });
        Assert.Equal(new long[] { 2, 3, 1 }, store.Items.Select(i => i.Id));
    }

    [Fact]
    public void Duplicate_content_moves_to_top_instead_of_adding()
    {
        var store = new HistoryStore();
        store.Load(new[] { Item(1, "a", 1), Item(2, "b", 2) });
        var dup = Item(1, "a", 5);
        store.AddOrMoveToTop(dup);
        Assert.Equal(2, store.Count);
        Assert.Equal(1, store.Items[0].Id);
        Assert.Equal(dup.LastUsedUtc, store.Items[0].LastUsedUtc);
    }

    [Fact]
    public void Touch_moves_item_to_top()
    {
        var store = new HistoryStore();
        store.Load(new[] { Item(1, "a", 1), Item(2, "b", 2) });
        store.Touch(1, new DateTime(2026, 12, 10, 13, 0, 0, DateTimeKind.Utc));
        Assert.Equal(1, store.Items[0].Id);
    }

    [Fact]
    public void Trim_evicts_oldest()
    {
        var store = new HistoryStore();
        store.Load(Enumerable.Range(1, 5).Select(i => Item(i, "t" + i, i)));
        var removed = store.Trim(3);
        Assert.Equal(new long[] { 2, 1 }, removed.Select(i => i.Id));
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public void Remove_and_changed_event()
    {
        var store = new HistoryStore();
        store.Load(new[] { Item(1, "a", 1), Item(2, "b", 2) });
        int changes = 0;
        store.Changed += () => changes++;
        store.Remove(new[] { 1L });
        Assert.Single(store.Items);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Preview_shows_two_non_empty_lines()
    {
        var item = Item(1, "\n\n   first line\n\nsecond\tline\nthird", 1);
        Assert.Equal("first line\nsecond line", item.Preview);
    }

    [Fact]
    public void Files_preview_and_label()
    {
        var item = new ClipItem { Kind = ClipKind.Files, PlainText = "C:\\a.txt\nC:\\b.txt\nC:\\c.txt" };
        Assert.Equal("3 files", item.Label);
        Assert.Equal("C:\\a.txt\n… and 2 more", item.Preview);
    }
}
