using System.Diagnostics;
using MyDitto.Core;

namespace MyDitto.Core.Tests;

public class SearchTests
{
    private static readonly DateTime Today = new(2026, 12, 10);

    private static ClipItem Text(string text, string? app = null, DateTime? usedLocal = null) => new()
    {
        Kind = ClipKind.Text,
        PlainText = text,
        SourceApp = app,
        Hash = ClipHash.ForText(text),
        LastUsedUtc = (usedLocal ?? Today.AddHours(12)).ToUniversalTime(),
        SizeBytes = text.Length * 2,
    };

    private static ClipItem Image(int w, int h, string fmt = "PNG", long size = 1000) => new()
    {
        Kind = ClipKind.Image,
        ImgWidth = w,
        ImgHeight = h,
        ImgFormat = fmt,
        SizeBytes = size,
        Hash = ClipHash.ForImage(w, h, new byte[] { 1, 2, 3 }),
        LastUsedUtc = Today.AddHours(12).ToUniversalTime(),
    };

    private static bool M(string query, ClipItem item, ClipKind? kind = null) =>
        SearchQuery.Parse(query, kind, Today).Matches(item);

    [Theory]
    [InlineData("Żółw", "zolw")]
    [InlineData("Łódź", "lodz")]
    [InlineData("Crème BRÛLÉE", "creme brulee")]
    [InlineData("Straße", "strase")]
    public void Fold_removes_case_and_diacritics(string input, string expected)
    {
        Assert.Equal(expected, TextFolding.Fold(input));
        Assert.Equal(input.Length, TextFolding.Fold(input).Length);
    }

    [Fact]
    public void Search_is_case_and_diacritics_insensitive()
    {
        var item = Text("Mały żółw idzie");
        Assert.True(M("zolw", item));
        Assert.True(M("ŻÓŁW", item));
        Assert.True(M("maly", item));
        Assert.False(M("kot", item));
    }

    [Fact]
    public void Words_are_anded_in_any_order()
    {
        var item = Text("the quick brown fox");
        Assert.True(M("fox quick", item));
        Assert.False(M("fox dog", item));
    }

    [Fact]
    public void Quoted_text_is_an_exact_phrase()
    {
        var item = Text("the quick brown fox");
        Assert.True(M("\"quick brown\"", item));
        Assert.False(M("\"brown quick\"", item));
    }

    [Fact]
    public void Type_prefix_and_filter()
    {
        var text = Text("hello");
        var image = Image(1280, 720);
        Assert.True(M("type:image", image));
        Assert.False(M("type:image", text));
        Assert.True(M("type:text hello", text));
        Assert.False(M("", text, ClipKind.Files));
        Assert.True(M("", image, ClipKind.Image));
    }

    [Fact]
    public void Image_label_is_searchable()
    {
        var image = Image(1280, 720);
        Assert.Equal("Image 1280×720", image.Label);
        Assert.True(M("image", image));
        Assert.True(M("1280x720", image));
        Assert.False(M("image", Text("plain")));
    }

    [Fact]
    public void Image_metadata_filters()
    {
        var big = Image(1920, 1080, "DIBV5", 3 * 1024 * 1024);
        var small = Image(300, 200, "PNG", 20_000);
        Assert.True(M("w>800", big));
        Assert.False(M("w>800", small));
        Assert.True(M("h<600", small));
        Assert.True(M("size>1mb", big));
        Assert.False(M("size>1mb", small));
        Assert.True(M("fmt:dib", big));
        Assert.True(M("fmt:png", small));
        Assert.False(M("fmt:png", big));
        Assert.False(M("w>10", Text("no dimensions")));
    }

    [Fact]
    public void App_prefix_matches_source_app()
    {
        var item = Text("x", app: "chrome");
        Assert.True(M("app:chrome", item));
        Assert.True(M("app:Chr", item));
        Assert.False(M("app:code", item));
    }

    [Fact]
    public void Date_filters()
    {
        var todayItem = Text("a", usedLocal: Today.AddHours(9));
        var yesterdayItem = Text("b", usedLocal: Today.AddDays(-1).AddHours(9));
        Assert.True(M("today", todayItem));
        Assert.False(M("today", yesterdayItem));
        Assert.True(M("yesterday", yesterdayItem));
        Assert.True(M("after:2026-12-10", todayItem));
        Assert.False(M("after:2026-12-10", yesterdayItem));
        Assert.True(M("before:2026-12-10", yesterdayItem));
        Assert.True(M("\"today\"", Text("see you today")));
    }

    [Fact]
    public void Unknown_prefixes_are_plain_text()
    {
        var item = Text("open https://example.com now");
        Assert.True(M("https://example.com", item));
    }

    [Fact]
    public void Searching_1000_items_is_fast()
    {
        var store = new HistoryStore();
        var rnd = new Random(1);
        var items = Enumerable.Range(0, 1000).Select(i =>
        {
            var chars = Enumerable.Range(0, 4000).Select(_ => (char)('a' + rnd.Next(26))).ToArray();
            var item = Text(new string(chars));
            item.Id = i;
            _ = item.SearchText;
            return item;
        }).ToList();
        store.Load(items);
        var query = SearchQuery.Parse("zzzzq xyz", null, Today);
        store.Search(query); // warm up
        var sw = Stopwatch.StartNew();
        store.Search(query);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 16, $"search took {sw.ElapsedMilliseconds} ms");
    }
}
