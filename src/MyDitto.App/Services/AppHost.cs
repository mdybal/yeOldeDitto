using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using MyDitto.App.Views;
using MyDitto.Core;
using MyDitto.Native;
using MyDitto.Storage;

namespace MyDitto.App.Services;

/// <summary>Creates and connects the services (§6). Lives on the UI thread.</summary>
public sealed class AppHost : IDisposable
{
    private readonly Application _app;
    private readonly Dispatcher _dispatcher;
    private MessageWindow? _messageWindow;
    private CaptureService? _capture;
    private PopupWindow? _popup;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _cleanupTimer;

    public AppHost(Application app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
        Settings = AppSettings.Load();
        IsElevated = WindowHelper.IsCurrentProcessElevated;
    }

    public AppSettings Settings { get; private set; }
    public HistoryStore History { get; } = new();
    public ThumbnailCache Thumbnails { get; } = new(300);
    public SerialWorker StorageWorker { get; } = new("storage");
    public SerialWorker ImageWorker { get; } = new("imaging", sta: true);
    public HistoryRepository Repository { get; private set; } = null!;
    public PasteService Paste { get; private set; } = null!;
    public TrayIcon? Tray { get; private set; }
    public IntPtr MessageHandle { get; private set; }
    public bool IsElevated { get; }

