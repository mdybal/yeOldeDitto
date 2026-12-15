using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MyDitto.Core;
using MyDitto.Native;
using MyDitto.Storage;

namespace MyDitto.App.Services;

public enum PasteAction
{
    Paste,
    PlainText,
    CopyOnly,
}

/// <summary>Puts an item on the clipboard and pastes it into the previous window (PST-1…PST-5).</summary>
public sealed class PasteService
{
    private const long SlowPasteMs = 250;
    private readonly AppHost _host;
    private long _prefetchId = -1;
    private Task<List<ClipFormatData>?>? _prefetch;
    private int _prefetchVersion;

    public PasteService(AppHost host) => _host = host;

    /// <summary>
    /// Starts loading the item's stored formats in the background while it is selected, so pasting it
    /// doesn't wait for the disk (or for pages Windows evicted while the app was idle). UI thread only.
    /// </summary>
    public void Prefetch(ClipItem? item)
    {
        if (item == null)
        {
            ClearPrefetch();
            return;
        }
        if (_prefetchId == item.Id && _prefetch != null) return;
        int version = ++_prefetchVersion;
        long id = item.Id;
        _prefetchId = id;
        // Requests superseded before the worker reaches them are skipped (fast scrolling).
        _prefetch = _host.StorageWorker.Run(() =>
            Volatile.Read(ref _prefetchVersion) == version ? _host.Repository.LoadFormats(id) : null);
    }

    /// <summary>Hands over the prefetch for <paramref name="item"/>, if there is one, and forgets it.</summary>
    public Task<List<ClipFormatData>?>? TakePrefetch(ClipItem item)
    {
        var task = _prefetchId == item.Id ? _prefetch : null;
        ClearPrefetch();
        return task;
    }

    public void ClearPrefetch()
    {
        _prefetchVersion++;
        _prefetchId = -1;
        _prefetch = null;
    }

    public async Task PasteAsync(ClipItem item, PasteAction action, IntPtr target,
        Task<List<ClipFormatData>?>? prefetched = null)
    {
        bool plain = action == PasteAction.PlainText;
        var sw = Stopwatch.StartNew();
        long loadMs, buildMs = 0, clipboardMs = 0, focusMs = 0;
        List<KeyValuePair<string, byte[]>> data;
        try
        {
            var formats = prefetched != null ? await prefetched : null;
            formats ??= await _host.StorageWorker.Run(() => _host.Repository.LoadFormats(item.Id));
            loadMs = sw.ElapsedMilliseconds;
            // Only images need real work (decode + DIB conversion); text and files are built in place.
            data = item.Kind == ClipKind.Image
                ? await _host.ImageWorker.Run(() => BuildClipboardData(item, formats, plain))
                : BuildClipboardData(item, formats, plain);
            buildMs = sw.ElapsedMilliseconds - loadMs;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not load item {item.Id}", ex);
            _host.Tray?.Notify("myDitto", "This item could not be loaded.");
            return;
        }
        if (data.Count == 0)
        {
            _host.Tray?.Notify("myDitto", "This item has no data left to paste.");
            return;
        }
        try
        {
            long start = sw.ElapsedMilliseconds;
            if (!ClipboardAccess.Write(_host.MessageHandle, data))
            {
                Log.Warn("Could not open the clipboard to paste.");
                _host.Tray?.Notify("myDitto", "The clipboard is busy. Try again.");
                return;
            }
            clipboardMs = sw.ElapsedMilliseconds - start;
            _host.MarkUsed(item); // PST-4

            if (action == PasteAction.CopyOnly || target == IntPtr.Zero || !Win32.IsWindow(target))
                return;

            start = sw.ElapsedMilliseconds;
            WindowHelper.ForceForeground(target);
            var pid = WindowHelper.GetProcessId(target);
            if (WindowHelper.IsProcessElevated(pid) && !_host.IsElevated)
            {
                // PST-5: UIPI blocks SendInput into elevated windows; the item is on the clipboard anyway.
                _host.Tray?.Notify("Paste with Ctrl+V",
                    "That window runs as administrator, so myDitto can't paste into it. The item is on the clipboard.");
                return;
            }
            focusMs = sw.ElapsedMilliseconds - start;
            await Task.Delay(15); // let the target process the focus change first
            if (!KeyboardInput.SendPaste())
                Log.Warn("SendInput did not send all keystrokes.");
        }
        finally
        {
            if (sw.ElapsedMilliseconds >= SlowPasteMs)
            {
                Log.Info($"Slow paste of item {item.Id} ({item.Kind}): {sw.ElapsedMilliseconds} ms " +
                         $"(load {loadMs}{(prefetched != null ? " prefetched" : "")}, build {buildMs}, " +
                         $"clipboard {clipboardMs}, focus {focusMs})");
            }
        }
    }

    private static List<KeyValuePair<string, byte[]>> BuildClipboardData(ClipItem item, List<ClipFormatData> formats, bool plain)
    {
        var list = new List<KeyValuePair<string, byte[]>>();
        byte[]? Get(string name) => formats.Find(f => f.Format == name)?.Data;
        void Add(string name, byte[] bytes) => list.Add(new(name, bytes));

        switch (item.Kind)
        {
            case ClipKind.Image:
            {
                var png = Get(ClipboardAccess.Png);
                if (png == null) break;
                var bitmap = ImageCodec.DecodePng(png);
                Add(ClipboardAccess.Png, png);           // IMG-3: PNG for modern apps,
                Add(ClipboardAccess.DibV5, ImageCodec.ToDibV5(bitmap)); // DIBV5 with alpha,
                Add(ClipboardAccess.Dib, ImageCodec.ToDib(bitmap));     // and DIB for old apps.
                break;
            }
            case ClipKind.Files:
            {
                var text = string.Join("\r\n", item.FilePaths);
                if (!plain)
                {
                    var hdrop = Get(ClipboardAccess.HDrop) ?? DropFiles.Build(item.FilePaths);
                    Add(ClipboardAccess.HDrop, hdrop);
                }
                Add(ClipboardAccess.UnicodeText, UnicodeZ(text));
                break;
            }
            default:
            {
                var text = Get(ClipboardAccess.UnicodeText);
                if (text == null) break;
                Add(ClipboardAccess.UnicodeText, Terminate(text, 2));
                if (plain) break; // PST-2
                foreach (var f in formats)
                {
                    if (f.Format is ClipboardAccess.Html or ClipboardAccess.Rtf)
                        Add(f.Format, Terminate(f.Data, 1));
                }
                break;
            }
        }
        return list;
    }

    private static byte[] UnicodeZ(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static byte[] Terminate(byte[] data, int zeros)
    {
        var result = new byte[data.Length + zeros];
        data.CopyTo(result, 0);
        return result;
    }
}
