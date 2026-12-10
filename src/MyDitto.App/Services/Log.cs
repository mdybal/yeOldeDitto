using System;
using System.IO;
using System.Linq;

namespace MyDitto.App.Services;

/// <summary>Daily rolling log file in %LOCALAPPDATA%\myDitto\logs, keeping the last 7 files (APP-6).</summary>
public static class Log
{
    private const int KeepFiles = 7;
    private static readonly object Sync = new();
    private static string? _dir;

    public static void Init(string dir)
    {
        _dir = dir;
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "myDitto-*.log").OrderByDescending(f => f).Skip(KeepFiles))
                File.Delete(old);
        }
        catch (Exception) { }
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        if (_dir == null) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";
        lock (Sync)
        {
            try
            {
                File.AppendAllText(Path.Combine(_dir, $"myDitto-{DateTime.Now:yyyyMMdd}.log"), line);
            }
            catch (Exception) { }
        }
    }
}
