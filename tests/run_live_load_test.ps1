# Live Load Dynamics, Performance Counters Comparison, and Resource Footprint Test
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$exePath = if (-not [string]::IsNullOrWhiteSpace($env:WATTS_EXE_PATH)) { $env:WATTS_EXE_PATH } else { Join-Path $repoRoot "publish\win-x64\WrenoneWatts.exe" }

if (-not (Test-Path $exePath)) {
    throw "Executable not found at $exePath. Run scripts\package-release.ps1 first or set WATTS_EXE_PATH."
}

Write-Host "========================================================="
Write-Host " STARTING WRENONE WATTS LOAD & BENCHMARK SUITE"
Write-Host "========================================================="

# Kill any existing WrenoneWatts process to start from clean state
Get-Process WrenoneWatts -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

# Launch Wrenone Watts in standard UI mode
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exePath
$psi.WorkingDirectory = [System.IO.Path]::GetDirectoryName($exePath)
$appProc = [System.Diagnostics.Process]::Start($psi)
$jobs = @()

try {

Write-Host "Launched Wrenone Watts PID: $($appProc.Id)"
Start-Sleep -Seconds 4

# Check window existence
$topProc = Get-Process -Id $appProc.Id -ErrorAction SilentlyContinue
if (!$topProc) {
    Write-Host "FATAL: Wrenone Watts process exited immediately!"
    exit 1
}

Write-Host "Wrenone Watts running. MainWindowHandle: 0x$($topProc.MainWindowHandle.ToString('X'))"

# Function to sample system metrics
function Get-SystemMetrics {
    $cpu = (Get-Counter "\Processor(_Total)\% Processor Time").CounterSamples[0].CookedValue
    $availMb = (Get-Counter "\Memory\Available MBytes").CounterSamples[0].CookedValue
    $os = Get-CimInstance Win32_OperatingSystem
    $totalMb = [Math]::Round($os.TotalVisibleMemorySize / 1024, 0)
    $usedMb = $totalMb - $availMb
    $usedPct = ($usedMb / $totalMb) * 100

    $pm = Get-Process WrenoneWatts -ErrorAction SilentlyContinue
    $pmCpu = if ($pm) { $pm.CPU } else { 0 }
    $pmWs = if ($pm) { [Math]::Round($pm.WorkingSet64 / 1MB, 1) } else { 0 }

    return [PSCustomObject]@{
        SystemCpu = [Math]::Round($cpu, 1)
        AvailableMemMb = [Math]::Round($availMb, 0)
        UsedMemPct = [Math]::Round($usedPct, 1)
        AppCpu = [Math]::Round($pmCpu, 2)
        AppWorkingSetMb = $pmWs
    }
}

# 1. PHASE A: IDLE BASELINE (10 seconds)
Write-Host "`n--- PHASE A: IDLE BASELINE SAMPLING (10s) ---"
$idleSamples = @()
for ($i = 0; $i -lt 5; $i++) {
    Start-Sleep -Seconds 2
    $m = Get-SystemMetrics
    $idleSamples += $m
    Write-Host "  Sample $($i+1): SysCPU=$($m.SystemCpu)%, SysRAM=$($m.UsedMemPct)%, AppWS=$($m.AppWorkingSetMb) MB, AppCPU=$($m.AppCpu)s"
}
$avgIdleSysCpu = ($idleSamples | Measure-Object -Property SystemCpu -Average).Average
$avgIdleAppWs = ($idleSamples | Measure-Object -Property AppWorkingSetMb -Average).Average

# 2. PHASE B: CONTROLLED CPU LOAD (15 seconds)
Write-Host "`n--- PHASE B: APPLYING CONTROLLED MULTI-THREADED CPU LOAD ---"
$jobScript = {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 15000) {
        $x = 0
        for ($j = 0; $j -lt 100000; $j++) { $x += [Math]::Sqrt($j) }
    }
}

$coreCount = [Environment]::ProcessorCount
$jobCount = [Math]::Min(8, $coreCount)
Write-Host "Spawning $jobCount worker stress jobs for 15 seconds..."
$jobs = @()
for ($j = 0; $j -lt $jobCount; $j++) {
    $jobs += Start-Job -ScriptBlock $jobScript
}