    public void Start()
    {
        // PERF: an idle tray app is otherwise put into Efficiency mode, which makes the hotkey and paste lag.
        if (!PowerThrottling.Disable())
            Log.Warn($"Could not opt out of power throttling (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");

        // Load metadata, previews and thumbnails only (STO-11); payloads stay on disk.
        var items = StorageWorker.Run(() =>
        {
            Repository = new HistoryRepository(AppPaths.DataDir, Log.Warn);
            if (Repository.CorruptBackupPath != null)
                Log.Warn($"Corrupt database moved to {Repository.CorruptBackupPath}");
            var list = Repository.LoadAll();
            foreach (var item in list)
            {
                _ = item.SearchText; // build search text off the UI thread
                _ = item.Preview;
            }
            return list;
        }).GetAwaiter().GetResult();
        History.Load(items);
        Log.Info($"Loaded {items.Count} items");

        Paste = new PasteService(this);
        _messageWindow = new MessageWindow();
        MessageHandle = _messageWindow.Handle;
        _capture = new CaptureService(this);
        _messageWindow.ClipboardUpdated += _capture.OnClipboardUpdate;
        _messageWindow.HotkeyPressed += () => ShowPopup(WindowHelper.Foreground);

        Tray = new TrayIcon(this);
        if (Repository.CorruptBackupPath != null)
            Tray.Notify("myDitto", "The history database was damaged. A backup was saved and a new history started.");

        _popup = new PopupWindow(this);
        _popup.Prepare(); // pre-create so the hotkey shows it instantly (PERF-1)

        RegisterHotkey(Settings.Hotkey, notify: true);
        // Re-applied at every start so the Run entry follows a portable copy that was moved.
        if (Settings.StartWithWindows) Autostart.Apply(true);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // STO-10: clean up orphans in the background once startup has settled.
        _cleanupTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(10) };
        _cleanupTimer.Tick += (_, _) =>
        {
            _cleanupTimer.Stop();
            StorageWorker.Post(() =>
            {
                var removed = new List<long>();
                var result = Repository.Cleanup(removed);
                Log.Info($"Cleanup: {result.OrphanFiles} orphan blob(s), {result.BrokenRows} broken row(s), {result.TempFiles} temp file(s)");
                if (removed.Count > 0) _dispatcher.BeginInvoke(() => History.Remove(removed));
            });
        };
        _cleanupTimer.Start();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
            _dispatcher.BeginInvoke(() => Theme.Apply(_app.Resources));
    }

    public bool RegisterHotkey(HotkeySetting hotkey, bool notify)
    {
        if (_messageWindow == null) return false;
        if (_messageWindow.RegisterHotkey(hotkey)) return true;
        Log.Warn($"Could not register hotkey {HotkeyText.Format(hotkey)}");
        if (notify)
        {
            Tray?.Notify("Hotkey unavailable",
                $"{HotkeyText.Format(hotkey)} is used by another program. Choose another one in Settings.",
                System.Windows.Forms.ToolTipIcon.Warning);
        }
        return false;
    }

    /// <summary>Called from the capture thread with a new clipboard item.</summary>
    public void Store(ClipItem item, List<ClipFormatData> formats)
    {
        _ = item.SearchText;
        _ = item.Preview;
        int max = Settings.MaxItems;
        StorageWorker.Post(() =>
        {
            var (id, added) = Repository.AddOrTouch(item, formats);
            var evicted = added ? Repository.EnforceLimit(max) : new List<long>();
            _dispatcher.BeginInvoke(() =>
            {
                if (added) History.AddOrMoveToTop(item);
                else History.Touch(id, item.LastUsedUtc);
                RemoveFromMemory(evicted);
            });
        });
    }

    public void MarkUsed(ClipItem item)
    {
        var now = DateTime.UtcNow;
        History.Touch(item.Id, now);
        StorageWorker.Post(() => Repository.Touch(item.Id, now));
    }

    public void Delete(IReadOnlyCollection<long> ids)
    {
        RemoveFromMemory(ids);
        var copy = ids.ToList();
        StorageWorker.Post(() => Repository.Delete(copy));
    }

    private void RemoveFromMemory(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        History.Remove(ids);
        foreach (var id in ids) Thumbnails.Remove(id);
    }

    public void ClearHistory()
    {
        History.Clear();
        Thumbnails.Clear();
        StorageWorker.Post(() => Repository.Clear());
    }

    public void ConfirmClearHistory(Window? owner = null)
    {
        var text = $"Delete all {History.Count} items from the history? This can't be undone.";
        var result = owner != null
            ? MessageBox.Show(owner, text, "Clear history", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
            : MessageBox.Show(text, "Clear history", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (result == MessageBoxResult.OK) ClearHistory();
    }

    public void ShowPopup(IntPtr target)
    {
        if (_popup == null) return;
        if (_popup.IsVisible)
        {
            _popup.HidePopup();
            return;
        }
        // PST-1: remember the window to paste into. Ignore our own windows and the taskbar.
        if (target != IntPtr.Zero)
        {
            var cls = WindowHelper.GetClassName(target);
            if (WindowHelper.GetProcessId(target) == (uint)Environment.ProcessId ||
                cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland")
            {
                target = IntPtr.Zero;
            }
        }
        _popup.ShowPopup(target);
    }

    public void TogglePause()
    {
        if (_capture == null) return;
        _capture.Paused = !_capture.Paused;
        Tray?.SetPaused(_capture.Paused);
        Log.Info(_capture.Paused ? "Monitoring paused" : "Monitoring resumed");
    }

    public void ShowSettings()
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }
        _messageWindow?.UnregisterHotkey(); // so the hotkey can be captured by pressing it
        _settingsWindow = new SettingsWindow(Settings.Clone());
        _settingsWindow.Closed += (_, _) =>
        {
            var window = _settingsWindow;
            _settingsWindow = null;
            if (window?.Result is AppSettings updated)
                ApplySettings(updated);
            else
                RegisterHotkey(Settings.Hotkey, notify: true);
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ApplySettings(AppSettings updated)
    {
        var old = Settings;
        updated.PopupWidth = old.PopupWidth;
        updated.PopupHeight = old.PopupHeight;
        Settings = updated;
        Settings.Save();
        RegisterHotkey(Settings.Hotkey, notify: true);
        if (old.StartWithWindows != updated.StartWithWindows) Autostart.Apply(updated.StartWithWindows);
        if (updated.MaxItems < old.MaxItems || History.Count > updated.MaxItems)
        {
            int max = updated.MaxItems;
            StorageWorker.Post(() =>
            {
                var evicted = Repository.EnforceLimit(max);
                _dispatcher.BeginInvoke(() => RemoveFromMemory(evicted));
            });
        }
    }

    public void SavePopupSize(double width, double height)
    {
        if (Math.Abs(Settings.PopupWidth - width) < 1 && Math.Abs(Settings.PopupHeight - height) < 1) return;
        Settings.PopupWidth = width;
        Settings.PopupHeight = height;
        Settings.Save();
    }

    public void ShowAbout()
    {
        var version = typeof(AppHost).Assembly.GetName().Version;
        MessageBox.Show(
            $"myDitto {version?.ToString(3)}\n\nA fast clipboard history for Windows.\n" +
            $"Press {HotkeyText.Format(Settings.Hotkey)} to open the history.\n\n{(AppPaths.IsPortable ? "Portable mode. " : "")}Data folder:\n{AppPaths.DataDir}",
            "About myDitto", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public void Exit() => _app.Shutdown();

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _cleanupTimer?.Stop();
        Tray?.Dispose();
        _messageWindow?.Dispose();
        _capture?.Dispose();
        ImageWorker.Dispose();
        StorageWorker.Post(() => Repository?.Dispose());
        StorageWorker.Dispose();
    }
}
