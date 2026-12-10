using System.Diagnostics;
using System.Text;

namespace MyDitto.Native;

public static class WindowHelper
{
    public static IntPtr Foreground => Win32.GetForegroundWindow();

    public static uint GetProcessId(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 0;
        Win32.GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    /// <summary>Process name without ".exe", e.g. "chrome".</summary>
    public static string? GetProcessName(IntPtr hwnd)
    {
        var pid = GetProcessId(hwnd);
        if (pid == 0) return null;
        var h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Win32.QueryFullProcessImageName(h, 0, sb, ref size))
                    return Path.GetFileNameWithoutExtension(sb.ToString());
            }
            finally
            {
                Win32.CloseHandle(h);
            }
        }
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string GetTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        int len = Win32.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        Win32.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        Win32.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static IntPtr GetRootOwner(IntPtr hwnd) =>
        hwnd == IntPtr.Zero ? IntPtr.Zero : Win32.GetAncestor(hwnd, Win32.GA_ROOTOWNER);

    public static bool IsProcessElevated(uint pid)
    {
        if (pid == 0) return false;
        var h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
            return true; // access denied usually means the process runs elevated
        try
        {
            return IsHandleElevated(h);
        }
        finally
        {
            Win32.CloseHandle(h);
        }
    }

    public static bool IsCurrentProcessElevated
    {
        get
        {
            using var p = Process.GetCurrentProcess();
            return IsHandleElevated(p.Handle);
        }
    }

    private static bool IsHandleElevated(IntPtr process)
    {
        if (!Win32.OpenProcessToken(process, Win32.TOKEN_QUERY, out var token))
            return false;
        try
        {
            return Win32.GetTokenInformation(token, Win32.TokenElevation, out int elevated, sizeof(int), out _) && elevated != 0;
        }
        finally
        {
            Win32.CloseHandle(token);
        }
    }

    /// <summary>Brings a window to the foreground, using AttachThreadInput if the plain call is refused.</summary>
    public static bool ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return false;
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, 9 /* SW_RESTORE */);
        if (Win32.SetForegroundWindow(hwnd)) return true;

        var fg = Win32.GetForegroundWindow();
        uint fgThread = Win32.GetWindowThreadProcessId(fg, out _);
        uint myThread = Win32.GetCurrentThreadId();
        if (fgThread == 0 || fgThread == myThread)
            return Win32.SetForegroundWindow(hwnd);
        Win32.AttachThreadInput(myThread, fgThread, true);
        try
        {
            Win32.BringWindowToTop(hwnd);
            return Win32.SetForegroundWindow(hwnd);
        }
        finally
        {
            Win32.AttachThreadInput(myThread, fgThread, false);
        }
    }

    /// <summary>Work area (pixels) and DPI of the monitor that contains the window, or the cursor if none.</summary>
    public static (Win32.RECT WorkArea, uint Dpi) GetMonitor(IntPtr hwnd)
    {
        IntPtr monitor;
        if (hwnd != IntPtr.Zero)
        {
            monitor = Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST);
        }
        else
        {
            Win32.GetCursorPos(out var pt);
            monitor = Win32.MonitorFromPoint(pt, Win32.MONITOR_DEFAULTTONEAREST);
        }
        var info = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref info);
        uint dpi = 96;
        try
        {
            if (Win32.GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dx, out _) == 0)
                dpi = dx;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return (info.rcWork, dpi);
    }
}
