using System.Diagnostics;
using System.Management;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class GpuService : IGpuService
{
    private readonly ILogger<GpuService> _logger;
    private readonly IHardwareMonitorBridge _hardwareMonitor;
    private readonly object _lock = new();
    private bool _isDisposed;

    private string _gpuName = "GPU";
    private string _driverVersion = string.Empty;
    private ulong _vramTotalBytes;
    private double _nominalTdpWatts = 120.0;
    private bool _isIntegrated;

    private readonly Dictionary<string, PerformanceCounter> _engine3DCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PerformanceCounter> _engineComputeCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PerformanceCounter> _engineVideoCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PerformanceCounter> _engineCopyCounters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PerformanceCounter> _vramCounters = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastCounterRefresh = DateTime.MinValue;

    public GpuService(ILogger<GpuService> logger, IHardwareMonitorBridge hardwareMonitor)
    {
        _logger = logger;
        _hardwareMonitor = hardwareMonitor;
        InitializeGpuInfo();
    }

    private void InitializeGpuInfo()
    {
        try
        {
            // Prefer discrete GPU over Basic Render or secondary integrated GPU
            string? bestDiscreteName = null;
            string bestDiscreteDriver = string.Empty;
            ulong bestDiscreteRam = 0;

            string? fallbackName = null;
            string fallbackDriver = string.Empty;
            ulong fallbackRam = 0;

            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, AdapterRAM FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(name)) continue;
                if (name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Remote Desktop", StringComparison.OrdinalIgnoreCase))
                    continue;

                var drv = obj["DriverVersion"]?.ToString() ?? string.Empty;
                var ram = Convert.ToUInt64(obj["AdapterRAM"] ?? 0);

                if (!HardwareTdpHelper.IsIntegratedGpu(name, ram))
                {
                    if (bestDiscreteName == null || ram >= bestDiscreteRam)
                    {
                        bestDiscreteName = name;
                        bestDiscreteDriver = drv;
                        bestDiscreteRam = ram;
                    }
                }
                else if (fallbackName == null)
                {
                    fallbackName = name;
                    fallbackDriver = drv;
                    fallbackRam = ram;
                }
            }

            if (bestDiscreteName != null)
            {
                _gpuName = bestDiscreteName;
                _driverVersion = bestDiscreteDriver;
                _vramTotalBytes = bestDiscreteRam;
            }
            else if (fallbackName != null)
            {
                _gpuName = fallbackName;
                _driverVersion = fallbackDriver;
                _vramTotalBytes = fallbackRam;
            }

            // Cross-check name & true 64-bit VRAM capacity via LibreHardwareMonitor vendor API (avoids 4GB WMI uint32 cap)
            var hwName = _hardwareMonitor.GetPrimaryGpuName();
            if (!string.IsNullOrWhiteSpace(hwName) && (string.IsNullOrEmpty(_gpuName) || _gpuName == "GPU"))
            {
                _gpuName = hwName;
            }

            var (_, hwTotal) = _hardwareMonitor.GetGpuVramBytes();
            if (hwTotal.HasValue && hwTotal.Value > 0)
            {
                _vramTotalBytes = hwTotal.Value;
            }

            _isIntegrated = HardwareTdpHelper.IsIntegratedGpu(_gpuName, _vramTotalBytes);
            _nominalTdpWatts = HardwareTdpHelper.InferGpuTdpWatts(_gpuName, _vramTotalBytes);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read WMI GPU adapter details.");
        }

        RefreshGpuCounters();
    }

    private void DisposeEngineCounters()
    {
        foreach (var c in _engine3DCounters.Values) c.Dispose();
        _engine3DCounters.Clear();
        foreach (var c in _engineComputeCounters.Values) c.Dispose();
        _engineComputeCounters.Clear();
        foreach (var c in _engineVideoCounters.Values) c.Dispose();
        _engineVideoCounters.Clear();
        foreach (var c in _engineCopyCounters.Values) c.Dispose();
        _engineCopyCounters.Clear();
        foreach (var c in _vramCounters.Values) c.Dispose();
        _vramCounters.Clear();
    }

    private static void PruneMissingCounters(Dictionary<string, PerformanceCounter> counters, HashSet<string> activeInstances)
    {
        List<string>? toRemove = null;
        foreach (var key in counters.Keys)
        {
            if (!activeInstances.Contains(key))
            {
                toRemove ??= new List<string>();
                toRemove.Add(key);
            }
        }
        if (toRemove != null)
        {
            foreach (var key in toRemove)
            {
                counters[key].Dispose();
                counters.Remove(key);
            }
        }
    }

    private void RefreshGpuCounters()
    {
        try
        {
            if (PerformanceCounterCategory.Exists("GPU Engine"))
            {
                var cat = new PerformanceCounterCategory("GPU Engine");
                var instances = cat.GetInstanceNames();
                var activeEngineInstances = new HashSet<string>(instances, StringComparer.OrdinalIgnoreCase);

                PruneMissingCounters(_engine3DCounters, activeEngineInstances);
                PruneMissingCounters(_engineComputeCounters, activeEngineInstances);
                PruneMissingCounters(_engineVideoCounters, activeEngineInstances);
                PruneMissingCounters(_engineCopyCounters, activeEngineInstances);

                foreach (var inst in instances)
                {
                    try
                    {
                        Dictionary<string, PerformanceCounter>? targetGroup = null;
                        if (inst.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) ||
                            inst.Contains("engtype_VR", StringComparison.OrdinalIgnoreCase))
                        {
                            targetGroup = _engine3DCounters;
                        }
                        else if (inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase) ||
                                 inst.Contains("engtype_Cuda", StringComparison.OrdinalIgnoreCase))
                        {
                            targetGroup = _engineComputeCounters;
                        }
                        else if (inst.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase) ||
                                 inst.Contains("engtype_VideoEncode", StringComparison.OrdinalIgnoreCase) ||
                                 inst.Contains("engtype_VideoProcessing", StringComparison.OrdinalIgnoreCase))
                        {
                            targetGroup = _engineVideoCounters;
                        }
                        else if (inst.Contains("engtype_Copy", StringComparison.OrdinalIgnoreCase))
                        {
                            targetGroup = _engineCopyCounters;
                        }

                        // Only create & prime newly discovered instances so active counters never drop to 0%
                        if (targetGroup != null && !targetGroup.ContainsKey(inst))
                        {
                            var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                            pc.NextValue();
                            targetGroup[inst] = pc;
                        }
                    }
                    catch { }
                }
            }

            if (PerformanceCounterCategory.Exists("GPU Adapter Memory"))
            {
                var cat = new PerformanceCounterCategory("GPU Adapter Memory");
                var instances = cat.GetInstanceNames();
                var activeVramInstances = new HashSet<string>(instances, StringComparer.OrdinalIgnoreCase);

                PruneMissingCounters(_vramCounters, activeVramInstances);

                foreach (var inst in instances)
                {
                    try
                    {
                        if (!_vramCounters.ContainsKey(inst))
                        {
                            var pc = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", inst, true);
                            pc.NextValue();
                            _vramCounters[inst] = pc;
                        }
                    }
                    catch { }
                }
            }

            _lastCounterRefresh = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Failed to refresh GPU performance counters.");
        }
    }

    private static double SampleCounterGroup(
        Dictionary<string, PerformanceCounter> counters,
        double enginePowerWeight,
        Dictionary<int, double> perPidPercent,
        Dictionary<int, double> perPidWeighted)
    {
        double sum = 0.0;
        foreach (var kvp in counters)
        {
            try
            {
                float val = kvp.Value.NextValue();
                if (float.IsFinite(val) && val > 0)
                {
                    sum += val;
                    if (PowerMathHelper.TryParsePidFromGpuCounterInstance(kvp.Key, out int pid))
                    {
                        perPidPercent[pid] = perPidPercent.TryGetValue(pid, out double curPct)
                            ? curPct + val
                            : val;
                        perPidWeighted[pid] = perPidWeighted.TryGetValue(pid, out double curWeight)
                            ? curWeight + (val * enginePowerWeight)
                            : (val * enginePowerWeight);
                    }
                }
            }
            catch { }
        }
        return double.IsFinite(sum) ? Math.Clamp(sum, 0.0, 100.0) : 0.0;
    }

    public GpuSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_isDisposed) return new GpuSnapshot();

            if ((DateTime.UtcNow - _lastCounterRefresh).TotalSeconds > 30)
            {
                RefreshGpuCounters();
            }

            var perPidGpuPct = new Dictionary<int, double>();
            var perPidWeighted = new Dictionary<int, double>();

            double util3D = SampleCounterGroup(_engine3DCounters, 1.0, perPidGpuPct, perPidWeighted);
            double utilCompute = SampleCounterGroup(_engineComputeCounters, 1.0, perPidGpuPct, perPidWeighted);
            double utilVideo = SampleCounterGroup(_engineVideoCounters, 0.35, perPidGpuPct, perPidWeighted);
            double utilCopy = SampleCounterGroup(_engineCopyCounters, 0.20, perPidGpuPct, perPidWeighted);

            foreach (int pid in perPidGpuPct.Keys.ToList())
            {
                perPidGpuPct[pid] = Math.Round(Math.Clamp(perPidGpuPct[pid], 0.0, 100.0), 1);
            }

            // Match Windows 11 Task Manager + NVML/ADL: overall GPU utilization is MAX across active engine classes and vendor core load
            double pdhMax = Math.Max(Math.Max(util3D, utilCompute), Math.Max(utilVideo, utilCopy));
            double? rawHwLoad = _hardwareMonitor.GetGpuCoreLoadPercent();
            double hwLoad = rawHwLoad.HasValue && double.IsFinite(rawHwLoad.Value) ? rawHwLoad.Value : 0.0;
            double overallUtilization = Math.Clamp(Math.Max(pdhMax, hwLoad), 0.0, 100.0);

            // If vendor driver reports compute/3D load that PDH missed (e.g. direct CUDA compute context), reflect it on Compute/3D
            if (hwLoad > pdhMax + 2.0 && util3D < 1.0 && utilCompute < 1.0)
            {
                util3D = hwLoad;
            }

            ulong vramUsed = 0;
            foreach (var counter in _vramCounters.Values)
            {
                try
                {
                    float val = counter.NextValue();
                    if (float.IsFinite(val) && val > 0)
                    {
                        vramUsed += (ulong)val;
                    }
                }
                catch { }
            }

            var (hwUsed, hwTotal) = _hardwareMonitor.GetGpuVramBytes();
            if (hwTotal.HasValue && hwTotal.Value > 0 && (_vramTotalBytes == 0 || _vramTotalBytes >= 4293918720UL))
            {
                _vramTotalBytes = hwTotal.Value;
                _nominalTdpWatts = HardwareTdpHelper.InferGpuTdpWatts(_gpuName, _vramTotalBytes);
            }

            if (hwUsed.HasValue && hwUsed.Value > 0)
            {
                vramUsed = hwUsed.Value;
            }

            return new GpuSnapshot
            {
                Name = _gpuName,
                DriverVersion = _driverVersion,
                UtilizationPercent = overallUtilization,
                Engine3DPercent = Math.Round(util3D, 1),
                EngineComputePercent = Math.Round(utilCompute, 1),
                EngineVideoPercent = Math.Round(utilVideo, 1),
                EngineCopyPercent = Math.Round(utilCopy, 1),
                VramUsedBytes = vramUsed,
                VramTotalBytes = _vramTotalBytes,
                TemperatureCelsius = _hardwareMonitor.GetGpuTemperature(),
                CoreClockMhz = _hardwareMonitor.GetGpuCoreClock(),
                MemoryClockMhz = _hardwareMonitor.GetGpuMemoryClock(),
                FanSpeedPercent = _hardwareMonitor.GetGpuFanSpeed(),
                PowerWatts = _hardwareMonitor.GetGpuPowerWatts(),
                NominalTdpWatts = _nominalTdpWatts,
                IsIntegrated = _isIntegrated,
                ProcessGpuPercent = perPidGpuPct,
                ProcessGpuWeightedLoad = perPidWeighted
            };
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            DisposeEngineCounters();
        }
        GC.SuppressFinalize(this);
    }
}
