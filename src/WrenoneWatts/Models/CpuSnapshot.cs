namespace WrenoneWatts.Models;

public record CpuSnapshot
{
    public double TotalUsagePercent { get; init; }
    public double[] CoreUsagePercents { get; init; } = Array.Empty<double>();
    public double[] CorePowerWatts { get; init; } = Array.Empty<double>();
    public double? EmiPackagePowerWatts { get; init; }
    public double? EmiIntervalEnergyWh { get; init; }
    public double? EmiDramPowerWatts { get; init; }
    public double? SocUncorePowerWatts { get; init; }
    public double CurrentClockGhz { get; init; }
    public double PeakClockGhz { get; init; }
    public double BaseClockGhz { get; init; }
    public double? TemperatureCelsius { get; init; }
    public int CoreCount { get; init; }
    public int LogicalProcessorCount { get; init; }
    public TimeSpan UpTime { get; init; }
    public string ProcessorName { get; init; } = string.Empty;
    public double NominalTdpWatts { get; init; } = 65.0;
    public double MaxPowerWatts { get; init; } = 88.0;
}
