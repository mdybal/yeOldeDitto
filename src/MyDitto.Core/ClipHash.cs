using System.Security.Cryptography;
using System.Text;

namespace MyDitto.Core;

/// <summary>SHA-256 of the normalized primary content, used for de-duplication (CAP-5).</summary>
public static class ClipHash
{
    public static byte[] ForText(string text)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData("T:"u8);
        h.AppendData(Encoding.UTF8.GetBytes(text));
        return h.GetHashAndReset();
    }

    public static byte[] ForFiles(IEnumerable<string> paths)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData("F:"u8);
        h.AppendData(Encoding.UTF8.GetBytes(string.Join("\n", paths).ToLowerInvariant()));
        return h.GetHashAndReset();
    }

    /// <summary>Hash of decoded BGRA pixels, so the same image copied as PNG or DIB de-duplicates.</summary>
    public static byte[] ForImage(int width, int height, ReadOnlySpan<byte> bgra)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData("I:"u8);
        Span<byte> dims = stackalloc byte[8];
        BitConverter.TryWriteBytes(dims, width);
        BitConverter.TryWriteBytes(dims[4..], height);
        h.AppendData(dims);
        h.AppendData(bgra);
        return h.GetHashAndReset();
    }
}
