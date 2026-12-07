using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJsonContext : JsonSerializerContext
{
}

public class SettingsService : ISettingsService
{
    public static volatile bool IsCaptureAutomationActive;

    private readonly ILogger<SettingsService> _logger;
    private readonly string _settingsFilePath;
    private readonly object _lock = new();
    private AppSettings _currentSettings;

    public AppSettings CurrentSettings
    {
        get
        {
            lock (_lock)
            {
                return _currentSettings;
            }
        }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    [ActivatorUtilitiesConstructor]
    public SettingsService(ILogger<SettingsService> logger)
        : this(logger, GetDefaultSettingsPath())
    {
    }

    public SettingsService(ILogger<SettingsService> logger, string settingsFilePath)
    {
        _logger = logger;
        _settingsFilePath = settingsFilePath;
        string? folder = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
        _currentSettings = LoadSettings();
    }

    private static string GetDefaultSettingsPath() =>
        AppDataPaths.GetSettingsFilePath();

    private static AppSettings NormalizeAndClamp(AppSettings? input)
    {
        var s = input ?? new AppSettings
        {
            PsuRatingCode = "Gold",
            PsuEfficiencyPercent = 90.0,
            PsuRatedWatts = 650,
            EnableVrmLossModeling = true,
            EnableDynamicFanPhysics = true,
            HasInitializedAccuracyV2 = true,
            EnableLaptopBrickModeling = true,
            EnableIdleWasteAlert = true,
            HasInitializedAccuracyV3 = true
        };

        s.Theme = s.Theme?.Trim().ToUpperInvariant() switch
        {
            "LIGHT" => "Light",
            "DARK" => "Dark",
            "SYSTEM" or "DEFAULT" => "System",
            _ => "Dark"
        };

        s.PollingIntervalMs = Math.Clamp(s.PollingIntervalMs, 250, 10000);
        s.SmoothingAlpha = double.IsFinite(s.SmoothingAlpha)
            ? Math.Clamp(s.SmoothingAlpha, 0.05, 1.0)
            : 0.3;

        s.PsuEfficiencyPercent = double.IsFinite(s.PsuEfficiencyPercent)
            ? Math.Clamp(s.PsuEfficiencyPercent, 50.0, 99.0)
            : 85.0;

        s.PsuRatedWatts = s.PsuRatedWatts <= 0
            ? 650
            : Math.Clamp(s.PsuRatedWatts, 200, 2500);

        if (string.IsNullOrWhiteSpace(s.PsuRatingCode))
        {
            s.PsuRatingCode = "Gold";
        }

        s.ElectricityTariffRate = double.IsFinite(s.ElectricityTariffRate) && s.ElectricityTariffRate >= 0
            ? s.ElectricityTariffRate
            : 0.15;

        s.DailyUsageHours = double.IsFinite(s.DailyUsageHours) && s.DailyUsageHours > 0
            ? Math.Clamp(Math.Round(s.DailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        s.CarbonIntensityGramsPerKWh = double.IsFinite(s.CarbonIntensityGramsPerKWh) && s.CarbonIntensityGramsPerKWh > 0
            ? s.CarbonIntensityGramsPerKWh
            : 400.0;

        if (!double.IsFinite(s.OverlayPositionX)) s.OverlayPositionX = -1;
        if (!double.IsFinite(s.OverlayPositionY)) s.OverlayPositionY = -1;

        s.CurrencyCode = string.IsNullOrWhiteSpace(s.CurrencyCode) ? "USD" : s.CurrencyCode.Trim();
        s.CurrencySymbol = string.IsNullOrWhiteSpace(s.CurrencySymbol) ? "$" : s.CurrencySymbol.Trim();

        s.CaseFanCount = Math.Max(0, s.CaseFanCount);
        s.MechanicalHddCount = Math.Max(0, s.MechanicalHddCount);
        s.SataSsdCount = Math.Max(0, s.SataSsdCount);
        s.NvmeDriveCount = Math.Max(0, s.NvmeDriveCount);
        s.RamStickCount = Math.Max(0, s.RamStickCount);

        s.LearnedLaptopBaseOtherWatts = double.IsFinite(s.LearnedLaptopBaseOtherWatts) && s.LearnedLaptopBaseOtherWatts > 0.0
            ? Math.Clamp(s.LearnedLaptopBaseOtherWatts, 1.5, 20.0)
            : 0.0;

        s.ExternalMonitorCount = Math.Clamp(s.ExternalMonitorCount, 1, 8);
        s.MonitorSizeInches = Math.Clamp(s.MonitorSizeInches, 13, 65);
        s.MonitorRefreshRateHz = Math.Clamp(s.MonitorRefreshRateHz, 30, 540);

        s.PeakTariffRate = double.IsFinite(s.PeakTariffRate) && s.PeakTariffRate >= 0.0
            ? s.PeakTariffRate
            : s.ElectricityTariffRate;
        s.PeakStartHour = Math.Clamp(s.PeakStartHour, 0, 23);
        s.PeakEndHour = Math.Clamp(s.PeakEndHour, 0, 23);

        s.SlabThresholdMonthlyKWh = double.IsFinite(s.SlabThresholdMonthlyKWh) && s.SlabThresholdMonthlyKWh > 0.0
            ? Math.Clamp(s.SlabThresholdMonthlyKWh, 10.0, 50000.0)
            : 200.0;
        s.SlabTier2TariffRate = double.IsFinite(s.SlabTier2TariffRate) && s.SlabTier2TariffRate >= 0.0
            ? s.SlabTier2TariffRate
            : s.ElectricityTariffRate;
        s.UtilityTaxAndSurchargePercent = double.IsFinite(s.UtilityTaxAndSurchargePercent) && s.UtilityTaxAndSurchargePercent >= 0.0
            ? Math.Clamp(s.UtilityTaxAndSurchargePercent, 0.0, 200.0)
            : 0.0;

        s.LaptopBrickRatedWatts = s.LaptopBrickRatedWatts <= 0
            ? 0
            : Math.Clamp(s.LaptopBrickRatedWatts, 45, 330);

        s.ActiveUsageStartHour = Math.Clamp(s.ActiveUsageStartHour, -1, 23);

        string plugProvider = (s.SmartPlugProvider ?? "ShellyGen2").Trim();
        s.SmartPlugProvider = plugProvider switch
        {
            "ShellyGen2" or "ShellyGen1" or "Tasmota" or "TpLinkKasa" or "HttpJson" => plugProvider,
            _ => "ShellyGen2"
        };
        s.SmartPlugEndpoint = (s.SmartPlugEndpoint ?? string.Empty).Trim();

        s.IdleWasteThresholdWatts = double.IsFinite(s.IdleWasteThresholdWatts) && s.IdleWasteThresholdWatts > 0.0
            ? Math.Clamp(s.IdleWasteThresholdWatts, 25.0, 600.0)
            : 90.0;

        return s;
    }

    private AppSettings LoadSettings()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    string json = File.ReadAllText(_settingsFilePath);
                    var loaded = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);
                    if (loaded != null)
                    {
                        if (!loaded.HasInitializedAccuracyV2 || !loaded.HasInitializedAccuracyV3)
                        {
                            if (!loaded.HasInitializedAccuracyV2)
                            {
                                loaded.EnableVrmLossModeling = true;
                                loaded.EnableDynamicFanPhysics = true;
                                loaded.HasInitializedAccuracyV2 = true;
                            }
                            if (!loaded.HasInitializedAccuracyV3)
                            {
                                loaded.EnableLaptopBrickModeling = true;
                                loaded.EnableIdleWasteAlert = true;
                                loaded.HasInitializedAccuracyV3 = true;
                            }
                            var migrated = NormalizeAndClamp(loaded);
                            WriteSettingsToDisk(migrated);
                            return migrated;
                        }
                        return NormalizeAndClamp(loaded);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load settings file, using defaults.");
            }

            // Default fresh user profile uses 80 PLUS Gold non-linear efficiency curve (650W nominal)
            var defaultSettings = NormalizeAndClamp(null);
            WriteSettingsToDisk(defaultSettings);
            return defaultSettings;
        }
    }

    private void WriteSettingsToDisk(AppSettings settings)
    {
        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings);
        string tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        AppSettings normalized;
        lock (_lock)
        {
            try
            {
                normalized = NormalizeAndClamp(settings);
                _currentSettings = normalized;
                WriteSettingsToDisk(normalized);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save settings file.");
                return;
            }
        }

        SettingsChanged?.Invoke(this, normalized);
    }
}
