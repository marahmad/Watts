using System.Diagnostics;
using System.Management;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class CpuService : ICpuService
{
    private readonly ILogger<CpuService> _logger;
    private readonly IHardwareMonitorBridge _hardwareMonitor;
    private readonly object _lock = new();
    private bool _isDisposed;

    private PerformanceCounter? _totalCounter;
    private PerformanceCounter? _frequencyCounter;
    private readonly List<PerformanceCounter> _coreCounters = new();

    // Zero-Admin Windows Kernel Energy Metering Interface (EMI) Silicon RAPL Counters
    private readonly List<(PerformanceCounter EnergyCounter, PerformanceCounter PowerCounter, long LastRawPwh, long LastTimestampTicks)> _emiPkgCounters = new();
    private readonly List<PerformanceCounter> _emiCorePowerCounters = new();
    private PerformanceCounter? _emiDramPowerCounter;

    private string _processorName = string.Empty;
    private int _coreCount;
    private int _logicalProcessorCount;
    private double _baseClockGhz;
    private double _nominalTdpWatts = 65.0;
    private double _maxPowerWatts = 88.0;

    public CpuService(ILogger<CpuService> logger, IHardwareMonitorBridge hardwareMonitor)
    {
        _logger = logger;
        _hardwareMonitor = hardwareMonitor;
        InitializeCounters();
    }

    private void InitializeCounters()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                _processorName = obj["Name"]?.ToString()?.Trim() ?? "Processor";
                _coreCount = Convert.ToInt32(obj["NumberOfCores"] ?? Environment.ProcessorCount);
                _logicalProcessorCount = Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? Environment.ProcessorCount);
                var maxClock = Convert.ToDouble(obj["MaxClockSpeed"] ?? 0);
                _baseClockGhz = maxClock > 0 ? maxClock / 1000.0 : 0.0;
                break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read WMI processor specs, using Environment defaults.");
            _processorName = "CPU";
            _coreCount = Environment.ProcessorCount;
            _logicalProcessorCount = Environment.ProcessorCount;
        }

        _nominalTdpWatts = HardwareTdpHelper.InferCpuTdpWatts(_processorName, _coreCount);
        _maxPowerWatts = HardwareTdpHelper.InferCpuMaxPowerWatts(_processorName, _coreCount);

        try
        {
            // Initialize Boost-Aware Windows Kernel APERF/MPERF % Processor Utility counters
            if (PerformanceCounterCategory.Exists("Processor Information"))
            {
                _totalCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                _totalCounter.NextValue();

                try
                {
                    _frequencyCounter = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", true);
                    _frequencyCounter.NextValue();
                }
                catch { }

                var cat = new PerformanceCounterCategory("Processor Information");
                var instanceNames = cat.GetInstanceNames()
                    .Where(n => !n.Contains("_Total", StringComparison.OrdinalIgnoreCase) && n.Contains(','))
                    .OrderBy(n =>
                    {
                        var parts = n.Split(',');
                        int socket = parts.Length > 0 && int.TryParse(parts[0], out int s) ? s : 0;
                        int idx = parts.Length > 1 && int.TryParse(parts[1], out int c) ? c : 999;
                        return (socket * 1000) + idx;
                    })
                    .ToList();

                foreach (var inst in instanceNames)
                {
                    try
                    {
                        var pc = new PerformanceCounter("Processor Information", "% Processor Utility", inst, true);
                        pc.NextValue();
                        _coreCounters.Add(pc);
                    }
                    catch { }
                }
            }

            if (_totalCounter == null && PerformanceCounterCategory.Exists("Processor"))
            {
                _totalCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                _totalCounter.NextValue();

                var cat = new PerformanceCounterCategory("Processor");
                var instances = cat.GetInstanceNames()
                    .Where(n => int.TryParse(n, out _))
                    .OrderBy(int.Parse)
                    .ToList();

                foreach (var inst in instances)
                {
                    try
                    {
                        var pc = new PerformanceCounter("Processor", "% Processor Time", inst, true);
                        pc.NextValue();
                        _coreCounters.Add(pc);
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize CPU performance counters.");
        }

        // Initialize Zero-Admin Windows Kernel EMI (Energy Meter) Silicon RAPL Accumulators
        InitializeWindowsEmiRaplCounters();
    }

    private void InitializeWindowsEmiRaplCounters()
    {
        try
        {
            if (!PerformanceCounterCategory.Exists("Energy Meter")) return;

            var emiCategory = new PerformanceCounterCategory("Energy Meter");
            var instances = emiCategory.GetInstanceNames();

            // 1. Package energy & power rails (e.g. RAPL_Package0_PKG)
            var pkgInstances = instances
                .Where(n => !n.Equals("_Total", StringComparison.OrdinalIgnoreCase) &&
                            (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase) ||
                             (n.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
                              !n.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                              !n.Contains("DRAM", StringComparison.OrdinalIgnoreCase) &&
                              !n.Contains("PP0", StringComparison.OrdinalIgnoreCase) &&
                              !n.Contains("PP1", StringComparison.OrdinalIgnoreCase))))
                .OrderBy(n => n)
                .ToList();

            long nowTicks = Stopwatch.GetTimestamp();
            foreach (var pkgInst in pkgInstances)
            {
                try
                {
                    var eCounter = new PerformanceCounter("Energy Meter", "Energy", pkgInst, true);
                    var pCounter = new PerformanceCounter("Energy Meter", "Power", pkgInst, true);
                    long initialRawPwh = eCounter.NextSample().RawValue;
                    pCounter.NextValue(); // Prime AverageCount64 delta
                    _emiPkgCounters.Add((eCounter, pCounter, initialRawPwh, nowTicks));
                }
                catch { }
            }

            // 2. Per-core silicon power rails (e.g. RAPL_Package0_Core0_CORE ... CoreN_CORE)
            var coreInstances = instances
                .Where(n => n.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                            n.EndsWith("_CORE", StringComparison.OrdinalIgnoreCase))
                .OrderBy(ExtractCoreIndex)
                .ToList();

            foreach (var coreInst in coreInstances)
            {
                try
                {
                    var cPower = new PerformanceCounter("Energy Meter", "Power", coreInst, true);
                    cPower.NextValue();
                    _emiCorePowerCounters.Add(cPower);
                }
                catch { }
            }

            // 3. DRAM RAPL rail if exposed by platform
            var dramInst = instances.FirstOrDefault(n => n.Contains("DRAM", StringComparison.OrdinalIgnoreCase));
            if (dramInst != null)
            {
                try
                {
                    _emiDramPowerCounter = new PerformanceCounter("Energy Meter", "Power", dramInst, true);
                    _emiDramPowerCounter.NextValue();
                }
                catch { }
            }

            if (_emiPkgCounters.Count > 0)
            {
                _logger.LogInformation("Initialized Windows EMI Silicon RAPL telemetry ({PkgCount} package rails, {CoreCount} physical core rails).",
                    _emiPkgCounters.Count, _emiCorePowerCounters.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Windows EMI Energy Meter counters unavailable on this platform.");
        }
    }

    private static int ExtractCoreIndex(string instanceName)
    {
        int corePos = instanceName.IndexOf("Core", StringComparison.OrdinalIgnoreCase);
        if (corePos >= 0)
        {
            int start = corePos + 4;
            int end = start;
            while (end < instanceName.Length && char.IsDigit(instanceName[end])) end++;
            if (end > start && int.TryParse(instanceName[start..end], out int idx))
            {
                return idx;
            }
        }
        return 999;
    }

    public CpuSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_isDisposed) return new CpuSnapshot();

            double totalPercent = 0.0;
            var corePercents = new double[_coreCounters.Count];

            try
            {
                if (_totalCounter != null)
                {
                    float rawTotal = _totalCounter.NextValue();
                    if (float.IsFinite(rawTotal))
                    {
                        totalPercent = Math.Clamp(rawTotal, 0.0, 100.0);
                    }
                }

                for (int i = 0; i < _coreCounters.Count; i++)
                {
                    try
                    {
                        float rawCore = _coreCounters[i].NextValue();
                        corePercents[i] = float.IsFinite(rawCore) ? Math.Clamp(rawCore, 0.0, 100.0) : 0.0;
                    }
                    catch
                    {
                        corePercents[i] = 0.0;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Error reading CPU counters.");
            }

            // Query Zero-Admin Windows EMI Silicon RAPL 64-bit picowatt-hour accumulators
            double? emiPkgWatts = null;
            double? emiIntervalWh = null;
            if (_emiPkgCounters.Count > 0)
            {
                double sumWatts = 0.0;
                double sumWh = 0.0;
                bool validPkg = false;
                long nowTicks = Stopwatch.GetTimestamp();

                for (int i = 0; i < _emiPkgCounters.Count; i++)
                {
                    var entry = _emiPkgCounters[i];
                    try
                    {
                        long rawPwh = entry.EnergyCounter.NextSample().RawValue;
                        float avgMw = entry.PowerCounter.NextValue();
                        double dtSec = (double)(nowTicks - entry.LastTimestampTicks) / Stopwatch.Frequency;
                        long deltaPwh = rawPwh - entry.LastRawPwh;

                        _emiPkgCounters[i] = (entry.EnergyCounter, entry.PowerCounter, rawPwh, nowTicks);

                        if (deltaPwh > 0 && dtSec > 0.02 && dtSec < 30.0)
                        {
                            // Exact 64-bit hardware silicon integration: 1 pWh = 1e-12 Wh = 3.6e-9 Watt-seconds
                            double deltaWh = deltaPwh * 1e-12;
                            double derivedW = (deltaWh * 3600.0) / dtSec;
                            if (double.IsFinite(derivedW) && derivedW > 0.2 && derivedW < 1000.0)
                            {
                                sumWatts += derivedW;
                                sumWh += deltaWh;
                                validPkg = true;
                                continue;
                            }
                        }

                        if (float.IsFinite(avgMw) && avgMw > 200.0f && avgMw < 1_000_000.0f)
                        {
                            sumWatts += avgMw / 1000.0;
                            validPkg = true;
                        }
                    }
                    catch { }
                }

                if (validPkg && sumWatts > 0)
                {
                    emiPkgWatts = Math.Round(sumWatts, 2);
                    if (sumWh > 0) emiIntervalWh = sumWh;
                }
            }

            var coreWatts = Array.Empty<double>();
            if (_emiCorePowerCounters.Count > 0)
            {
                coreWatts = new double[_emiCorePowerCounters.Count];
                for (int i = 0; i < _emiCorePowerCounters.Count; i++)
                {
                    try
                    {
                        double mw = _emiCorePowerCounters[i].NextValue();
                        coreWatts[i] = double.IsFinite(mw) && mw > 0 && mw < 200_000 ? Math.Round(mw / 1000.0, 2) : 0.0;
                    }
                    catch
                    {
                        coreWatts[i] = 0.0;
                    }
                }
            }

            double? emiDramWatts = null;
            if (_emiDramPowerCounter != null)
            {
                try
                {
                    double dramMw = _emiDramPowerCounter.NextValue();
                    if (double.IsFinite(dramMw) && dramMw > 50.0 && dramMw < 150_000.0)
                    {
                        emiDramWatts = Math.Round(dramMw / 1000.0, 2);
                    }
                }
                catch { }
            }

            double? socUncoreWatts = null;
            if (emiPkgWatts.HasValue && coreWatts.Length > 0)
            {
                double coreSum = coreWatts.Sum();
                if (coreSum > 0 && emiPkgWatts.Value >= coreSum)
                {
                    socUncoreWatts = Math.Round(emiPkgWatts.Value - coreSum, 2);
                }
            }

            // Dynamic clock frequency: Prioritize hardware sensors, then Windows Processor Frequency counter
            double currentClockGhz = _baseClockGhz;
            double peakClockGhz = _baseClockGhz;
            double? hwClock = _hardwareMonitor.GetCpuCoreClock();
            double? hwPeak = _hardwareMonitor.GetCpuPeakCoreClock();

            if (hwClock.HasValue && double.IsFinite(hwClock.Value) && hwClock.Value > 0)
            {
                currentClockGhz = Math.Round(hwClock.Value / 1000.0, 2);
                peakClockGhz = hwPeak.HasValue && double.IsFinite(hwPeak.Value) && hwPeak.Value > 0
                    ? Math.Round(hwPeak.Value / 1000.0, 2)
                    : currentClockGhz;
            }
            else if (_frequencyCounter != null)
            {
                try
                {
                    float freqMhz = _frequencyCounter.NextValue();
                    if (float.IsFinite(freqMhz) && freqMhz > 0)
                    {
                        currentClockGhz = Math.Round(freqMhz / 1000.0, 2);
                        peakClockGhz = currentClockGhz;
                    }
                }
                catch { }
            }

            double? temp = _hardwareMonitor.GetCpuTemperature();
            var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);

            return new CpuSnapshot
            {
                TotalUsagePercent = totalPercent,
                CoreUsagePercents = corePercents.Length > 0 ? corePercents : new[] { totalPercent },
                CorePowerWatts = coreWatts,
                EmiPackagePowerWatts = emiPkgWatts,
                EmiIntervalEnergyWh = emiIntervalWh,
                EmiDramPowerWatts = emiDramWatts,
                SocUncorePowerWatts = socUncoreWatts,
                CurrentClockGhz = currentClockGhz,
                PeakClockGhz = peakClockGhz,
                BaseClockGhz = _baseClockGhz,
                TemperatureCelsius = temp,
                CoreCount = _coreCount > 0 ? _coreCount : Environment.ProcessorCount,
                LogicalProcessorCount = _logicalProcessorCount > 0 ? _logicalProcessorCount : Environment.ProcessorCount,
                UpTime = uptime,
                ProcessorName = _processorName,
                NominalTdpWatts = _nominalTdpWatts,
                MaxPowerWatts = _maxPowerWatts
            };
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _totalCounter?.Dispose();
            _totalCounter = null;
            _frequencyCounter?.Dispose();
            _frequencyCounter = null;

            foreach (var c in _coreCounters) c.Dispose();
            _coreCounters.Clear();

            foreach (var pkg in _emiPkgCounters)
            {
                pkg.EnergyCounter.Dispose();
                pkg.PowerCounter.Dispose();
            }
            _emiPkgCounters.Clear();

            foreach (var c in _emiCorePowerCounters) c.Dispose();
            _emiCorePowerCounters.Clear();

            _emiDramPowerCounter?.Dispose();
            _emiDramPowerCounter = null;
        }
        GC.SuppressFinalize(this);
    }
}
