using System.Runtime.InteropServices;
using System.Text;

namespace MyDitto.Native;

/// <summary>Everything read from the clipboard in one open/close cycle.</summary>
public sealed class ClipboardSnapshot
{
    /// <summary>All available format names, in enumeration order (original formats come before synthesized ones).</summary>
    public List<string> Formats { get; } = new();

    /// <summary>Data of the formats that were requested.</summary>
    public Dictionary<string, byte[]> Data { get; } = new(StringComparer.Ordinal);

    /// <summary>Requested formats skipped because they exceeded the size limit (CAP-10).</summary>
    public List<string> Oversized { get; } = new();

    /// <summary>True when the content carries a privacy marker (CAP-6).</summary>
    public bool IsPrivate { get; set; }

    public IntPtr Owner { get; set; }
}

/// <summary>Win32 clipboard access with retries (CAP-11).</summary>
public static class ClipboardAccess
{
    public const string UnicodeText = "CF_UNICODETEXT";
    public const string Dib = "CF_DIB";
    public const string DibV5 = "CF_DIBV5";
    public const string Bitmap = "CF_BITMAP";
    public const string HDrop = "CF_HDROP";
    public const string Png = "PNG";
    public const string Html = "HTML Format";
    public const string Rtf = "Rich Text Format";

    private static readonly Dictionary<uint, string> StandardNames = new()
    {
        [1] = "CF_TEXT", [2] = Bitmap, [3] = "CF_METAFILEPICT", [4] = "CF_SYLK", [5] = "CF_DIF",
        [6] = "CF_TIFF", [7] = "CF_OEMTEXT", [8] = Dib, [9] = "CF_PALETTE", [10] = "CF_PENDATA",
        [11] = "CF_RIFF", [12] = "CF_WAVE", [13] = UnicodeText, [14] = "CF_ENHMETAFILE",
        [15] = HDrop, [16] = "CF_LOCALE", [17] = DibV5,
    };

    private static readonly Dictionary<string, uint> NameToId = new(StringComparer.Ordinal);
    private static readonly object NameLock = new();

    public static string GetFormatName(uint id)
    {
        if (StandardNames.TryGetValue(id, out var name))
            return name;
        var sb = new StringBuilder(256);
        int len = Win32.GetClipboardFormatName(id, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : "CF_" + id;
    }

    public static uint GetFormatId(string name)
    {
        foreach (var (id, n) in StandardNames)
        {
            if (n == name) return id;
        }
        lock (NameLock)
        {
            if (!NameToId.TryGetValue(name, out var id))
            {
                id = Win32.RegisterClipboardFormat(name);
                NameToId[name] = id;
            }
            return id;
        }
    }

    /// <summary>Opens the clipboard, retrying with exponential backoff if another process holds it.</summary>
    public static bool TryOpen(IntPtr hwnd, int attempts = 10, int firstDelayMs = 5)
    {
        int delay = firstDelayMs;
        for (int i = 0; i < attempts; i++)
        {
            if (Win32.OpenClipboard(hwnd))
                return true;
            Thread.Sleep(delay);
            delay = Math.Min(delay * 2, 250);
        }
        return false;
    }

    /// <summary>
    /// Reads the clipboard. <paramref name="choose"/> receives all format names and returns the ones to read;
    /// <paramref name="maxBytes"/> gives the size limit for a format. Returns null if the clipboard stayed locked.
    /// </summary>
    public static ClipboardSnapshot? Read(
        Func<IReadOnlyList<string>, IEnumerable<string>> choose,
        Func<string, long> maxBytes)
    {
        if (!TryOpen(IntPtr.Zero))
            return null;
        try
        {
            var snap = new ClipboardSnapshot { Owner = Win32.GetClipboardOwner() };
            var ids = new Dictionary<string, uint>(StringComparer.Ordinal);
            uint f = 0;
            while ((f = Win32.EnumClipboardFormats(f)) != 0)
            {
                var name = GetFormatName(f);
                if (ids.TryAdd(name, f))
                    snap.Formats.Add(name);
            }

            if (ids.ContainsKey("ExcludeClipboardContentFromMonitorProcessing") ||
                ids.ContainsKey("Clipboard Viewer Ignore"))
            {
                snap.IsPrivate = true;
                return snap;
            }
            if (ids.TryGetValue("CanIncludeInClipboardHistory", out var canInclude))
            {
                var flag = ReadGlobal(canInclude, 64);
                // Chromium browsers mark incognito copies with this flag alone; those are captured like any
                // other copy. Their password copies carry ExcludeClipboardContentFromMonitorProcessing instead.
                if (flag is { Length: >= 4 } && BitConverter.ToInt32(flag, 0) == 0 &&
                    !IsChromiumBrowser(snap.Owner))
                {
                    snap.IsPrivate = true;
                    return snap;
                }
            }

            foreach (var name in choose(snap.Formats))
            {
                if (!ids.TryGetValue(name, out var id)) continue;
                var limit = maxBytes(name);
                var data = ReadGlobal(id, limit, out bool oversized);
                if (oversized) snap.Oversized.Add(name);
                else if (data != null) snap.Data[name] = data;
            }
            return snap;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    private static readonly HashSet<string> ChromiumBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "vivaldi", "opera",
    };

    private static bool IsChromiumBrowser(IntPtr owner)
    {
        var name = WindowHelper.GetProcessName(owner);
        return name != null && ChromiumBrowsers.Contains(name);
    }

    private static byte[]? ReadGlobal(uint format, long limit) => ReadGlobal(format, limit, out _);

    private static byte[]? ReadGlobal(uint format, long limit, out bool oversized)
    {
        oversized = false;
        var h = Win32.GetClipboardData(format);
        if (h == IntPtr.Zero) return null;
        long size = (long)Win32.GlobalSize(h).ToUInt64();
        if (size <= 0) return null;
        if (size > limit)
        {
            oversized = true;
            return null;
        }
        var p = Win32.GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var buffer = new byte[size];
            Marshal.Copy(p, buffer, 0, (int)size);
            return buffer;
        }
        finally
        {
            Win32.GlobalUnlock(h);
        }
    }

    /// <summary>
    /// Replaces the clipboard content. Opening with <paramref name="owner"/> makes myDitto the owner,
    /// which is how its own changes are recognized and ignored (CAP-7).
    /// </summary>
    public static bool Write(IntPtr owner, IReadOnlyList<KeyValuePair<string, byte[]>> formats)
    {
        if (!TryOpen(owner, attempts: 8))
            return false;
        try
        {
            if (!Win32.EmptyClipboard())
                return false;
            foreach (var (name, data) in formats)
            {
                var h = Win32.GlobalAlloc(Win32.GMEM_MOVEABLE, (UIntPtr)Math.Max(1, data.Length));
                if (h == IntPtr.Zero) continue;
                var p = Win32.GlobalLock(h);
                if (p == IntPtr.Zero)
                {
                    Win32.GlobalFree(h);
                    continue;
                }
                Marshal.Copy(data, 0, p, data.Length);
                Win32.GlobalUnlock(h);
                if (Win32.SetClipboardData(GetFormatId(name), h) == IntPtr.Zero)
                    Win32.GlobalFree(h); // ownership passes to the system only on success
            }
            return true;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }
}
