using System;
using System.IO;

namespace MyDitto.App.Services;

public static class AppPaths
{
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("MYDITTO_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "myDitto");

    public static string Logs => Path.Combine(DataDir, "logs");

    public static string Settings => Path.Combine(DataDir, "settings.json");
}
