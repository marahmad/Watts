param(
    [string]$OutDir = $([Environment]::GetFolderPath([Environment+SpecialFolder]::Desktop)),
    [string]$ShortcutName = "Wrenone Watts.lnk"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $repoRoot "publish\win-x64"
$targetPath = if (-not [string]::IsNullOrWhiteSpace($env:WATTS_EXE_PATH)) {
    $env:WATTS_EXE_PATH
} else {
    Join-Path $publishDir "WrenoneWatts.exe"
}

if (-not (Test-Path $targetPath)) {
    throw "Target executable not found at $targetPath. Run scripts\package-release.ps1 first or set WATTS_EXE_PATH."
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$shortcutPath = Join-Path $OutDir $ShortcutName

$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($shortcutPath)
$sc.TargetPath = $targetPath
$sc.WorkingDirectory = Split-Path -Parent $targetPath
$sc.IconLocation = "$targetPath,0"
$sc.Description = "Wrenone Watts - System Power & Resource Monitor"
$sc.Save()

Write-Host "Created shortcut: $shortcutPath (Exists: $(Test-Path $shortcutPath))"
