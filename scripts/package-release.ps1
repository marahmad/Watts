param(
    [string]$Version = "2.1.0",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$SkipBuild,
    [switch]$BuildInstaller
)

$ErrorActionPreference = "Stop"

$rawVersion = $Version
$Version = $Version.Trim().TrimStart('v', 'V')
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Invalid Version '$rawVersion': version must not be empty."
}
if ($Version.IndexOfAny([System.IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
    $Version -match '\s' -or
    $Version.StartsWith('.') -or
    $Version.EndsWith('.')) {
    throw "Invalid Version '$rawVersion': contains whitespace, leading/trailing dots, or invalid filename characters."
}

function Resolve-DotNetCli {
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($env:DOTNET_ROOT) {
        $candidates.Add((Join-Path $env:DOTNET_ROOT "dotnet.exe"))
    }
    $pathCmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($pathCmd -and $pathCmd.Source) {
        $candidates.Add($pathCmd.Source)
    }
    if ($env:LOCALAPPDATA) {
        $candidates.Add((Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"))
    }

    $seen = @{}
    $fallbackExe = $null
    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate) -or -not (Test-Path $candidate)) { continue }
        $resolved = (Resolve-Path $candidate).Path
        if ($seen.ContainsKey($resolved)) { continue }
        $seen[$resolved] = $true

        $sdks = & $resolved --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) {
            if ($sdks | Where-Object { $_ -match '^9\.' }) {
                return $resolved
            }
            if (-not $fallbackExe) {
                $fallbackExe = $resolved
            }
        }
    }

    if ($fallbackExe) { return $fallbackExe }
    return "dotnet"
}

function Resolve-InnoSetupCompiler {
    foreach ($cmdName in @("iscc.exe", "iscc")) {
        $cmd = Get-Command $cmdName -ErrorAction SilentlyContinue
        if ($cmd -and $cmd.Source -and (Test-Path $cmd.Source)) {
            return $cmd.Source
        }
    }

    $candidates = @()
    foreach ($folder in @("Inno Setup 6", "Inno Setup 7")) {
        if (${env:ProgramFiles(x86)}) { $candidates += (Join-Path ${env:ProgramFiles(x86)} "$folder\ISCC.exe") }
        if ($env:ProgramFiles)       { $candidates += (Join-Path $env:ProgramFiles "$folder\ISCC.exe") }
        if ($env:LOCALAPPDATA)       { $candidates += (Join-Path $env:LOCALAPPDATA "Programs\$folder\ISCC.exe") }
    }
    if ($env:ChocolateyInstall) {
        $candidates += (Join-Path $env:ChocolateyInstall "bin\ISCC.exe")
    }
    $candidates += "C:\ProgramData\chocolatey\bin\ISCC.exe"

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    $regPaths = @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\ISCC.exe",
        "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\ISCC.exe",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup*",
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup*",
        "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup*"
    )
    foreach ($regPath in $regPaths) {
        $items = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue
        foreach ($props in $items) {
            if ($props.'(default)') {
                $defaultPath = ([string]$props.'(default)').Trim('" ')
                if ($defaultPath -and (Test-Path $defaultPath)) {
                    return $defaultPath
                }
            }
            if ($props.InstallLocation) {
                $installLoc = ([string]$props.InstallLocation).Trim('" ')
                $exe = Join-Path $installLoc "ISCC.exe"
                if (Test-Path $exe) {
                    return $exe
                }
            }
        }
    }

    return $null
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Resolve-DotNetCli

$platform = switch ($Runtime) {
    "win-x86"   { "x86" }
    "win-arm64" { "ARM64" }
    default     { "x64" }
}

$publishDir = Join-Path $repoRoot "publish\$Runtime"
$distDir = Join-Path $repoRoot "dist"
$stagingName = "WrenoneWatts-v$Version-$Runtime-portable"
$stagingDir = Join-Path $distDir $stagingName
$zipPath = Join-Path $distDir "$stagingName.zip"
$hashPath = "$zipPath.sha256"

# Ensure no stale lock from a running instance
$running = Get-Process WrenoneWatts, PulseMonitor -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

