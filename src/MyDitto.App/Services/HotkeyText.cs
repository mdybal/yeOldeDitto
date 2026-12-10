using System.Text;
using System.Windows.Input;
using MyDitto.Native;

namespace MyDitto.App.Services;

public static class HotkeyText
{
    public static string Format(HotkeySetting h)
    {
        var sb = new StringBuilder();
        if ((h.Modifiers & Win32.MOD_CONTROL) != 0) sb.Append("Ctrl+");
        if ((h.Modifiers & Win32.MOD_ALT) != 0) sb.Append("Alt+");
        if ((h.Modifiers & Win32.MOD_SHIFT) != 0) sb.Append("Shift+");
        if ((h.Modifiers & Win32.MOD_WIN) != 0) sb.Append("Win+");
        sb.Append(KeyName(h.VirtualKey));
        return sb.ToString();
    }

    public static string KeyName(uint vk)
    {
        if (vk == 0xC0) return "`";
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        return key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.Oem2 => "/",
            Key.Oem5 => "\\",
            Key.Oem4 => "[",
            Key.Oem6 => "]",
            Key.Oem1 => ";",
            Key.Oem7 => "'",
            _ => key.ToString(),
        };
    }
}
