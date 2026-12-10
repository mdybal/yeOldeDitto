using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using MyDitto.App.Services;
using MyDitto.Native;

namespace MyDitto.App.Views;

/// <summary>Edits the options in settings.json (APP-5).</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private HotkeySetting _hotkey;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _hotkey = new HotkeySetting { Modifiers = settings.Hotkey.Modifiers, VirtualKey = settings.Hotkey.VirtualKey };
        HotkeyBox.Text = HotkeyText.Format(_hotkey);
        MaxItemsBox.Text = settings.MaxItems.ToString();
        PasteModeBox.SelectedIndex = settings.PasteMode == PasteMode.CopyOnly ? 1 : 0;
        MaxTextBox.Text = settings.MaxTextMB.ToString();
        MaxImageBox.Text = settings.MaxImageMB.ToString();
        ExcludedBox.Text = string.Join(Environment.NewLine, settings.ExcludedApps);
        AutostartBox.IsChecked = settings.StartWithWindows;
        if (AppPaths.IsPortable)
        {
            // APP-7: the Run entry points at this copy; it is updated each time myDitto starts.
            AutostartBox.Content = "Start with Windows (from this folder)";
            AutostartBox.ToolTip = "Registers this copy of myDitto.exe for the current Windows user. " +
                                   "If you move the folder, start myDitto once to update the entry.";
        }
    }

    /// <summary>The edited settings, or null if the window was cancelled.</summary>
    public AppSettings? Result { get; private set; }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Capture the hotkey by pressing it, so it works on any keyboard layout (§8).
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift
            or Key.RightShift or Key.LWin or Key.RWin or Key.Tab)
        {
            if (key == Key.Tab) e.Handled = false;
            return;
        }
        var mods = Keyboard.Modifiers;
        uint m = 0;
        if ((mods & ModifierKeys.Control) != 0) m |= Win32.MOD_CONTROL;
        if ((mods & ModifierKeys.Alt) != 0) m |= Win32.MOD_ALT;
        if ((mods & ModifierKeys.Shift) != 0) m |= Win32.MOD_SHIFT;
        if ((mods & ModifierKeys.Windows) != 0) m |= Win32.MOD_WIN;
        if (m == 0 || m == Win32.MOD_SHIFT)
        {
            HotkeyBox.Text = "Use Ctrl, Alt or Win with a key";
            return;
        }
        _hotkey = new HotkeySetting { Modifiers = m, VirtualKey = (uint)KeyInterop.VirtualKeyFromKey(key) };
        HotkeyBox.Text = HotkeyText.Format(_hotkey);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadInt(MaxItemsBox.Text, 10, 100_000, out var maxItems, "History size") ||
            !TryReadInt(MaxTextBox.Text, 1, 1024, out var maxText, "Max text size") ||
            !TryReadInt(MaxImageBox.Text, 1, 1024, out var maxImage, "Max image size"))
            return;

        _settings.Hotkey = _hotkey;
        _settings.MaxItems = maxItems;
        _settings.MaxTextMB = maxText;
        _settings.MaxImageMB = maxImage;
        _settings.PasteMode = PasteModeBox.SelectedIndex == 1 ? PasteMode.CopyOnly : PasteMode.Paste;
        _settings.ExcludedApps = ExcludedBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        _settings.StartWithWindows = AutostartBox.IsChecked == true;
        Result = _settings;
        Close();
    }

    private bool TryReadInt(string text, int min, int max, out int value, string name)
    {
        if (int.TryParse(text.Trim(), out value) && value >= min && value <= max)
            return true;
        MessageBox.Show(this, $"{name} must be a number from {min} to {max}.", "myDitto", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }
}
