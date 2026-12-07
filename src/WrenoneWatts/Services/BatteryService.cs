using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class BatteryService : IBatteryService
{
    private readonly ILogger<BatteryService> _logger;

    public BatteryService(ILogger<BatteryService> logger)
    {
        _logger = logger;
    }

    public BatterySnapshot GetSnapshot()
    {
        try
        {
            var agg = Windows.Devices.Power.Battery.AggregateBattery;
            var report = agg.GetReport();

            if (report.Status != Windows.System.Power.BatteryStatus.NotPresent)
            {
                bool isCharging = report.Status == Windows.System.Power.BatteryStatus.Charging;
                double? dischargeRateMw = null;
                double? chargeRateMw = null;
                if (report.ChargeRateInMilliwatts.HasValue)
                {
                    int rate = report.ChargeRateInMilliwatts.Value;
                    if (rate < 0) dischargeRateMw = -rate; // Discharging is negative in Windows API
                    else if (rate > 0) chargeRateMw = rate;
                }

                double? healthPercent = null;
                if (report.FullChargeCapacityInMilliwattHours.HasValue &&
                    report.DesignCapacityInMilliwattHours.HasValue &&
                    report.FullChargeCapacityInMilliwattHours.Value > 0 &&
                    report.DesignCapacityInMilliwattHours.Value > 0)
                {
                    healthPercent = Math.Round(Math.Clamp(
                        (double)report.FullChargeCapacityInMilliwattHours.Value / report.DesignCapacityInMilliwattHours.Value * 100.0,
                        10.0, 110.0), 1);
                }

                double chargePercent = 100.0;
                if (report.RemainingCapacityInMilliwattHours.HasValue && 
                    report.FullChargeCapacityInMilliwattHours.HasValue && 
                    report.FullChargeCapacityInMilliwattHours.Value > 0)
                {
                    chargePercent = Math.Clamp(
                        (double)report.RemainingCapacityInMilliwattHours.Value / report.FullChargeCapacityInMilliwattHours.Value * 100.0, 
                        0.0, 100.0);
                }
                else if (NativeInterop.GetSystemPowerStatus(out var status))
                {
                    chargePercent = status.BatteryLifePercent;
                }

                TimeSpan? remaining = null;
                if (dischargeRateMw.HasValue && dischargeRateMw.Value > 0 && 
                    report.RemainingCapacityInMilliwattHours.HasValue && 
                    report.RemainingCapacityInMilliwattHours.Value > 0)
                {
                    double hours = (double)report.RemainingCapacityInMilliwattHours.Value / dischargeRateMw.Value;
                    remaining = TimeSpan.FromHours(hours);
                }
                else if (NativeInterop.GetSystemPowerStatus(out var status) && status.BatteryLifeTime != 0xFFFFFFFF && status.BatteryLifeTime > 0)
                {
                    remaining = TimeSpan.FromSeconds(status.BatteryLifeTime);
                }

                string statusText = "On Battery";
                if (isCharging) statusText = chargePercent >= 100 ? "Fully Charged" : "Charging";
                else if (report.Status == Windows.System.Power.BatteryStatus.Idle) statusText = "Plugged in (Idle)";

                return new BatterySnapshot
                {
                    HasBattery = true,
                    EstimatedChargePercent = Math.Round(chargePercent, 1),
                    BatteryStatusText = statusText,
                    IsCharging = isCharging,
                    DischargeRateMilliwatts = dischargeRateMw,
                    ChargeRateMilliwatts = chargeRateMw,
                    BatteryHealthPercent = healthPercent,
                    EstimatedRunTime = remaining,
                    PowerPlanName = "Balanced"
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Error querying Windows.Devices.Power battery telemetry.");
        }

        // Secondary fallback to Win32 power status if WinRT battery was not present or threw
        try
        {
            if (NativeInterop.GetSystemPowerStatus(out var status))
            {
                bool hasBattery = (status.BatteryFlag & 128) == 0 && status.BatteryLifePercent <= 100;
                if (hasBattery)
                {
                    bool isCharging = (status.BatteryFlag & 8) != 0 || status.ACLineStatus == 1;
                    string statusText = isCharging ? (status.BatteryLifePercent >= 100 ? "Fully Charged" : "Charging") : "On Battery";
                    TimeSpan? remaining = status.BatteryLifeTime != 0xFFFFFFFF && status.BatteryLifeTime > 0
                        ? TimeSpan.FromSeconds(status.BatteryLifeTime)
                        : null;

                    return new BatterySnapshot
                    {
                        HasBattery = true,
                        EstimatedChargePercent = status.BatteryLifePercent,
                        BatteryStatusText = statusText,
                        IsCharging = isCharging,
                        EstimatedRunTime = remaining,
                        PowerPlanName = "Balanced"
                    };
                }
            }
        }
        catch { }

        return new BatterySnapshot
        {
            HasBattery = false,
            EstimatedChargePercent = 100.0,
            BatteryStatusText = "AC Powered (Desktop)",
            IsCharging = true
        };
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