if (-not $SkipBuild) {
    if (Test-Path $publishDir) {
        Remove-Item $publishDir -Recurse -Force
    }
    Write-Host "Publishing Wrenone Watts v$Version ($Configuration | $Runtime | Self-Contained)..."
    $publishArgs = @(
        "publish", (Join-Path $repoRoot "src\WrenoneWatts\WrenoneWatts.csproj"),
        "-c", $Configuration,
        "-r", $Runtime,
        "--self-contained", "true",
        "-p:Platform=$platform",
        "-p:WindowsPackageType=None",
        "-o", $publishDir,
        "--nologo"
    )
    if ($Version -match '^(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:[-+].*)?$') {
        $major = $Matches[1]
        $minor = $Matches[2]
        $patch = if ($Matches[3]) { $Matches[3] } else { "0" }
        $rev   = if ($Matches[4]) { $Matches[4] } else { "0" }
        $numericFourPart = "$major.$minor.$patch.$rev"
        $publishArgs += "-p:Version=$Version"
        $publishArgs += "-p:AssemblyVersion=$numericFourPart"
        $publishArgs += "-p:FileVersion=$numericFourPart"
    }

    & $dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
}

$exePath = Join-Path $publishDir "WrenoneWatts.exe"
if (-not (Test-Path $exePath)) {
    throw "Expected executable not found at $exePath"
}

New-Item -ItemType Directory -Force -Path $distDir | Out-Null
if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
if (Test-Path $hashPath) { Remove-Item $hashPath -Force }
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

Write-Host "Staging clean portable bundle (stripping PDB debug symbols)..."
Copy-Item -Path (Join-Path $publishDir "*") -Destination $stagingDir -Recurse -Force -Exclude "*.pdb"
Get-ChildItem -Path $stagingDir -Recurse -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

foreach ($docFile in @("README.md", "LICENSE", "THIRD_PARTY_NOTICES.md")) {
    $srcDoc = Join-Path $repoRoot $docFile
    if (Test-Path $srcDoc) {
        Copy-Item -Path $srcDoc -Destination $stagingDir -Force
    }
}

Write-Host "Compressing $zipPath..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stagingDir,
    $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

$sha = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText($hashPath, "$sha  $(Split-Path -Leaf $zipPath)`n", [System.Text.Encoding]::ASCII)

Remove-Item $stagingDir -Recurse -Force -ErrorAction SilentlyContinue

$sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Host "Created portable package: $zipPath ($sizeMb MB)"
Write-Host "SHA256: $sha"

if ($BuildInstaller) {
    $issPath = Join-Path $repoRoot "installer\WrenoneWatts.iss"
    if (-not (Test-Path $issPath)) {
        throw "Inno Setup script not found at $issPath"
    }

    $isccPath = Resolve-InnoSetupCompiler
    if (-not $isccPath) {
        throw "Inno Setup compiler (iscc.exe) not found. Install Inno Setup 6 (e.g. 'choco install innosetup') or omit -BuildInstaller."
    }

    $installerName = "WrenoneWatts-v$Version-Setup-$Runtime.exe"
    $installerPath = Join-Path $distDir $installerName
    $installerHashPath = "$installerPath.sha256"

    if (Test-Path $installerPath) { Remove-Item $installerPath -Force }
    if (Test-Path $installerHashPath) { Remove-Item $installerHashPath -Force }

    Write-Host "Compiling Windows installer with Inno Setup ($isccPath)..."
    & $isccPath "/DMyAppVersion=$Version" "/DMyRuntime=$Runtime" $issPath
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
    }

    if (-not (Test-Path $installerPath)) {
        throw "Expected installer executable not found at $installerPath"
    }

    $installerSha = (Get-FileHash -Path $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText($installerHashPath, "$installerSha  $(Split-Path -Leaf $installerPath)`n", [System.Text.Encoding]::ASCII)

    $installerSizeMb = [math]::Round((Get-Item $installerPath).Length / 1MB, 2)
    Write-Host "Created installer package: $installerPath ($installerSizeMb MB)"
    Write-Host "Installer SHA256: $installerSha"
}
