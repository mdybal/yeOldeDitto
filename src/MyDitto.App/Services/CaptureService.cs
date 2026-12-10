using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using MyDitto.Core;
using MyDitto.Native;
using MyDitto.Storage;

namespace MyDitto.App.Services;

/// <summary>
/// Reads the clipboard on a background thread after each WM_CLIPBOARDUPDATE, normalizes the content
/// into a <see cref="ClipItem"/> and hands it to storage (CAP-1…CAP-11).
/// </summary>
public sealed class CaptureService : IDisposable
{
    private readonly SerialWorker _worker = new("capture", sta: true);
    private readonly AppHost _host;
    private int _pending;

    public CaptureService(AppHost host) => _host = host;

    public bool Paused { get; set; }

    /// <summary>Called on the UI thread for every clipboard change.</summary>
    public void OnClipboardUpdate()
    {
        if (Paused) return;
        // CAP-7: ignore changes made by myDitto itself (it opens the clipboard with its own window).
        var owner = Win32.GetClipboardOwner();
        if (owner != IntPtr.Zero && owner == _host.MessageHandle) return;

        var foreground = Win32.GetForegroundWindow();
        // One capture running plus one queued is enough: the queued one reads the latest content.
        if (Interlocked.Increment(ref _pending) > 2)
        {
            Interlocked.Decrement(ref _pending);
            return;
        }
        _worker.Post(() =>
        {
            try
            {
                Capture(foreground);
            }
            catch (Exception ex)
            {
                Log.Error("Clipboard capture failed; item skipped", ex); // REL-1
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        });
    }

    private void Capture(IntPtr foreground)
    {
        var settings = _host.Settings;
        long maxText = settings.MaxTextMB * 1024L * 1024L;
        long maxImage = settings.MaxImageMB * 1024L * 1024L;

        var snap = ClipboardAccess.Read(ChooseFormats, name => name switch
        {
            ClipboardAccess.Png or ClipboardAccess.Dib or ClipboardAccess.DibV5 => maxImage,
            ClipboardAccess.HDrop => 16L * 1024 * 1024,
            _ => maxText,
        });
        if (snap == null)
        {
            Log.Warn("Clipboard stayed locked by another process; change skipped.");
            return;
        }
        if (snap.IsPrivate) return; // CAP-6
        if (snap.Owner == _host.MessageHandle) return;

        var (app, title) = GetSource(snap.Owner, foreground);
        if (settings.IsExcluded(app)) return; // CAP-9

        var now = DateTime.UtcNow;
        var item = new ClipItem { CreatedUtc = now, LastUsedUtc = now, SourceApp = app, SourceTitle = title };
        var formats = new List<ClipFormatData>();

        if (snap.Data.TryGetValue(ClipboardAccess.HDrop, out var hdrop))
        {
            var paths = DropFiles.Parse(hdrop);
            if (paths.Count == 0) return;
            item.Kind = ClipKind.Files;
            item.PlainText = string.Join("\n", paths);
            item.Hash = ClipHash.ForFiles(paths);
            item.SizeBytes = hdrop.Length;
            formats.Add(new ClipFormatData(ClipboardAccess.HDrop, hdrop));
        }
        else if (snap.Data.TryGetValue(ClipboardAccess.UnicodeText, out var textBytes))
        {
            var text = DecodeUnicode(textBytes);
            if (text.Length == 0) return;
            var trimmed = TrimUnicode(textBytes);
            item.Kind = ClipKind.Text;
            item.PlainText = text.Length > ClipItem.PlainTextLimit ? text[..ClipItem.PlainTextLimit] : text;
            item.Hash = ClipHash.ForText(text);
            item.SizeBytes = trimmed.Length;
            formats.Add(new ClipFormatData(ClipboardAccess.UnicodeText, trimmed));
            foreach (var rich in new[] { ClipboardAccess.Html, ClipboardAccess.Rtf })
            {
                if (snap.Data.TryGetValue(rich, out var richBytes))
                    formats.Add(new ClipFormatData(rich, TrimAnsi(richBytes)));
            }
        }
        else if (TryCaptureImage(snap, item, formats))
        {
            // done
        }
        else
        {
            if (snap.Oversized.Count > 0)
                Log.Info($"Skipped clipboard content over the size limit ({string.Join(", ", snap.Oversized)}).");
            return; // CAP-10 or nothing we capture
        }

        _host.Store(item, formats);
    }

    /// <summary>Picks the formats to read: files, else text (+ rich formats), else one image format.</summary>
    private static IEnumerable<string> ChooseFormats(IReadOnlyList<string> available)
    {
        if (available.Contains(ClipboardAccess.HDrop))
            return new[] { ClipboardAccess.HDrop };
        if (available.Contains(ClipboardAccess.UnicodeText))
            return new[] { ClipboardAccess.UnicodeText, ClipboardAccess.Html, ClipboardAccess.Rtf };
        if (available.Contains(ClipboardAccess.Png))
            return new[] { ClipboardAccess.Png };
        if (available.Contains(ClipboardAccess.DibV5))
            return new[] { ClipboardAccess.DibV5 };
        if (available.Contains(ClipboardAccess.Dib) || available.Contains(ClipboardAccess.Bitmap))
            return new[] { ClipboardAccess.Dib };
        return Array.Empty<string>();
    }

    private static bool TryCaptureImage(ClipboardSnapshot snap, ClipItem item, List<ClipFormatData> formats)
    {
        BitmapSource bitmap;
        byte[] png;
        string sourceFormat;
        if (snap.Data.TryGetValue(ClipboardAccess.Png, out var pngData))
        {
            bitmap = ImageCodec.DecodePng(pngData);
            png = pngData;
            sourceFormat = "PNG";
        }
        else
        {
            var dib = snap.Data.TryGetValue(ClipboardAccess.DibV5, out var v5) ? v5
                : snap.Data.TryGetValue(ClipboardAccess.Dib, out var d) ? d : null;
            if (dib == null) return false;
            bitmap = ImageCodec.DecodeDib(dib);
            png = ImageCodec.EncodePng(bitmap);
            // The first image format in enumeration order is the one the source app put there (IMG-2).
            var first = snap.Formats.FirstOrDefault(f => f is ClipboardAccess.DibV5 or ClipboardAccess.Dib or ClipboardAccess.Bitmap);
            sourceFormat = first switch
            {
                ClipboardAccess.DibV5 => "DIBV5",
                ClipboardAccess.Bitmap => "BITMAP",
                _ => "DIB",
            };
        }

        var pixels = ImageCodec.GetPixels(bitmap, out _);
        item.Kind = ClipKind.Image;
        item.ImgWidth = bitmap.PixelWidth;
        item.ImgHeight = bitmap.PixelHeight;
        item.ImgFormat = sourceFormat;
        item.Hash = ClipHash.ForImage(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
        item.Thumbnail = ImageCodec.MakeThumbnail(bitmap);
        item.SizeBytes = png.Length;
        formats.Add(new ClipFormatData(ClipboardAccess.Png, png));
        return true;
    }

    private (string? App, string? Title) GetSource(IntPtr owner, IntPtr foreground)
    {
        // CAP-4: the clipboard owner identifies the app; its windows are often hidden, so the title
        // comes from the owner's top-level window, or from the foreground window of the same process.
        var window = owner != IntPtr.Zero ? owner : foreground;
        var app = WindowHelper.GetProcessName(window);
        var title = WindowHelper.GetTitle(WindowHelper.GetRootOwner(window));
        if (string.IsNullOrEmpty(title) && foreground != IntPtr.Zero &&
            (owner == IntPtr.Zero || WindowHelper.GetProcessId(foreground) == WindowHelper.GetProcessId(owner)))
        {
            title = WindowHelper.GetTitle(foreground);
        }
        if (app == null && owner != IntPtr.Zero)
            app = WindowHelper.GetProcessName(foreground);
        return (app, string.IsNullOrEmpty(title) ? null : title);
    }

    private static int UnicodeLength(byte[] data)
    {
        for (int i = 0; i + 1 < data.Length; i += 2)
        {
            if (data[i] == 0 && data[i + 1] == 0) return i;
        }
        return data.Length & ~1;
    }

    private static string DecodeUnicode(byte[] data) => Encoding.Unicode.GetString(data, 0, UnicodeLength(data));

    private static byte[] TrimUnicode(byte[] data) => data.AsSpan(0, UnicodeLength(data)).ToArray();

    private static byte[] TrimAnsi(byte[] data)
    {
        int n = Array.IndexOf(data, (byte)0);
        return n < 0 ? data : data.AsSpan(0, n).ToArray();
    }

    public void Dispose() => _worker.Dispose();
}
