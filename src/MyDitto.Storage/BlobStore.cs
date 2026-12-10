using System.Security.Cryptography;

namespace MyDitto.Storage;

/// <summary>
/// Content-addressed blob files: <c>blobs\&lt;aa&gt;\&lt;sha256&gt;.bin</c> (STO-8, §6.1).
/// </summary>
public sealed class BlobStore
{
    public BlobStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
    }

    public string Root { get; }

    public static string ComputeHash(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static bool IsValidHash(string hash) =>
        hash.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public string PathFor(string hash) => Path.Combine(Root, hash[..2], hash + ".bin");

    /// <summary>Writes the blob crash-safely (temp file, flush, rename) and returns its hash (STO-9).</summary>
    public string Write(byte[] data)
    {
        var hash = ComputeHash(data);
        var path = PathFor(hash);
        var existing = new FileInfo(path);
        if (existing.Exists && existing.Length == data.LongLength)
            return hash;

        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $"{hash}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
        return hash;
    }

    public byte[]? Read(string hash)
    {
        try
        {
            return File.ReadAllBytes(PathFor(hash));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public bool Exists(string hash) => File.Exists(PathFor(hash));

    public void Delete(string hash) => TryDelete(PathFor(hash));

    public IEnumerable<string> EnumerateHashes()
    {
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.bin"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (IsValidHash(name))
                    yield return name;
            }
        }
    }

    /// <summary>Removes temp files left behind by a crash during <see cref="Write"/>.</summary>
    public int DeleteTempFiles()
    {
        int n = 0;
        foreach (var file in Directory.EnumerateFiles(Root, "*.tmp", SearchOption.AllDirectories).ToList())
        {
            if (TryDelete(file)) n++;
        }
        return n;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
