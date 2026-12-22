#requires -Version 7
<#
.SYNOPSIS
  Builds RepoDeck for download: a zip with a single self-contained RepoDeck.exe, the command-line
  repodeck-cli.exe next to it and, when
  Inno Setup is installed, a per-user setup program.

.DESCRIPTION
  Output goes to artifacts\ in the repository root:
    artifacts\publish\RepoDeck.exe, repodeck-cli.exe
    artifacts\RepoDeck-<version>-win-x64.zip     RepoDeck.exe, repodeck-cli.exe, LICENSE, README.txt
    artifacts\RepoDeck-<version>-setup.exe       only when ISCC.exe (Inno Setup 6.3 or newer) is found

  The version is read from Directory.Build.props (<Version>), the one place it is set.
  Trimming is off on purpose: WPF is not trim-safe, and the CLI reads the settings file by reflection.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publishDir = Join-Path $artifacts 'publish'
$stageDir = Join-Path $artifacts 'stage'
$cliDir = Join-Path $artifacts 'publish-cli'

# Version from Directory.Build.props
[xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Could not read a version like 1.2.3 from Directory.Build.props (found '$version')."
}
Write-Host "RepoDeck version $version"

# Clean output (only inside artifacts\)
foreach ($dir in $publishDir, $cliDir, $stageDir) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
}
New-Item -ItemType Directory -Force -Path $publishDir, $stageDir | Out-Null

# Publish: self-contained, one file, not trimmed.
dotnet publish (Join-Path $root 'src\RepoDeck\RepoDeck.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

$exe = Join-Path $publishDir 'RepoDeck.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Publish did not produce $exe." }

# The command-line tool, built the same way, then placed next to RepoDeck.exe.
dotnet publish (Join-Path $root 'src\RepoDeck.Cli\RepoDeck.Cli.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $cliDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (CLI) failed with exit code $LASTEXITCODE." }

$cliExe = Join-Path $cliDir 'repodeck-cli.exe'
if (-not (Test-Path -LiteralPath $cliExe)) { throw "Publish did not produce $cliExe." }
Copy-Item -LiteralPath $cliExe -Destination $publishDir
Remove-Item -LiteralPath $cliDir -Recurse -Force

# Zip: RepoDeck.exe + repodeck-cli.exe + LICENSE + README.txt
Copy-Item -LiteralPath $exe -Destination $stageDir
Copy-Item -LiteralPath (Join-Path $publishDir 'repodeck-cli.exe') -Destination $stageDir
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $stageDir
@"
RepoDeck $version

RepoDeck shows all your local Git repositories on one screen, with branch, behind/ahead
and changed-file counts, and Pull, Push and Commit buttons.

Needs: Windows 10 or 11 (64-bit) and Git for Windows (https://git-scm.com/download/win).
You do not need to install .NET: it is inside RepoDeck.exe.

Run: put RepoDeck.exe in any folder and double-click it. This build is not code-signed,
so Windows SmartScreen may warn the first time: choose "More info", then "Run anyway".

Settings: %APPDATA%\RepoDeck\settings.json

Command line: repodeck-cli.exe (status, fetch, pull) is for scripts and AI assistants. Run it with --help.

Uninstall: close RepoDeck, delete RepoDeck.exe and repodeck-cli.exe, and delete the folders
%TEMP%\.net\RepoDeck (files unpacked at start) and, if you also want to remove your settings, %APPDATA%\RepoDeck.

Project and source: https://github.com/davor-pixel/repo-deck
Licence: MIT (see LICENSE).
"@ | Set-Content -LiteralPath (Join-Path $stageDir 'README.txt') -Encoding utf8

$zip = Join-Path $artifacts "RepoDeck-$version-win-x64.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zip -CompressionLevel Optimal
Remove-Item -LiteralPath $stageDir -Recurse -Force

# Installer, only when Inno Setup is installed.
$iscc = (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue)?.Source
if (-not $iscc) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $iscc = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}

$setup = Join-Path $artifacts "RepoDeck-$version-setup.exe"
if (Test-Path -LiteralPath $setup) { Remove-Item -LiteralPath $setup -Force }
if ($iscc) {
    Write-Host "Building installer with $iscc"
    & $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'RepoDeck.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
}
else {
    Write-Warning 'Inno Setup 6.3 or newer (ISCC.exe) was not found, so the setup program was skipped. Install it from https://jrsoftware.org/isinfo.php to build it.'
}

Write-Host ''
Write-Host 'Done:'
Get-ChildItem -LiteralPath $artifacts -File |
    ForEach-Object { '{0,-40} {1,10:N2} MB' -f $_.Name, ($_.Length / 1MB) } |
    Write-Host
