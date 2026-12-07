# Empirical QA Test Runner for Wrenone Watts
$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$dbPath = Join-Path $localAppData "WrenoneWatts\wrenonewatts.db"
$logsPath = Join-Path $localAppData "WrenoneWatts\logs"
$exportPath = Join-Path $localAppData "WrenoneWatts\exports"

Write-Host "========================================================="
Write-Host " 1. SYSTEM HARDWARE & BATTERY / AC INSPECTION"
Write-Host "========================================================="
$cs = Get-CimInstance Win32_ComputerSystem
$proc = Get-CimInstance Win32_Processor
$video = Get-CimInstance Win32_VideoController
$battery = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue

Write-Host "PC Model:       $($cs.Manufacturer) $($cs.Model)"
Write-Host "System Type:    $($cs.SystemType)"
Write-Host "CPU:            $($proc.Name) ($($proc.NumberOfCores) Cores, $($proc.NumberOfLogicalProcessors) Logical)"
Write-Host "GPU:            $($video.Name)"
if ($battery) {
    Write-Host "Battery Present: YES ($($battery.EstimatedChargeRemaining)% remaining, Status: $($battery.BatteryStatus))"
    Write-Host "Chassis Type:   Laptop / Portable"
} else {
    Write-Host "Battery Present: NO (Mains / AC Wall Power only)"
    Write-Host "Chassis Type:   Desktop / Workstation"
}

Write-Host "`n========================================================="
Write-Host " 2. WRENONE WATTS LOGS & ERRORS"
Write-Host "========================================================="
if (Test-Path $logsPath) {
    $latestLog = Get-ChildItem -Path $logsPath -Filter "*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latestLog) {
        Write-Host "Latest Log: $($latestLog.FullName) ($($latestLog.Length) bytes)"
        $errorLines = Get-Content $latestLog.FullName | Select-String -Pattern "ERR|WRN|Exception|Failed"
        Write-Host "Warnings/Errors found in latest log: $($errorLines.Count)"
        $errorLines | Select-Object -Last 5 | ForEach-Object { Write-Host "   $_" }
    }
} else {
    Write-Host "Logs folder not found."
}

Write-Host "`n========================================================="
Write-Host " 3. SQLITE DATABASE DIRECT QUERY & SCHEMA VERIFICATION"
Write-Host "========================================================="
Write-Host "Database File: $dbPath (Exists: $(Test-Path $dbPath), Size: $((Get-Item $dbPath -ErrorAction SilentlyContinue).Length) bytes)"

# Use dotnet SqliteInspector project to query SQLite
$dotnetPath = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnetPath)) {
    $dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnetPath = if ($dotnetCmd) { $dotnetCmd.Source } else { "dotnet" }
}
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (Test-Path $dbPath) {
    $inspectorProj = Join-Path $scriptDir "WrenoneWatts.SqliteInspector\WrenoneWatts.SqliteInspector.csproj"
    & $dotnetPath run --project $inspectorProj -c Release -- $dbPath
    if ($LASTEXITCODE -ne 0) {
        throw "SqliteInspector exited with code $LASTEXITCODE"
    }
} else {
    Write-Host "Database file not yet created; skipping SQLite query."
}

Write-Host "`n========================================================="
Write-Host " 4. REFERENCE COMPARISON: PERFORMANCE COUNTERS VS APP"
Write-Host "========================================================="
$cpuCounter = Get-Counter "\Processor(_Total)\% Processor Time" -SampleInterval 1 -MaxSamples 3
$avgCpu = ($cpuCounter.CounterSamples | Measure-Object -Property CookedValue -Average).Average
Write-Host "Windows Perf Counter CPU (_Total): $($avgCpu.ToString('F1'))%"

$memCounter = Get-Counter "\Memory\Available MBytes"
$availMb = $memCounter.CounterSamples[0].CookedValue
$totalMemMb = [Math]::Round((Get-CimInstance Win32_OperatingSystem).TotalVisibleMemorySize / 1024, 0)
$usedMemMb = $totalMemMb - $availMb
$usedMemPct = ($usedMemMb / $totalMemMb) * 100
Write-Host "Windows Memory: Total=$totalMemMb MB, Available=$availMb MB, Used=$usedMemMb MB ($($usedMemPct.ToString('F1'))%)"

Write-Host "`n========================================================="
Write-Host " 5. WRENONE WATTS RUNTIME FOOTPRINT TARGET CHECK"
Write-Host "========================================================="
$pm = Get-Process WrenoneWatts -ErrorAction SilentlyContinue
if ($pm) {
    $wsMb = [Math]::Round($pm.WorkingSet64 / 1MB, 1)
    $pmCpu = $pm.CPU
    $threads = $pm.Threads.Count
    $handles = $pm.HandleCount
    Write-Host "Wrenone Watts Process ID: $($pm.Id)"
    Write-Host "Working Set (RAM):       $wsMb MB (Target: <150MB, Baseline WinUI/Skia/LHM: ~280MB)"
    Write-Host "Total CPU Time:          $($pmCpu.ToString('F2')) s"
    Write-Host "Active Threads:          $threads"
    Write-Host "Handle Count:            $handles"
} else {
    Write-Host "Wrenone Watts is not currently running."
}
