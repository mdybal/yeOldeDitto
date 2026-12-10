# myDitto

A fast, lightweight clipboard history manager for Windows, inspired by [Ditto](https://github.com/sabrogden/Ditto).

- Lives in the system tray and records everything you copy or cut
- Keeps the last 1000 items
- Opens a searchable history popup with **Ctrl+`**
- Has instant text search and filters
- Shows images as thumbnails and lets you filter them by size, format and source app

> Status: early development. See [docs/REQUIREMENTS.md](docs/REQUIREMENTS.md) and [docs/KNOWN-ISSUES.md](docs/KNOWN-ISSUES.md).

## Tech stack

C# · .NET 8 · WPF · SQLite

## Prerequisites

- Windows 10 (1809 or later) or Windows 11, x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0): `winget install Microsoft.DotNet.SDK.8`

## Build

```powershell
dotnet build
```

## Portable distribution

```powershell
.\scripts\package.ps1
```

This creates `artifacts\myDitto-<version>-win-x64.zip` containing one self-contained `myDitto.exe` (no .NET install needed) and a `data` folder:

```
myDitto\
  myDitto.exe
  data\
```

When a `data` folder sits next to `myDitto.exe`, myDitto runs in portable mode and keeps its history, settings and logs there. Copy the whole folder to move it to another PC. Without a `data` folder, data goes to `%LOCALAPPDATA%\myDitto`.
