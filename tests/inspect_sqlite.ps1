param(
    [string]$DbPath = $(if (-not [string]::IsNullOrWhiteSpace($env:WATTS_DB_PATH)) { $env:WATTS_DB_PATH } else { Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) "WrenoneWatts\wrenonewatts.db" })
)

$ErrorActionPreference = "Stop"

$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnet = if ($dotnetCmd) { $dotnetCmd.Source } else { "dotnet" }
}

$inspectorProj = Join-Path $PSScriptRoot "WrenoneWatts.SqliteInspector\WrenoneWatts.SqliteInspector.csproj"
& $dotnet run --project $inspectorProj -c Release -- $DbPath
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
