namespace WrenoneWatts.Models;

public class AppSettings
{
    public string Theme { get; set; } = "Dark"; // "Light", "Dark", "System"
    public int PollingIntervalMs { get; set; } = 1000;
    public double SmoothingAlpha { get; set; } = 0.3;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool CompactOverlayAlwaysOnTop { get; set; } = true;
    public double OverlayPositionX { get; set; } = -1;
    public double OverlayPositionY { get; set; } = -1;
    public bool EnableThermalSensors { get; set; } = true;
    public double PsuEfficiencyPercent { get; set; } = 85.0; // Manual/nominal efficiency %
    public string PsuRatingCode { get; set; } = "Custom"; // "Titanium", "Platinum", "Gold", "Silver", "Bronze", "White", "Custom"
    public int PsuRatedWatts { get; set; } = 650; // Rated PSU capacity for non-linear 80 PLUS load curve
    public double ElectricityTariffRate { get; set; } = 0.15; // default 0.15 per kWh
    public double DailyUsageHours { get; set; } = 24.0; // Daily active usage hours (0.5 - 24.0) for realistic bill projections
    public string CurrencyCode { get; set; } = "USD"; // e.g. USD, EUR, PKR, INR, GBP, CAD
    public string CurrencySymbol { get; set; } = "$"; // e.g. $, €, Rs, ₹, £
    public double CarbonIntensityGramsPerKWh { get; set; } = 400.0; // Global grid average ~400 gCO2e/kWh

    // First-Time Onboarding Flag
    public bool HasCompletedInitialSetup { get; set; } = false;

    // Custom Hardware Profile / Rig Peripherals
    public int CaseFanCount { get; set; } = 3;
    public bool HasRgbLighting { get; set; } = false;
    public bool HasAioWaterPump { get; set; } = false;
    public int MechanicalHddCount { get; set; } = 0;
    public int SataSsdCount { get; set; } = 1;
    public int NvmeDriveCount { get; set; } = 0;
    public int RamStickCount { get; set; } = 2;

    // Advanced Hardware Physics & Self-Calibration (enabled automatically on real profiles via HasInitializedAccuracyV2)
    public bool HasInitializedAccuracyV2 { get; set; } = false;
    public bool EnableVrmLossModeling { get; set; } = false;
    public bool EnableDynamicFanPhysics { get; set; } = false;
    public double LearnedLaptopBaseOtherWatts { get; set; } = 0.0; // >0 when learned from battery discharge shunt

    // Optional Whole-Desk External Display Profiling
    public bool IncludeExternalMonitors { get; set; } = false;
    public int ExternalMonitorCount { get; set; } = 1;
    public int MonitorSizeInches { get; set; } = 27;
    public int MonitorRefreshRateHz { get; set; } = 144;

    // Time-of-Use (Peak / Off-Peak), Monthly Tiered Slabs & Utility Taxes
    public bool EnableTimeOfUsePricing { get; set; } = false;
    public double PeakTariffRate { get; set; } = 0.25;
    public int PeakStartHour { get; set; } = 18; // 0..23 local hour
    public int PeakEndHour { get; set; } = 22;   // 0..23 local hour
    public bool EnableTieredSlabPricing { get; set; } = false;
    public double SlabThresholdMonthlyKWh { get; set; } = 200.0;
    public double SlabTier2TariffRate { get; set; } = 0.30;
    public double UtilityTaxAndSurchargePercent { get; set; } = 0.0;

    // Accuracy V3: Laptop AC Brick & Charging Physics, Usage-Window TOU Overlap, LAN Smart Plug, Idle Waste Alert
    public bool HasInitializedAccuracyV3 { get; set; } = false;
    public bool EnableLaptopBrickModeling { get; set; } = false;
    public int LaptopBrickRatedWatts { get; set; } = 0; // 0 = auto-infer (65/90/140/240W), or explicit 45..330W
    public int ActiveUsageStartHour { get; set; } = -1;  // -1 = Auto (24h blend or learned SQLite peak ratio), 0..23 = explicit start hour
    public bool EnableSmartPlug { get; set; } = false;
    public string SmartPlugProvider { get; set; } = "ShellyGen2"; // "ShellyGen2", "ShellyGen1", "Tasmota", "TpLinkKasa", "HttpJson"
    public string SmartPlugEndpoint { get; set; } = string.Empty;
    public bool SmartPlugAutoCalibrate { get; set; } = true;
    public bool EnableIdleWasteAlert { get; set; } = false;
    public double IdleWasteThresholdWatts { get; set; } = 90.0;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
