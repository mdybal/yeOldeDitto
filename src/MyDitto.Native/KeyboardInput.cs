using System.Runtime.InteropServices;

namespace MyDitto.Native;

public static class KeyboardInput
{
    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_V = 0x56;

    /// <summary>
    /// Sends Ctrl+V to the foreground window (PST-1). Modifiers the user is still holding (for example
    /// Shift from Shift+Enter) are released first so the target doesn't see Ctrl+Shift+V.
    /// </summary>
    public static bool SendPaste()
    {
        var inputs = new List<Win32.INPUT>();
        foreach (var vk in new[] { VK_SHIFT, VK_MENU, VK_LWIN, VK_RWIN })
        {
            if ((Win32.GetAsyncKeyState(vk) & 0x8000) != 0)
                inputs.Add(Key(vk, up: true));
        }
        inputs.Add(Key(VK_CONTROL, up: false));
        inputs.Add(Key(VK_V, up: false));
        inputs.Add(Key(VK_V, up: true));
        inputs.Add(Key(VK_CONTROL, up: true));
        var array = inputs.ToArray();
        return Win32.SendInput((uint)array.Length, array, Marshal.SizeOf<Win32.INPUT>()) == array.Length;
    }

    private static Win32.INPUT Key(ushort vk, bool up) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        U = new Win32.InputUnion
        {
            ki = new Win32.KEYBDINPUT { wVk = vk, dwFlags = up ? Win32.KEYEVENTF_KEYUP : 0 },
        },
    };
}
