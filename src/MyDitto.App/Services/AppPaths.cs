using System;
using System.IO;

namespace MyDitto.App.Services;

/// <summary>
/// Where myDitto keeps its data. Portable mode (APP-7): if a <c>data</c> folder exists next to
/// myDitto.exe and is writable, everything is stored there; otherwise in %LOCALAPPDATA%\myDitto.
/// The MYDITTO_DATA_DIR environment variable overrides both (used for testing).
/// </summary>
public static class AppPaths
{
    static AppPaths()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "myDitto");
        if (Environment.GetEnvironmentVariable("MYDITTO_DATA_DIR") is { Length: > 0 } custom)
        {
            DataDir = custom;
            return;
        }

        var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var portable = Path.Combine(exeDir, "data");
        if (Directory.Exists(portable))
        {
            if (IsWritable(portable))
            {
                DataDir = portable;
                IsPortable = true;
                return;
            }
            PortableFallbackReason = $"The portable data folder {portable} is not writable; using {installed} instead.";
        }
        DataDir = installed;
    }

    public static string DataDir { get; }

    /// <summary>True when data is stored in the <c>data</c> folder next to the exe.</summary>
    public static bool IsPortable { get; }

    /// <summary>Set when a portable data folder exists but could not be used.</summary>
    public static string? PortableFallbackReason { get; }

    public static string Logs => Path.Combine(DataDir, "logs");

    public static string Settings => Path.Combine(DataDir, "settings.json");

    private static bool IsWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
