<#
.SYNOPSIS
    Builds the portable distribution zip: myDitto.exe plus a data folder.

.DESCRIPTION
    Publishes a self-contained single-file win-x64 build and zips it as
    artifacts\myDitto-<version>-win-x64.zip with this layout:

        myDitto\
          myDitto.exe
          data\README.txt

    Because the data folder exists next to the exe, myDitto runs in portable mode
    and keeps its history, settings and logs there (APP-7).

.EXAMPLE
    .\scripts\package.ps1
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\MyDitto.App\MyDitto.App.csproj'
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
$stage = Join-Path $artifacts 'stage\myDitto'

foreach ($dir in $publish, (Split-Path -Parent $stage)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}

dotnet publish $project -c $Configuration -r $Runtime -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $publish 'myDitto.exe'
$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''

New-Item -ItemType Directory -Force (Join-Path $stage 'data') | Out-Null
Copy-Item $exe $stage
# Zip tools drop empty folders, so the data folder carries a short note.
@'
myDitto keeps its clipboard history, settings and logs in this folder
because it sits next to myDitto.exe (portable mode).

To move myDitto to another PC, copy the whole myDitto folder.
To use %LOCALAPPDATA%\myDitto instead, delete this folder.
'@ | Set-Content -Encoding utf8 (Join-Path $stage 'data\README.txt')

$zip = Join-Path $artifacts "myDitto-$version-$Runtime.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path $stage -DestinationPath $zip
Write-Host "Created $zip"
