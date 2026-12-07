param(
    [string]$OutDir = $(if (-not [string]::IsNullOrWhiteSpace($env:WATTS_TEST_ARTIFACTS_DIR)) { $env:WATTS_TEST_ARTIFACTS_DIR } else { Join-Path (Split-Path -Parent $PSScriptRoot) "TestResults\captures" })
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
$gfx = [System.Drawing.Graphics]::FromImage($bmp)
try {
    $gfx.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $dest = Join-Path $OutDir "desktop_screen.png"
    $bmp.Save($dest, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "Desktop screenshot saved to $dest (Size: $((Get-Item $dest).Length) bytes)"
}
finally {
    $gfx.Dispose()
    $bmp.Dispose()
}
