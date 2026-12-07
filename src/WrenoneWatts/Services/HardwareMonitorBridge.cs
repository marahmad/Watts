using System.Management;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class HardwareMonitorBridge : IHardwareMonitorBridge
{
    private readonly ILogger<HardwareMonitorBridge> _logger;
    private readonly Computer? _computer;
    private readonly object _lock = new();
    private bool _isOpen;
    private bool _isDisposed;
    private bool _brightnessUnsupported;
    private double? _cachedBrightnessPercent;
    private DateTime _lastBrightnessPollUtc = DateTime.MinValue;
    private volatile bool _throttleDiscreteGpuPolling;
    private int _gpuThrottleTick;

    public HardwareMonitorBridge(ILogger<HardwareMonitorBridge> logger)
    {
        _logger = logger;
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsNetworkEnabled = false,
                IsStorageEnabled = true,
                IsPsuEnabled = true,
                IsBatteryEnabled = true,
                IsPowerMonitorEnabled = true
            };
            _computer.Open();
            _isOpen = true;
            _logger.LogInformation("LibreHardwareMonitor initialized successfully.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open LibreHardwareMonitor (likely non-elevated or unsupported platform).");
            _isOpen = false;
        }
    }

    public void SetDiscreteGpuIdleSleepHint(bool allowLowPowerThrottle)
    {
        _throttleDiscreteGpuPolling = allowLowPowerThrottle;
    }

    public void Update()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return;

            bool pollDiscreteThisTick = !_throttleDiscreteGpuPolling || ((_gpuThrottleTick++ % 15) == 0);
            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    bool isDiscreteGpu = IsGpuHardware(hardware) &&
                        (hardware.HardwareType == HardwareType.GpuNvidia || !HardwareTdpHelper.IsIntegratedGpu(hardware.Name));
                    if (isDiscreteGpu && !pollDiscreteThisTick)
                    {
                        continue;
                    }

                    hardware.Update();
                    foreach (var subHardware in hardware.SubHardware)
                    {
                        subHardware.Update();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Error updating hardware monitor sensors.");
            }
        }
    }

    private static bool IsGpuHardware(IHardware hw) =>
        hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    /// <summary>
    /// Selects the primary display/compute GPU, prioritizing discrete PCIe GPUs over integrated SoC GPUs
    /// so hybrid Ryzen/Intel + RTX/Radeon systems never shadow the discrete GPU.
    /// Must be called under _lock.
    /// </summary>
    private IHardware? SelectPrimaryGpu()
    {
        if (_isDisposed || !_isOpen || _computer == null) return null;

        var gpus = _computer.Hardware.Where(IsGpuHardware).ToList();
        if (gpus.Count == 0) return null;
        if (gpus.Count == 1) return gpus[0];

        // Prefer NVIDIA discrete first, then non-integrated AMD/Intel Arc discrete
        var discreteNvidia = gpus.FirstOrDefault(g => g.HardwareType == HardwareType.GpuNvidia);
        if (discreteNvidia != null) return discreteNvidia;

        var discreteOther = gpus.FirstOrDefault(g => !HardwareTdpHelper.IsIntegratedGpu(g.Name));
        return discreteOther ?? gpus[0];
    }

    public string? GetPrimaryGpuName()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;
            try
            {
                return SelectPrimaryGpu()?.Name;
            }
            catch
            {
                return null;
            }
        }
    }

    public double? GetCpuTemperature()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType != HardwareType.Cpu) continue;

                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.SensorType == SensorType.Temperature &&
                            sensor.Value.HasValue && float.IsFinite(sensor.Value.Value) &&
                            sensor.Value.Value > 5.0f && sensor.Value.Value < 130.0f)
                        {
                            if (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Contains("Core (Tctl", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Contains("CCD1", StringComparison.OrdinalIgnoreCase))
                            {
                                return sensor.Value.Value;
                            }
                        }
                    }

                    var fallback = hardware.Sensors.FirstOrDefault(s =>
                        s.SensorType == SensorType.Temperature &&
                        s.Value.HasValue && float.IsFinite(s.Value.Value) &&
                        s.Value.Value > 5.0f && s.Value.Value < 130.0f);
                    if (fallback?.Value != null) return fallback.Value.Value;
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetCpuCoreClock()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType != HardwareType.Cpu) continue;

                    // Prefer explicit average sensor if available
                    var avgSensor = hardware.Sensors.FirstOrDefault(s =>
                        s.SensorType == SensorType.Clock &&
                        s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 100.0f &&
                        s.Name.Contains("Average", StringComparison.OrdinalIgnoreCase));
                    if (avgSensor?.Value != null) return avgSensor.Value.Value;

                    // Otherwise average all active core clock sensors (excluding bus clock ~100 MHz)
                    var coreClocks = hardware.Sensors
                        .Where(s => s.SensorType == SensorType.Clock &&
                                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 300.0f &&
                                    !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase) &&
                                    s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        .Select(s => (double)s.Value!.Value)
                        .ToList();

                    if (coreClocks.Count > 0)
                    {
                        return coreClocks.Average();
                    }
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetCpuPeakCoreClock()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType != HardwareType.Cpu) continue;

                    var coreClocks = hardware.Sensors
                        .Where(s => s.SensorType == SensorType.Clock &&
                                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 300.0f &&
                                    !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase) &&
                                    s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                        .Select(s => (double)s.Value!.Value)
                        .ToList();

                    if (coreClocks.Count > 0)
                    {
                        return coreClocks.Max();
                    }
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetGpuTemperature()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return null;

                var preferred = gpu.Sensors.FirstOrDefault(s =>
                    s.SensorType == SensorType.Temperature &&
                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0 &&
                    s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase));
                if (preferred?.Value != null) return preferred.Value.Value;

                var sensor = gpu.Sensors.FirstOrDefault(s =>
                    s.SensorType == SensorType.Temperature &&
                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0 &&
                    (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                     s.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase)));

                return sensor?.Value;
            }
            catch
            {
                return null;
            }
        }
    }

    public double? GetGpuCoreClock()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return null;

                var sensor = gpu.Sensors.FirstOrDefault(s =>
                    s.SensorType == SensorType.Clock &&
                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value >= 0 &&
                    s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase));

                return sensor?.Value;
            }
            catch
            {
                return null;
            }
        }
    }

    public double? GetGpuMemoryClock()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return null;

                var sensor = gpu.Sensors.FirstOrDefault(s =>
                    s.SensorType == SensorType.Clock &&
                    s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value >= 0 &&
                    s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase));

                return sensor?.Value;
            }
            catch
            {
                return null;
            }
        }
    }

    public double? GetGpuFanSpeed()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return null;

                var sensor = gpu.Sensors.FirstOrDefault(s =>
                    s.Value.HasValue && float.IsFinite(s.Value.Value) &&
                    (s.SensorType == SensorType.Control ||
                     (s.SensorType == SensorType.Level && s.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase))));

                return sensor?.Value;
            }
            catch
            {
                return null;
            }
        }
    }

    public double? GetGpuCoreLoadPercent()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return null;

                var loadSensors = gpu.Sensors
                    .Where(s => s.SensorType == SensorType.Load &&
                                s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value >= 0 &&
                                !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase) &&
                                !s.Name.Contains("Board Power", StringComparison.OrdinalIgnoreCase))
                    .Select(s => (double)s.Value!.Value)
                    .ToList();

                if (loadSensors.Count > 0)
                {
                    return Math.Clamp(loadSensors.Max(), 0.0, 100.0);
                }
            }
            catch { }

            return null;
        }
    }

    private static double? ReadGpuPowerSensor(IHardware gpu)
    {
        var powerSensors = gpu.Sensors
            .Where(s => s.SensorType == SensorType.Power && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0.5f)
            .ToList();

        if (powerSensors.Count == 0) return null;

        var preferred = powerSensors.FirstOrDefault(s =>
            s.Name.Contains("Board", StringComparison.OrdinalIgnoreCase) ||
            s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) ||
            s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
            s.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase));

        return preferred?.Value ?? powerSensors[0].Value!.Value;
    }

    public double? GetGpuPowerWatts()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var primary = SelectPrimaryGpu();
                if (primary == null) return null;
                return ReadGpuPowerSensor(primary);
            }
            catch { }

            return null;
        }
    }

    public (double? powerWatts, string? gpuName, bool isIntegrated) GetSecondaryGpuTelemetry()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return (null, null, false);

            try
            {
                var primary = SelectPrimaryGpu();
                var secondaries = _computer.Hardware
                    .Where(h => IsGpuHardware(h) && !ReferenceEquals(h, primary))
                    .ToList();

                if (secondaries.Count == 0) return (null, null, false);

                double totalSecWatts = 0.0;
                bool anyFound = false;
                string? firstSecName = null;
                bool allIntegrated = true;

                foreach (var sec in secondaries)
                {
                    bool secInt = sec.HardwareType != HardwareType.GpuNvidia && HardwareTdpHelper.IsIntegratedGpu(sec.Name);
                    if (!secInt) allIntegrated = false;

                    double? w = ReadGpuPowerSensor(sec);
                    if (w.HasValue && w.Value > 0.5)
                    {
                        totalSecWatts += w.Value;
                        firstSecName ??= sec.Name;
                        anyFound = true;
                    }
                }

                if (anyFound)
                {
                    return (Math.Round(totalSecWatts, 1), firstSecName, allIntegrated);
                }
            }
            catch { }

            return (null, null, false);
        }
    }

    public (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return (null, null);

            try
            {
                var gpu = SelectPrimaryGpu();
                if (gpu == null) return (null, null);

                ulong? total = null;
                ulong? used = null;

                foreach (var s in gpu.Sensors)
                {
                    if (s.SensorType == SensorType.SmallData && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value >= 0)
                    {
                        if (s.Name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase) && s.Value.Value > 0)
                        {
                            total = (ulong)(s.Value.Value * 1024.0 * 1024.0);
                        }
                        else if ((s.Name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase) ||
                                  s.Name.Equals("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase)) && s.Value.Value >= 0)
                        {
                            used = (ulong)(s.Value.Value * 1024.0 * 1024.0);
                        }
                    }
                }

                if (total.HasValue || used.HasValue) return (used, total);
            }
            catch { }

            return (null, null);
        }
    }

    public double? GetCpuPowerWatts()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType != HardwareType.Cpu) continue;

                    var powerSensors = hardware.Sensors
                        .Where(s => s.SensorType == SensorType.Power && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0)
                        .ToList();

                    if (powerSensors.Count > 0)
                    {
                        var preferred = powerSensors.FirstOrDefault(s =>
                            s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains("PPT", StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase));

                        if (preferred != null) return preferred.Value!.Value;

                        double subSum = powerSensors
                            .Where(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("SoC", StringComparison.OrdinalIgnoreCase))
                            .Sum(s => s.Value!.Value);

                        if (subSum > 0) return subSum;

                        return powerSensors[0].Value!.Value;
                    }
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetMotherboardPowerWatts()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType == HardwareType.Motherboard)
                    {
                        var powerSensor = hardware.Sensors.FirstOrDefault(s =>
                            s.SensorType == SensorType.Power && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0);
                        if (powerSensor != null) return powerSensor.Value!.Value;

                        foreach (var sub in hardware.SubHardware)
                        {
                            var subSensor = sub.Sensors.FirstOrDefault(s =>
                                s.SensorType == SensorType.Power && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0);
                            if (subSensor != null) return subSensor.Value!.Value;
                        }
                    }
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetMemoryPowerWatts()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    var dramSensor = hardware.Sensors.FirstOrDefault(s =>
                        s.SensorType == SensorType.Power &&
                        s.Name.Contains("DRAM", StringComparison.OrdinalIgnoreCase) &&
                        s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 0);

                    if (dramSensor != null) return dramSensor.Value!.Value;
                }
            }
            catch { }

            return null;
        }
    }

    public double? GetChassisFanSpeedPercent()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return null;

            try
            {
                var dutySamples = new List<double>();
                var rpmSamples = new List<double>();

                void InspectHardware(IHardware hw)
                {
                    foreach (var s in hw.Sensors)
                    {
                        if (!s.Value.HasValue || !float.IsFinite(s.Value.Value)) continue;
                        if (s.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase) ||
                            s.Name.Contains("AIO", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (s.SensorType == SensorType.Control && s.Value.Value >= 5.0f && s.Value.Value <= 100.0f)
                        {
                            dutySamples.Add(s.Value.Value);
                        }
                        else if (s.SensorType == SensorType.Fan && s.Value.Value > 100.0f && s.Value.Value < 10000.0f)
                        {
                            rpmSamples.Add(Math.Clamp((s.Value.Value / 1800.0) * 100.0, 20.0, 100.0));
                        }
                    }
                }

                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType is HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.Cooler or HardwareType.EmbeddedController)
                    {
                        InspectHardware(hardware);
                        foreach (var sub in hardware.SubHardware)
                        {
                            InspectHardware(sub);
                        }
                    }
                }

                if (dutySamples.Count > 0) return Math.Round(dutySamples.Average(), 1);
                if (rpmSamples.Count > 0) return Math.Round(rpmSamples.Average(), 1);
            }
            catch { }

            return null;
        }
    }

    public (double? acInputWatts, double? dcOutputWatts, double? efficiencyPercent, string? psuName) GetDigitalPsuTelemetry()
    {
        lock (_lock)
        {
            if (_isDisposed || !_isOpen || _computer == null) return (null, null, null, null);

            try
            {
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType is not (HardwareType.Psu or HardwareType.PowerMonitor))
                        continue;

                    var sensors = hardware.Sensors
                        .Concat(hardware.SubHardware.SelectMany(sh => sh.Sensors))
                        .ToList();

                    double? acIn = null;
                    double? dcOut = null;
                    double? eff = null;

                    foreach (var s in sensors)
                    {
                        if (!s.Value.HasValue || !float.IsFinite(s.Value.Value)) continue;

                        if (s.SensorType == SensorType.Power && s.Value.Value > 3.0f)
                        {
                            if (s.Name.Contains("In", StringComparison.OrdinalIgnoreCase) ||
                                s.Name.Contains("AC", StringComparison.OrdinalIgnoreCase) ||
                                s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                            {
                                acIn ??= s.Value.Value;
                            }
                            else if (s.Name.Contains("Out", StringComparison.OrdinalIgnoreCase) ||
                                     s.Name.Contains("DC", StringComparison.OrdinalIgnoreCase))
                            {
                                dcOut ??= s.Value.Value;
                            }
                        }
                        else if (s.SensorType is SensorType.Factor or SensorType.Level &&
                                 s.Name.Contains("Efficiency", StringComparison.OrdinalIgnoreCase) &&
                                 s.Value.Value > 30.0f && s.Value.Value <= 100.0f)
                        {
                            eff ??= s.Value.Value;
                        }
                    }

                    // Secondary fallback for external power monitors reporting a single unnamed power reading
                    if (!acIn.HasValue && hardware.HardwareType == HardwareType.PowerMonitor)
                    {
                        var anyPower = sensors.FirstOrDefault(s =>
                            s.SensorType == SensorType.Power && s.Value.HasValue && float.IsFinite(s.Value.Value) && s.Value.Value > 3.0f);
                        if (anyPower?.Value != null)
                        {
                            acIn = anyPower.Value.Value;
                        }
                    }

                    if (acIn.HasValue || dcOut.HasValue)
                    {
                        if (!eff.HasValue && acIn.HasValue && acIn.Value > 5.0 && dcOut.HasValue && dcOut.Value > 1.0)
                        {
                            eff = Math.Round(Math.Clamp((dcOut.Value / acIn.Value) * 100.0, 50.0, 99.0), 1);
                        }
                        return (acIn, dcOut, eff, hardware.Name);
                    }
                }
            }
            catch { }

            return (null, null, null, null);
        }
    }

    public double? GetLaptopBrightnessPercent()
    {
        lock (_lock)
        {
            if (_isDisposed || _brightnessUnsupported) return null;

            if ((DateTime.UtcNow - _lastBrightnessPollUtc).TotalSeconds < 3.0)
            {
                return _cachedBrightnessPercent;
            }
            _lastBrightnessPollUtc = DateTime.UtcNow;

            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["CurrentBrightness"] != null)
                    {
                        double pct = Math.Clamp(Convert.ToDouble(obj["CurrentBrightness"]), 0.0, 100.0);
                        _cachedBrightnessPercent = pct;
                        return pct;
                    }
                }
                _brightnessUnsupported = true;
            }
            catch
            {
                // Desktop external displays typically lack WmiMonitorBrightness; cache unsupported to avoid polling overhead
                _brightnessUnsupported = true;
            }

            _cachedBrightnessPercent = null;
            return null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;

            if (_isOpen && _computer != null)
            {
                try
                {
                    _computer.Close();
                }
                catch { }
                _isOpen = false;
            }
        }
        GC.SuppressFinalize(this);
    }
}
