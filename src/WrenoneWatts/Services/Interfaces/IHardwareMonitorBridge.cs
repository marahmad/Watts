namespace WrenoneWatts.Services.Interfaces;

public interface IHardwareMonitorBridge : IDisposable
{
    void Update();
    double? GetCpuTemperature();
    double? GetGpuTemperature();
    double? GetCpuCoreClock();
    double? GetCpuPeakCoreClock() => GetCpuCoreClock();
    double? GetGpuCoreClock();
    double? GetGpuMemoryClock();
    double? GetGpuFanSpeed();
    double? GetGpuPowerWatts();
    double? GetGpuCoreLoadPercent() => null;
    string? GetPrimaryGpuName() => null;
    double? GetCpuPowerWatts();
    (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes();
    double? GetMotherboardPowerWatts();
    double? GetMemoryPowerWatts();
    double? GetChassisFanSpeedPercent() => null;
    (double? acInputWatts, double? dcOutputWatts, double? efficiencyPercent, string? psuName) GetDigitalPsuTelemetry() => (null, null, null, null);
    double? GetLaptopBrightnessPercent() => null;
    (double? powerWatts, string? gpuName, bool isIntegrated) GetSecondaryGpuTelemetry() => (null, null, false);
    void SetDiscreteGpuIdleSleepHint(bool allowLowPowerThrottle) { }
}
