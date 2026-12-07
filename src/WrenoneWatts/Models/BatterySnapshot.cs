namespace WrenoneWatts.Models;

public record BatterySnapshot
{
    public bool HasBattery { get; init; }
    public double EstimatedChargePercent { get; init; }
    public string BatteryStatusText { get; init; } = string.Empty;
    public bool IsCharging { get; init; }
    public double? DischargeRateMilliwatts { get; init; }
    public double? ChargeRateMilliwatts { get; init; }
    public double? BatteryHealthPercent { get; init; }
    public TimeSpan? EstimatedRunTime { get; init; }
    public string PowerPlanName { get; init; } = string.Empty;
}
