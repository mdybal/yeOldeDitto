using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MyDitto.App.Services;

/// <summary>Light and dark brushes that follow the Windows app theme (UI-9).</summary>
public static class Theme
{
    public static bool IsDark
    {
        get
        {
            try
            {
                var value = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                return value is int i && i == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static void Apply(ResourceDictionary resources)
    {
        bool dark = IsDark;
        Set(resources, "PopupBackground", dark ? "#202020" : "#FFFFFF");
        Set(resources, "PopupBorder", dark ? "#3C3C3C" : "#B4B4B4");
        Set(resources, "PrimaryText", dark ? "#F0F0F0" : "#1A1A1A");
        Set(resources, "MutedText", dark ? "#8C8C8C" : "#8A8A8A");
        Set(resources, "AltRowBackground", dark ? "#272727" : "#F4F6F8");
        Set(resources, "HoverBackground", dark ? "#333333" : "#E8EEF6");
        Set(resources, "SelectedBackground", dark ? "#264F78" : "#CCE0F7");
        Set(resources, "SelectedText", dark ? "#FFFFFF" : "#000000");
        Set(resources, "SearchBackground", dark ? "#2B2B2B" : "#FFFFFF");
        Set(resources, "SearchBorder", dark ? "#3C3C3C" : "#D0D0D0");
        Set(resources, "LabelBackground", dark ? "#3A3A3A" : "#E6E6E6");
        Set(resources, "MatchHighlight", dark ? "#6B5B00" : "#FFE97A");
    }

    private static void Set(ResourceDictionary resources, string key, string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        resources[key] = brush;
    }
}
