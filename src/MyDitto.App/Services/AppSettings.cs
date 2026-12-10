using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyDitto.Native;

namespace MyDitto.App.Services;

public enum PasteMode
{
    /// <summary>Put the item on the clipboard and send Ctrl+V.</summary>
    Paste,

    /// <summary>Only put the item on the clipboard (PST-3).</summary>
    CopyOnly,
}

public sealed class HotkeySetting
{
    public uint Modifiers { get; set; } = Win32.MOD_CONTROL;
    public uint VirtualKey { get; set; } = 0xC0; // VK_OEM_3, the `/~ key
}

/// <summary>%LOCALAPPDATA%\myDitto\settings.json (APP-4).</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public HotkeySetting Hotkey { get; set; } = new();
    public int MaxItems { get; set; } = 1000;
    public PasteMode PasteMode { get; set; } = PasteMode.Paste;
    public List<string> ExcludedApps { get; set; } = new();
    public int MaxTextMB { get; set; } = 10;
    public int MaxImageMB { get; set; } = 50;
    public bool StartWithWindows { get; set; }
    public double PopupWidth { get; set; } = 440;
    public double PopupHeight { get; set; } = 520;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings), Json);
                if (s != null) return s.Sanitized();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not read settings; using defaults", ex);
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var tmp = AppPaths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, AppPaths.Settings, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save settings", ex);
        }
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    private AppSettings Sanitized()
    {
        Hotkey ??= new HotkeySetting();
        ExcludedApps ??= new List<string>();
        MaxItems = Math.Clamp(MaxItems, 10, 100_000);
        MaxTextMB = Math.Clamp(MaxTextMB, 1, 1024);
        MaxImageMB = Math.Clamp(MaxImageMB, 1, 1024);
        if (PopupWidth < 240 || double.IsNaN(PopupWidth)) PopupWidth = 440;
        if (PopupHeight < 160 || double.IsNaN(PopupHeight)) PopupHeight = 520;
        return this;
    }

    public bool IsExcluded(string? processName)
    {
        if (string.IsNullOrEmpty(processName)) return false;
        foreach (var app in ExcludedApps)
        {
            var name = app.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
