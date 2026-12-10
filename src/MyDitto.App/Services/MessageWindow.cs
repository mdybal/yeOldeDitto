using System;
using System.Windows.Interop;
using MyDitto.Native;

namespace MyDitto.App.Services;

/// <summary>Hidden message-only window that receives WM_CLIPBOARDUPDATE and WM_HOTKEY (CAP-1, UI-1).</summary>
public sealed class MessageWindow : IDisposable
{
    public const int PopupHotkeyId = 1;
    private readonly HwndSource _source;
    private bool _hotkeyRegistered;

    public MessageWindow()
    {
        var p = new HwndSourceParameters("myDitto.MessageWindow")
        {
            ParentWindow = Win32.HWND_MESSAGE,
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        if (!Win32.AddClipboardFormatListener(_source.Handle))
            Log.Error("AddClipboardFormatListener failed");
    }

    public IntPtr Handle => _source.Handle;

    public event Action? ClipboardUpdated;

    public event Action? HotkeyPressed;

    public bool RegisterHotkey(HotkeySetting hotkey)
    {
        UnregisterHotkey();
        _hotkeyRegistered = Win32.RegisterHotKey(Handle, PopupHotkeyId, hotkey.Modifiers | Win32.MOD_NOREPEAT, hotkey.VirtualKey);
        return _hotkeyRegistered;
    }

    public void UnregisterHotkey()
    {
        if (_hotkeyRegistered)
        {
            Win32.UnregisterHotKey(Handle, PopupHotkeyId);
            _hotkeyRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Win32.WM_CLIPBOARDUPDATE:
                ClipboardUpdated?.Invoke();
                handled = true;
                break;
            case Win32.WM_HOTKEY when wParam.ToInt32() == PopupHotkeyId:
                HotkeyPressed?.Invoke();
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterHotkey();
        Win32.RemoveClipboardFormatListener(Handle);
        _source.Dispose();
    }
}