$loadSamples = @()
for ($i = 0; $i -lt 5; $i++) {
    Start-Sleep -Seconds 2
    $m = Get-SystemMetrics
    $loadSamples += $m
    Write-Host "  Load Sample $($i+1): SysCPU=$($m.SystemCpu)%, SysRAM=$($m.UsedMemPct)%, AppWS=$($m.AppWorkingSetMb) MB, AppCPU=$($m.AppCpu)s"
}

# Wait for jobs to complete and clean up
$jobs | Wait-Job -Timeout 10 | Out-Null
$jobs | Remove-Job -Force

$avgLoadSysCpu = ($loadSamples | Measure-Object -Property SystemCpu -Average).Average
$avgLoadAppWs = ($loadSamples | Measure-Object -Property AppWorkingSetMb -Average).Average

# 3. PHASE C: RETURN TO IDLE COOLDOWN (10 seconds)
Write-Host "`n--- PHASE C: RETURN TO IDLE COOLDOWN SAMPLING ---"
$cooldownSamples = @()
for ($i = 0; $i -lt 5; $i++) {
    Start-Sleep -Seconds 2
    $m = Get-SystemMetrics
    $cooldownSamples += $m
    Write-Host "  Cooldown Sample $($i+1): SysCPU=$($m.SystemCpu)%, SysRAM=$($m.UsedMemPct)%, AppWS=$($m.AppWorkingSetMb) MB, AppCPU=$($m.AppCpu)s"
}
$avgCoolSysCpu = ($cooldownSamples | Measure-Object -Property SystemCpu -Average).Average

# 4. MEASURE APP CPU USAGE PERCENTAGE OVER 5 SECONDS
Write-Host "`n--- MEASURING WRENONE WATTS STEADY-STATE CPU USAGE ---"
$pm1 = Get-Process WrenoneWatts -ErrorAction SilentlyContinue
$t1 = [DateTime]::UtcNow
$cpu1 = $pm1.TotalProcessorTime.TotalMilliseconds
Start-Sleep -Seconds 5
$pm2 = Get-Process WrenoneWatts -ErrorAction SilentlyContinue
$t2 = [DateTime]::UtcNow
$cpu2 = $pm2.TotalProcessorTime.TotalMilliseconds

$elapsedMs = ($t2 - $t1).TotalMilliseconds
$cpuDeltaMs = $cpu2 - $cpu1
$appCpuPercent = [Math]::Round(($cpuDeltaMs / ($elapsedMs * [Environment]::ProcessorCount)) * 100.0, 2)
Write-Host "Wrenone Watts Measured CPU Utilization: $appCpuPercent% (Target: < 2.0%)"
Write-Host "Wrenone Watts Final WorkingSet RAM:     $([Math]::Round($pm2.WorkingSet64 / 1MB, 1)) MB"

# Stop Wrenone Watts gracefully
$appProc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 2
if (!$appProc.HasExited) {
    $appProc.Kill()
}

Write-Host "`n========================================================="
Write-Host " SUMMARY OF EMPIRICAL MEASUREMENTS"
Write-Host "========================================================="
Write-Host "Idle Baseline System CPU:     $([Math]::Round($avgIdleSysCpu, 1))%"
Write-Host "Under Load System CPU:        $([Math]::Round($avgLoadSysCpu, 1))%"
Write-Host "Cooldown System CPU:          $([Math]::Round($avgCoolSysCpu, 1))%"
Write-Host "Wrenone Watts Idle WorkingSet: $([Math]::Round($avgIdleAppWs, 1)) MB"
Write-Host "Wrenone Watts Load WorkingSet: $([Math]::Round($avgLoadAppWs, 1)) MB"
Write-Host "Wrenone Watts Active CPU %:    $appCpuPercent%"
Write-Host "========================================================="
}
finally {
    if ($jobs -and $jobs.Count -gt 0) {
        $jobs | Stop-Job -ErrorAction SilentlyContinue
        $jobs | Remove-Job -Force -ErrorAction SilentlyContinue
    }
    if ($appProc -and -not $appProc.HasExited) {
        try { $appProc.CloseMainWindow() | Out-Null } catch { }
        Start-Sleep -Milliseconds 500
        if (-not $appProc.HasExited) {
            try { $appProc.Kill() } catch { }
        }
    }
}
