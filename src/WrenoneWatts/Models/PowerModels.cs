namespace WrenoneWatts.Models;

public class EnergySession
{
    public long Id { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public double TotalWattSeconds { get; set; }
    public long? CostTariffId { get; set; }
}

public class EnergyHistory
{
    public DateTime Timestamp { get; set; } // Hour/Day/Week/Month bucket
    public string Resolution { get; set; } = "Hour";
    public double EnergyConsumedWh { get; set; }
    public double CpuEnergyWh { get; set; }
    public double GpuEnergyWh { get; set; }
    public double OtherEnergyWh { get; set; }
}

public class Tariff
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public double RatePerKWh { get; set; } = 0.15;
    public string CurrencyCode { get; set; } = "USD";
    public string CurrencySymbol { get; set; } = "$";
    public bool IsActive { get; set; } = true;
}

public class Calibration
{
    public long Id { get; set; }
    public string Component { get; set; } = "Other";
    public double OffsetW { get; set; }
    public double ScaleMultiplier { get; set; } = 1.0;
}

public class PowerSnapshot
{
    public double TotalSystemWatts { get; set; }
    public double DcSystemWatts { get; set; }
    public double CpuWatts { get; set; }
    public double GpuWatts { get; set; }
    public double EstimatedOtherWatts { get; set; }
    public double PsuConversionLossWatts { get; set; }
    public double BatteryChargingWatts { get; set; }
    public double SecondaryGpuWatts { get; set; }
    public double EffectivePsuEfficiencyPercent { get; set; } = 85.0;
    public double PsuLoadPercent { get; set; }

    // Dynamic Hardware-Aware Gauge Ceilings
    public double TotalMaxWatts { get; set; } = 500.0;
    public double CpuMaxWatts { get; set; } = 150.0;
    public double GpuMaxWatts { get; set; } = 250.0;
    public double OtherMaxWatts { get; set; } = 100.0;

    // Statistical Rolling Window Telemetry & Carbon Analytics
    public double RollingAverageWatts { get; set; }
    public double P95Watts { get; set; }
    public double P99Watts { get; set; }
    public double PeakWatts { get; set; }
    public double MinWatts { get; set; }
    public double VolatilityWatts { get; set; }
    public double CarbonGramsPerHour { get; set; }

    public DataConfidence Confidence { get; set; }
    public bool IsBatteryDischargeVerified { get; set; }

    public string TotalConfidenceTag { get; set; } = "[Estimated]";
    public string CpuConfidenceTag { get; set; } = "[Measured]";
    public string GpuConfidenceTag { get; set; } = "[Measured]";
    public string OtherConfidenceTag { get; set; } = "[Estimated]";
    public string NoticeText { get; set; } = "Estimated, not metered at the wall";
}

public class EnergyTotals
{
    public double TodayKWh { get; set; }
    public double TodayCost { get; set; }
    public double MonthKWh { get; set; }
    public double MonthCost { get; set; }
    public double LifetimeKWh { get; set; }
    public double LifetimeCost { get; set; }
}

public class SessionSnapshot
{
    public bool IsTracking { get; set; }
    public DateTime? StartTime { get; set; }
    public TimeSpan Elapsed { get; set; }
    public double AverageWatts { get; set; }
    public double PeakWatts { get; set; }
    public double P95Watts { get; set; }
    public double TotalEnergyWh { get; set; }
    public double EstimatedCost { get; set; }
    public double CarbonGrams { get; set; }
    public string CurrencySymbol { get; set; } = "$";
    public int SampleCount { get; set; }
}

public class SessionSample
{
    public DateTime Timestamp { get; set; }
    public double CpuWatts { get; set; }
    public double GpuWatts { get; set; }
    public double OtherWatts { get; set; }
    public double TotalWatts { get; set; }
    public double CumulativeWh { get; set; }
    public double Cost { get; set; }
    public string Confidence { get; set; } = "Estimated";
}

public enum DataConfidence
{
    High,
    Medium,
    Low,
    Estimated
}

public record AppEnergyRecord(string AppName, double EnergyWh, double PeakWatts);

public record AppEnergySummary
{
    public string AppName { get; init; } = string.Empty;
    public double TotalEnergyWh { get; init; }
    public double PeakWatts { get; init; }
}
