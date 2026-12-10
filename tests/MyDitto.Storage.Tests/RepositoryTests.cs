using System.Text;
using MyDitto.Core;
using MyDitto.Storage;

namespace MyDitto.Storage.Tests;

public sealed class RepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "myditto-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();

    private HistoryRepository Open() => new(_dir, _log.Add);

    private static int _clock;

    private static (ClipItem, List<ClipFormatData>) Text(string text)
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc).AddSeconds(Interlocked.Increment(ref _clock));
        var data = Encoding.Unicode.GetBytes(text);
        var item = new ClipItem
        {
            Kind = ClipKind.Text, PlainText = text, Hash = ClipHash.ForText(text),
            CreatedUtc = now, LastUsedUtc = now, SizeBytes = data.Length, SourceApp = "test",
        };
        return (item, new List<ClipFormatData> { new("CF_UNICODETEXT", data) });
    }

    private static string Big(char c, int chars = 40_000) => new(c, chars); // 80 KB as UTF-16

    private int BlobCount() => Directory.EnumerateFiles(Path.Combine(_dir, "blobs"), "*.bin", SearchOption.AllDirectories).Count();

    [Fact]
    public void Small_payloads_stay_inline_and_large_go_to_blob_files()
    {
        using var repo = Open();
        var (small, smallF) = Text("hello");
        var (big, bigF) = Text(Big('x'));
        repo.AddOrTouch(small, smallF);
        Assert.Equal(0, BlobCount());

        repo.AddOrTouch(big, bigF);
        Assert.Equal(1, BlobCount());
        var hash = BlobStore.ComputeHash(bigF[0].Data);
        Assert.True(File.Exists(Path.Combine(_dir, "blobs", hash[..2], hash + ".bin")));

        Assert.Equal(bigF[0].Data, repo.LoadFormats(big.Id).Single().Data);
        Assert.Equal(smallF[0].Data, repo.LoadFormats(small.Id).Single().Data);
    }

    [Fact]
    public void Duplicate_hash_touches_existing_item()
    {
        using var repo = Open();
        var (a, af) = Text("same");
        var first = repo.AddOrTouch(a, af);
        var (b, bf) = Text("same");
        var second = repo.AddOrTouch(b, bf);
        Assert.True(first.Added);
        Assert.False(second.Added);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, repo.Count());
        Assert.Equal(b.LastUsedUtc, repo.LoadAll().Single().LastUsedUtc);
    }

    [Fact]
    public void Shared_blob_is_deleted_only_when_unreferenced()
    {
        using var repo = Open();
        var payload = Encoding.Unicode.GetBytes(Big('y'));
        var (a, _) = Text("item a");
        var (b, _) = Text("item b");
        repo.AddOrTouch(a, new List<ClipFormatData> { new("HTML Format", payload) });
        repo.AddOrTouch(b, new List<ClipFormatData> { new("HTML Format", payload) });
        Assert.Equal(1, BlobCount());

        repo.Delete(new[] { a.Id });
        Assert.Equal(1, BlobCount());
        repo.Delete(new[] { b.Id });
        Assert.Equal(0, BlobCount());
    }

    [Fact]
    public void EnforceLimit_removes_oldest_and_their_blobs()
    {
        using var repo = Open();
        var (oldBig, oldF) = Text(Big('o'));
        repo.AddOrTouch(oldBig, oldF);
        for (int i = 0; i < 3; i++)
        {
            var (it, f) = Text("item " + i);
            repo.AddOrTouch(it, f);
        }
        var removed = repo.EnforceLimit(3);
        Assert.Equal(new[] { oldBig.Id }, removed);
        Assert.Equal(3, repo.Count());
        Assert.Equal(0, BlobCount());
    }

    [Fact]
    public void Clear_removes_rows_and_blobs()
    {
        using var repo = Open();
        var (a, af) = Text(Big('a'));
        var (b, bf) = Text("b");
        repo.AddOrTouch(a, af);
        repo.AddOrTouch(b, bf);
        repo.Clear();
        Assert.Equal(0, repo.Count());
        Assert.Equal(0, BlobCount());
    }

    [Fact]
    public void History_survives_reopen()
    {
        long id;
        using (var repo = Open())
        {
            var (a, af) = Text("persist me");
            a.Thumbnail = new byte[] { 1, 2, 3 };
            id = repo.AddOrTouch(a, af).Id;
        }
        using (var repo = Open())
        {
            var item = repo.LoadAll().Single();
            Assert.Equal(id, item.Id);
            Assert.Equal("persist me", item.PlainText);
            Assert.Equal("test", item.SourceApp);
            Assert.Equal(new byte[] { 1, 2, 3 }, item.Thumbnail);
        }
    }

    [Fact]
    public void Cleanup_removes_orphan_files_temp_files_and_rows_with_missing_blobs()
    {
        using var repo = Open();
        var (keep, keepF) = Text(Big('k'));
        var (broken, brokenF) = Text(Big('b'));
        repo.AddOrTouch(keep, keepF);
        repo.AddOrTouch(broken, brokenF);

        // Simulate a crash before the row was committed: an unreferenced blob and a temp file.
        var orphanHash = repo.Blobs.Write(Encoding.UTF8.GetBytes("orphan"));
        File.WriteAllText(Path.Combine(_dir, "blobs", "ab.tmp"), "partial");
        // Simulate a lost blob file.
        repo.Blobs.Delete(BlobStore.ComputeHash(brokenF[0].Data));

        var removed = new List<long>();
        var result = repo.Cleanup(removed);

        Assert.Equal(1, result.OrphanFiles);
        Assert.Equal(1, result.BrokenRows);
        Assert.Equal(1, result.TempFiles);
        Assert.Equal(new[] { broken.Id }, removed);
        Assert.False(repo.Blobs.Exists(orphanHash));
        Assert.Equal(keep.Id, repo.LoadAll().Single().Id);
        Assert.Equal(1, BlobCount());
        Assert.Contains(_log, l => l.Contains("missing"));
    }

    [Fact]
    public void Corrupt_database_is_backed_up_and_replaced_keeping_blobs()
    {
        string blobHash;
        using (var repo = Open())
        {
            var (a, af) = Text(Big('c'));
            repo.AddOrTouch(a, af);
            blobHash = BlobStore.ComputeHash(af[0].Data);
        }
        foreach (var f in Directory.GetFiles(_dir, "history.db*")) File.Delete(f);
        File.WriteAllBytes(Path.Combine(_dir, "history.db"), Encoding.ASCII.GetBytes(new string('!', 8192)));

        using (var repo = Open())
        {
            Assert.NotNull(repo.CorruptBackupPath);
            Assert.True(File.Exists(repo.CorruptBackupPath));
            Assert.Empty(repo.LoadAll());
            Assert.True(repo.Blobs.Exists(blobHash)); // kept until cleanup
            repo.Cleanup();
            Assert.False(repo.Blobs.Exists(blobHash));

            var (b, bf) = Text("works again");
            repo.AddOrTouch(b, bf);
            Assert.Single(repo.LoadAll());
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
