<#
.SYNOPSIS
    Builds AeroExplorer in Release mode, installs it for the current user and adds a Start menu shortcut.
    Run it again after making changes to update the installed copy.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -Uninstall
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\AeroExplorer"),
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repoRoot "src\AeroExplorer\AeroExplorer.csproj"
$exe = Join-Path $InstallDir "AeroExplorer.exe"
$shortcut = Join-Path ([Environment]::GetFolderPath("Programs")) "AeroExplorer.lnk"

# The installed copy can't be replaced while it's running.
$running = Get-Process AeroExplorer -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    throw "AeroExplorer is running from $InstallDir. Close it and run this script again."
}

function Remove-InstallDir {
    if (-not (Test-Path $InstallDir)) { return }
    # Safety: only remove a folder that is actually an AeroExplorer install (or empty).
    $hasExe = Test-Path $exe
    $isEmpty = -not (Get-ChildItem $InstallDir -Force | Select-Object -First 1)
    if (-not ($hasExe -or $isEmpty)) {
        throw "$InstallDir exists but doesn't look like an AeroExplorer install; not touching it."
    }
    Remove-Item $InstallDir -Recurse -Force
}

if ($Uninstall) {
    Remove-InstallDir
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force }
    Write-Host "AeroExplorer uninstalled (your settings in %AppData%\AeroExplorer were left alone)."
    return
}

# Publish to a staging folder first, so a failed build never leaves a half-installed copy.
$staging = Join-Path ([IO.Path]::GetTempPath()) ("AeroExplorer-publish-" + [Guid]::NewGuid().ToString("N"))
Write-Host "Building Release..."
dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o $staging -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)." }

Remove-InstallDir
New-Item -ItemType Directory -Force (Split-Path $InstallDir -Parent) | Out-Null
Copy-Item $staging $InstallDir -Recurse
Remove-Item $staging -Recurse -Force

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.WorkingDirectory = $InstallDir
$link.IconLocation = "$exe,0"
$link.Description = "A file explorer with a Frutiger Aero look"
$link.Save()

Write-Host ""
Write-Host "Installed to   $InstallDir"
Write-Host "Start menu     $shortcut"
Write-Host "Open the Start menu and type 'AeroExplorer' to launch it."
