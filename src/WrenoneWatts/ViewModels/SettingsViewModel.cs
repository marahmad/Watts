using System.Collections.ObjectModel;
using System.Globalization;
using System.Management;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.ViewModels;

public sealed record UsageStartHourOption(int HourValue, string DisplayText);
public sealed record SmartPlugProviderOption(string Code, string DisplayName);

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IPowerService _powerService;
    private readonly ISmartPlugService? _smartPlugService;
    private readonly ILogger<SettingsViewModel>? _logger;
    private readonly DispatcherQueue? _dispatcherQueue;
    private bool _isLoading;
    private bool _isSyncingExternalSettings;
    private CancellationTokenSource? _psuSaveCts;

    // Advanced Accuracy & Whole-Desk External Display Profiling
    [ObservableProperty]
    private bool _enableVrmLossModeling = true;

    [ObservableProperty]
    private bool _enableDynamicFanPhysics = true;

    [ObservableProperty]
    private bool _includeExternalMonitors;

    [ObservableProperty]
    private int _externalMonitorCount = 1;

    [ObservableProperty]
    private int _monitorSizeInches = 27;

    [ObservableProperty]
    private int _monitorRefreshRateHz = 144;

    [ObservableProperty]
    private double _estimatedMonitorWatts = 24.8;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplaySummaryVisibility))]
    private string _displayDetectionSummary = string.Empty;

    public Microsoft.UI.Xaml.Visibility DisplaySummaryVisibility =>
        string.IsNullOrWhiteSpace(DisplayDetectionSummary) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    // Time-of-Use Peak/Off-Peak, Tiered Slabs & Utility Taxes
    [ObservableProperty]
    private bool _enableTimeOfUsePricing;

    [ObservableProperty]
    private double _peakTariffRate = 0.25;

    [ObservableProperty]
    private string _peakTariffRateText = "0.25";

    [ObservableProperty]
    private double _peakStartHour = 18.0;

    [ObservableProperty]
    private double _peakEndHour = 22.0;

    [ObservableProperty]
    private bool _enableTieredSlabPricing;

    [ObservableProperty]
    private double _slabThresholdMonthlyKWh = 200.0;

    [ObservableProperty]
    private double _slabTier2TariffRate = 0.30;

    [ObservableProperty]
    private string _slabTier2TariffRateText = "0.30";

    [ObservableProperty]
    private double _utilityTaxAndSurchargePercent;

    // Accuracy V3: Laptop AC Brick, Active Usage Window Start, Smart Plug, Idle Waste Alert
    [ObservableProperty]
    private bool _enableLaptopBrickModeling = true;

    [ObservableProperty]
    private int _laptopBrickRatedWatts;

    public IReadOnlyList<UsageStartHourOption> ActiveUsageStartOptions { get; } = BuildUsageStartOptions();

    [ObservableProperty]
    private UsageStartHourOption? _selectedActiveUsageStartOption;

    [ObservableProperty]
    private bool _enableSmartPlug;

    public IReadOnlyList<SmartPlugProviderOption> SmartPlugProviders { get; } = new[]
    {
        new SmartPlugProviderOption("ShellyGen2", "Shelly Gen2 / Plus (HTTP JSON)"),
        new SmartPlugProviderOption("ShellyGen1", "Shelly Gen1 (HTTP /status)"),
        new SmartPlugProviderOption("Tasmota", "Tasmota Energy Plug (HTTP)"),
        new SmartPlugProviderOption("TpLinkKasa", "TP-Link Kasa (LAN TCP 9999)"),
        new SmartPlugProviderOption("HttpJson", "Generic HTTP / Home Assistant JSON")
    };

    [ObservableProperty]
    private SmartPlugProviderOption? _selectedSmartPlugProvider;

    [ObservableProperty]
    private string _smartPlugEndpoint = string.Empty;

    [ObservableProperty]
    private bool _smartPlugAutoCalibrate = true;

    [ObservableProperty]
    private string _smartPlugTestStatus = string.Empty;

    [ObservableProperty]
    private bool _enableIdleWasteAlert = true;

    [ObservableProperty]
    private double _idleWasteThresholdWatts = 90.0;

    private static IReadOnlyList<UsageStartHourOption> BuildUsageStartOptions()
    {
        var list = new List<UsageStartHourOption>(25)
        {
            new UsageStartHourOption(-1, "Auto (24h Blend / SQLite Peak Pattern)")
        };
        for (int h = 0; h < 24; h++)
        {
            list.Add(new UsageStartHourOption(h, $"{h:D2}:00 (Daily Start)"));
        }
        return list;
    }

    // Rig Peripherals & Hardware Profile
    [ObservableProperty]
    private int _caseFanCount = 3;

    [ObservableProperty]
    private bool _hasRgbLighting;

    [ObservableProperty]
    private bool _hasAioWaterPump;

    [ObservableProperty]
    private int _mechanicalHddCount;

    [ObservableProperty]
    private int _sataSsdCount = 1;

    [ObservableProperty]
    private int _nvmeDriveCount;

    [ObservableProperty]
    private int _ramStickCount = 2;

    [ObservableProperty]
    private double _estimatedPeripheralsWatts = 18.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetectionSummaryVisibility))]
    private string _hardwareDetectionSummary = string.Empty;

    public Microsoft.UI.Xaml.Visibility DetectionSummaryVisibility =>
        string.IsNullOrWhiteSpace(HardwareDetectionSummary) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public IReadOnlyList<string> ThemeOptions { get; } = new[] { "Dark", "Light", "System" };

    [ObservableProperty]
    private string _selectedTheme = "Dark";

    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private int _pollingIntervalMs = 1000;

    [ObservableProperty]
    private double _smoothingAlpha = 0.3;

    [ObservableProperty]
    private bool _startMinimizedToTray;

    [ObservableProperty]
    private bool _compactOverlayAlwaysOnTop = true;

    [ObservableProperty]
    private bool _enableThermalSensors = true;

    // Non-Linear 80 PLUS PSU Efficiency Curve Configuration
    public ObservableCollection<PsuRatingOption> PsuRatings { get; } = new(HardwareTdpHelper.PredefinedPsuRatings);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualPsuVisibility))]
    [NotifyPropertyChangedFor(nameof(RatedPsuVisibility))]
    private PsuRatingOption? _selectedPsuRating;

    [ObservableProperty]
    private int _psuRatedWatts = 650;

    [ObservableProperty]
    private double _psuEfficiencyPercent = 85.0;

    [ObservableProperty]
    private string _psuCurvePreviewText = string.Empty;

    public Microsoft.UI.Xaml.Visibility ManualPsuVisibility =>
        SelectedPsuRating == null || SelectedPsuRating.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility RatedPsuVisibility =>
        SelectedPsuRating != null && !SelectedPsuRating.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    [ObservableProperty]
    private double _electricityTariffRate = 0.15;

    [ObservableProperty]
    private string _electricityTariffRateText = "0.15";

    [ObservableProperty]
    private double _carbonIntensityGramsPerKWh = 400.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DailyUsageHoursLabel))]
    private double _dailyUsageHours = 24.0;

    public string DailyUsageHoursLabel => $"{PowerMathHelper.FormatHoursCompact(DailyUsageHours)} / day";

    public ObservableCollection<CurrencyOption> Currencies { get; } = new(CurrencyHelper.PredefinedCurrencies);

    [ObservableProperty]
    private CurrencyOption? _selectedCurrency;

    [ObservableProperty]
    private string _customCurrencySymbol = "$";

    [ObservableProperty]
    private string _customCurrencyCode = "USD";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomCurrencyVisibility))]
    private bool _isCustomCurrency;

    [ObservableProperty]
    private string _costPreviewText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RateWarningVisibility))]
    private string _rateValidationWarning = string.Empty;

    public Microsoft.UI.Xaml.Visibility CustomCurrencyVisibility =>
        IsCustomCurrency ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility RateWarningVisibility =>
        string.IsNullOrWhiteSpace(RateValidationWarning) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public string AppVersion => "Version 2.1.0 — Silicon RAPL, Smart Plug & Analytics Edition";
    public string RuntimeInfo => $".NET 9.0 ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})";

    public SettingsViewModel(
        ISettingsService settingsService,
        IPowerService powerService,
        ILogger<SettingsViewModel>? logger = null,
        ISmartPlugService? smartPlugService = null)
    {
        _settingsService = settingsService;
        _powerService = powerService;
        _logger = logger;
        _smartPlugService = smartPlugService;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        LoadFromSettings(_settingsService.CurrentSettings);
        _settingsService.SettingsChanged += (s, updated) =>
        {
            void Sync()
            {
                _isSyncingExternalSettings = true;
                try
                {
                    if (Math.Abs(updated.DailyUsageHours - DailyUsageHours) > 0.01)
                    {
                        DailyUsageHours = updated.DailyUsageHours;
                    }
                    var matchedPsu = PsuRatings.FirstOrDefault(p => p.Code.Equals(updated.PsuRatingCode, StringComparison.OrdinalIgnoreCase));
                    if (matchedPsu != null && !ReferenceEquals(SelectedPsuRating, matchedPsu))
                    {
                        SelectedPsuRating = matchedPsu;
                    }
                    int rated = updated.PsuRatedWatts > 0 ? updated.PsuRatedWatts : 650;
                    if (PsuRatedWatts != rated)
                    {
                        PsuRatedWatts = rated;
                    }
                    if (Math.Abs(PsuEfficiencyPercent - updated.PsuEfficiencyPercent) > 0.05)
                    {
                        PsuEfficiencyPercent = updated.PsuEfficiencyPercent;
                    }
                }
                finally
                {
                    _isSyncingExternalSettings = false;
                }
            }

            if (_dispatcherQueue != null)
            {
                _dispatcherQueue.TryEnqueue(Sync);
            }
            else
            {
                Sync();
            }
        };
    }

    private static string NormalizeTheme(string? theme) =>
        theme?.Trim().ToUpperInvariant() switch
        {
            "LIGHT" => "Light",
            "SYSTEM" => "System",
            _ => "Dark"
        };

    private static int ThemeToIndex(string normalizedTheme) =>
        normalizedTheme switch
        {
            "Light" => 1,
            "System" => 2,
            _ => 0
        };

    private void LoadFromSettings(AppSettings s)
    {
        _isLoading = true;
        try
        {
            string normalizedTheme = NormalizeTheme(s.Theme);
            SelectedTheme = normalizedTheme;
            SelectedThemeIndex = ThemeToIndex(normalizedTheme);
            PollingIntervalMs = s.PollingIntervalMs;
            SmoothingAlpha = s.SmoothingAlpha;
            StartMinimizedToTray = s.StartMinimizedToTray;
            CompactOverlayAlwaysOnTop = s.CompactOverlayAlwaysOnTop;
            EnableThermalSensors = s.EnableThermalSensors;
            PsuEfficiencyPercent = s.PsuEfficiencyPercent;
            PsuRatedWatts = s.PsuRatedWatts > 0 ? s.PsuRatedWatts : 650;
            CarbonIntensityGramsPerKWh = s.CarbonIntensityGramsPerKWh > 0 ? s.CarbonIntensityGramsPerKWh : 400.0;
            DailyUsageHours = double.IsFinite(s.DailyUsageHours) && s.DailyUsageHours > 0
                ? Math.Clamp(Math.Round(s.DailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
                : 24.0;

            var matchedPsu = PsuRatings.FirstOrDefault(p => p.Code.Equals(s.PsuRatingCode, StringComparison.OrdinalIgnoreCase))
                             ?? PsuRatings.First(p => p.Code == "Gold");
            SelectedPsuRating = matchedPsu;

            ElectricityTariffRate = double.IsFinite(s.ElectricityTariffRate) && s.ElectricityTariffRate >= 0 ? s.ElectricityTariffRate : 0.15;
            ElectricityTariffRateText = ElectricityTariffRate.ToString("0.####", CultureInfo.InvariantCulture);

            EnableTimeOfUsePricing = s.EnableTimeOfUsePricing;
            PeakTariffRate = double.IsFinite(s.PeakTariffRate) && s.PeakTariffRate >= 0 ? s.PeakTariffRate : ElectricityTariffRate;
            PeakTariffRateText = PeakTariffRate.ToString("0.####", CultureInfo.InvariantCulture);
            PeakStartHour = Math.Clamp(s.PeakStartHour, 0, 23);
            PeakEndHour = Math.Clamp(s.PeakEndHour, 0, 23);

            EnableTieredSlabPricing = s.EnableTieredSlabPricing;
            SlabThresholdMonthlyKWh = double.IsFinite(s.SlabThresholdMonthlyKWh) && s.SlabThresholdMonthlyKWh > 0
                ? Math.Clamp(s.SlabThresholdMonthlyKWh, 10.0, 50000.0)
                : 200.0;
            SlabTier2TariffRate = double.IsFinite(s.SlabTier2TariffRate) && s.SlabTier2TariffRate >= 0 ? s.SlabTier2TariffRate : ElectricityTariffRate;
            SlabTier2TariffRateText = SlabTier2TariffRate.ToString("0.####", CultureInfo.InvariantCulture);
            UtilityTaxAndSurchargePercent = double.IsFinite(s.UtilityTaxAndSurchargePercent) && s.UtilityTaxAndSurchargePercent >= 0
                ? Math.Clamp(s.UtilityTaxAndSurchargePercent, 0.0, 200.0)
                : 0.0;

            EnableLaptopBrickModeling = s.EnableLaptopBrickModeling;
            LaptopBrickRatedWatts = s.LaptopBrickRatedWatts <= 0 ? 0 : Math.Clamp(s.LaptopBrickRatedWatts, 45, 330);
            int clampedStartHour = Math.Clamp(s.ActiveUsageStartHour, -1, 23);
            SelectedActiveUsageStartOption = ActiveUsageStartOptions.FirstOrDefault(o => o.HourValue == clampedStartHour)
                ?? ActiveUsageStartOptions[0];

            EnableSmartPlug = s.EnableSmartPlug;
            SelectedSmartPlugProvider = SmartPlugProviders.FirstOrDefault(p => p.Code.Equals(s.SmartPlugProvider, StringComparison.OrdinalIgnoreCase))
                ?? SmartPlugProviders[0];
            SmartPlugEndpoint = s.SmartPlugEndpoint ?? string.Empty;
            SmartPlugAutoCalibrate = s.SmartPlugAutoCalibrate;

            EnableIdleWasteAlert = s.EnableIdleWasteAlert;
            IdleWasteThresholdWatts = double.IsFinite(s.IdleWasteThresholdWatts) && s.IdleWasteThresholdWatts > 0.0
                ? Math.Clamp(s.IdleWasteThresholdWatts, 25.0, 600.0)
                : 90.0;

            EnableVrmLossModeling = s.EnableVrmLossModeling;
            EnableDynamicFanPhysics = s.EnableDynamicFanPhysics;
            IncludeExternalMonitors = s.IncludeExternalMonitors;
            ExternalMonitorCount = Math.Clamp(s.ExternalMonitorCount, 1, 8);
            MonitorSizeInches = Math.Clamp(s.MonitorSizeInches, 13, 65);
            MonitorRefreshRateHz = Math.Clamp(s.MonitorRefreshRateHz, 30, 540);
            CalculateEstimatedMonitorWatts();

            CaseFanCount = s.CaseFanCount;
            HasRgbLighting = s.HasRgbLighting;
            HasAioWaterPump = s.HasAioWaterPump;
            MechanicalHddCount = s.MechanicalHddCount;
            SataSsdCount = s.SataSsdCount;
            NvmeDriveCount = s.NvmeDriveCount;
            RamStickCount = s.RamStickCount;
            CalculateEstimatedPeripheralsWatts();

            CurrencyOption? match = null;
            if (!string.IsNullOrWhiteSpace(s.CurrencyCode))
            {
                match = Currencies.FirstOrDefault(c =>
                    !c.IsCustom &&
                    c.Code.Equals(s.CurrencyCode.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            if (match == null && string.IsNullOrWhiteSpace(s.CurrencyCode) && !string.IsNullOrWhiteSpace(s.CurrencySymbol))
            {
                match = Currencies.FirstOrDefault(c =>
                    !c.IsCustom &&
                    c.Symbol.Equals(s.CurrencySymbol.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (match != null && !match.IsCustom)
            {
                SelectedCurrency = match;
                IsCustomCurrency = false;
                CustomCurrencyCode = match.Code;
                CustomCurrencySymbol = match.Symbol;
            }
            else
            {
                var customOption = Currencies.FirstOrDefault(c => c.IsCustom) ?? new CurrencyOption { Code = "CUSTOM", Symbol = s.CurrencySymbol ?? "$", IsCustom = true };
                customOption.Symbol = string.IsNullOrWhiteSpace(s.CurrencySymbol) ? "$" : s.CurrencySymbol;
                SelectedCurrency = customOption;
                IsCustomCurrency = true;
                CustomCurrencyCode = string.IsNullOrWhiteSpace(s.CurrencyCode) ? "CUSTOM" : s.CurrencyCode;
                CustomCurrencySymbol = string.IsNullOrWhiteSpace(s.CurrencySymbol) ? "$" : s.CurrencySymbol;
            }

            UpdateCostPreview();
            UpdatePsuCurvePreview();
        }
        finally
        {
            _isLoading = false;
        }
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (value < 0 || value >= ThemeOptions.Count) return;
        string mapped = ThemeOptions[value];
        if (!string.Equals(SelectedTheme, mapped, StringComparison.Ordinal))
        {
            SelectedTheme = mapped;
        }
    }

    partial void OnSelectedThemeChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        string normalized = NormalizeTheme(value);
        int targetIndex = ThemeToIndex(normalized);
        if (SelectedThemeIndex != targetIndex)
        {
            SelectedThemeIndex = targetIndex;
        }
        if (_isLoading) return;
        // Apply live instant visual theme preview across windows!
        App.ApplyThemeToAllWindows(normalized);
    }

    partial void OnSelectedPsuRatingChanged(PsuRatingOption? value)
    {
        if (value != null && !value.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase) && !_isSyncingExternalSettings)
        {
            PsuEfficiencyPercent = value.EfficiencyPercent;
        }
        UpdatePsuCurvePreview();
        ScheduleLivePsuSave();
    }

    partial void OnPsuRatedWattsChanged(int value)
    {
        UpdatePsuCurvePreview();
        ScheduleLivePsuSave();
    }

    partial void OnPsuEfficiencyPercentChanged(double value)
    {
        UpdatePsuCurvePreview();
        ScheduleLivePsuSave();
    }

    private void ScheduleLivePsuSave()
    {
        if (_isLoading || _isSyncingExternalSettings || WrenoneWatts.Services.SettingsService.IsCaptureAutomationActive)
        {
            return;
        }

        _psuSaveCts?.Cancel();
        _psuSaveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _psuSaveCts = cts;
        string code = SelectedPsuRating?.Code ?? "Gold";
        int rated = Math.Clamp(PsuRatedWatts, 200, 2500);
        double eff = Math.Clamp(double.IsFinite(PsuEfficiencyPercent) ? PsuEfficiencyPercent : 85.0, 50.0, 99.0);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, cts.Token).ConfigureAwait(false);
                if (cts.Token.IsCancellationRequested) return;
                var cur = _settingsService.CurrentSettings;
                if (!string.Equals(cur.PsuRatingCode, code, StringComparison.OrdinalIgnoreCase) ||
                    cur.PsuRatedWatts != rated ||
                    Math.Abs(cur.PsuEfficiencyPercent - eff) > 0.05)
                {
                    var clone = cur.Clone();
                    clone.PsuRatingCode = code;
                    clone.PsuRatedWatts = rated;
                    clone.PsuEfficiencyPercent = eff;
                    _settingsService.SaveSettings(clone);
                }
            }
            catch (TaskCanceledException) { }
            catch { }
        });
    }

    private void UpdatePsuCurvePreview()
    {
        string code = SelectedPsuRating?.Code ?? "Gold";
        if (code.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            PsuCurvePreviewText = $"Constant {PsuEfficiencyPercent:F0}% across all loads (e.g. 60W DC → {60.0 / (PsuEfficiencyPercent / 100.0):F1}W AC)";
            return;
        }

        double effIdle = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(PsuRatedWatts * 0.08, PsuRatedWatts, code, PsuEfficiencyPercent);
        double effPeak = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(PsuRatedWatts * 0.50, PsuRatedWatts, code, PsuEfficiencyPercent);
        double effFull = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(PsuRatedWatts * 1.00, PsuRatedWatts, code, PsuEfficiencyPercent);
        PsuCurvePreviewText = $"8% Idle ({PsuRatedWatts * 0.08:F0}W): {effIdle:F1}%   |   50% Sweet-Spot ({PsuRatedWatts * 0.5:F0}W): {effPeak:F1}%   |   100% ({PsuRatedWatts}W): {effFull:F1}%";
    }

    [RelayCommand]
    private void IncrementPsuWatts() { PsuRatedWatts = Math.Min(2000, PsuRatedWatts + 50); }

    [RelayCommand]
    private void DecrementPsuWatts() { PsuRatedWatts = Math.Max(250, PsuRatedWatts - 50); }

    partial void OnSelectedCurrencyChanged(CurrencyOption? value)
    {
        if (value == null) return;
        IsCustomCurrency = value.IsCustom;
        if (!value.IsCustom)
        {
            CustomCurrencyCode = value.Code;
            CustomCurrencySymbol = value.Symbol;
        }
        UpdateCostPreview();
    }

    partial void OnCustomCurrencySymbolChanged(string value)
    {
        UpdateCostPreview();
    }

    partial void OnElectricityTariffRateTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedRate) &&
            double.IsFinite(parsedRate) &&
            parsedRate >= 0 &&
            parsedRate <= 1_000_000)
        {
            ElectricityTariffRate = parsedRate;
            RateValidationWarning = string.Empty;
        }
        else if (!string.IsNullOrWhiteSpace(value) &&
                 double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double parsedLocal) &&
                 double.IsFinite(parsedLocal) &&
                 parsedLocal >= 0 &&
                 parsedLocal <= 1_000_000)
        {
            ElectricityTariffRate = parsedLocal;
            RateValidationWarning = string.Empty;
        }
        else
        {
            RateValidationWarning = "Please enter a finite non-negative rate (0 – 1,000,000).";
        }
        UpdateCostPreview();
    }

    partial void OnEnableTimeOfUsePricingChanged(bool value) => UpdateCostPreview();
    partial void OnPeakStartHourChanged(double value) => UpdateCostPreview();
    partial void OnPeakEndHourChanged(double value) => UpdateCostPreview();
    partial void OnEnableTieredSlabPricingChanged(bool value) => UpdateCostPreview();
    partial void OnSlabThresholdMonthlyKWhChanged(double value) => UpdateCostPreview();
    partial void OnUtilityTaxAndSurchargePercentChanged(double value) => UpdateCostPreview();
    partial void OnSelectedActiveUsageStartOptionChanged(UsageStartHourOption? value) => UpdateCostPreview();
    partial void OnDailyUsageHoursChanged(double value) => UpdateCostPreview();

    partial void OnPeakTariffRateTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ||
             double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out r)) &&
            double.IsFinite(r) && r >= 0 && r <= 1_000_000)
        {
            PeakTariffRate = r;
            UpdateCostPreview();
        }
    }

    partial void OnSlabTier2TariffRateTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ||
             double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out r)) &&
            double.IsFinite(r) && r >= 0 && r <= 1_000_000)
        {
            SlabTier2TariffRate = r;
            UpdateCostPreview();
        }
    }

    private void UpdateCostPreview()
    {
        string symbol = IsCustomCurrency ? CustomCurrencySymbol : (SelectedCurrency?.Symbol ?? "$");
        double rate = ElectricityTariffRate;
        double taxPct = double.IsFinite(UtilityTaxAndSurchargePercent) ? Math.Clamp(UtilityTaxAndSurchargePercent, 0.0, 200.0) : 0.0;
        double taxFactor = 1.0 + (taxPct / 100.0);

        double preview10KWh = 10.0 * rate * taxFactor;
        double preview100KWh = 100.0 * rate * taxFactor;
        string summary = $"10 kWh = {CurrencyHelper.FormatCost(preview10KWh, symbol, 2)}   |   100 kWh = {CurrencyHelper.FormatCost(preview100KWh, symbol, 2)}";

        if (EnableTimeOfUsePricing)
        {
            int sh = Math.Clamp((int)Math.Round(double.IsFinite(PeakStartHour) ? PeakStartHour : 18.0), 0, 23);
            int eh = Math.Clamp((int)Math.Round(double.IsFinite(PeakEndHour) ? PeakEndHour : 22.0), 0, 23);
            int activeStart = SelectedActiveUsageStartOption?.HourValue ?? -1;
            double peakOverlap = PowerMathHelper.CalculateUsageWindowPeakFraction(DailyUsageHours, activeStart, sh, eh) * 100.0;
            summary += $"   |   Peak ({sh:D2}:00–{eh:D2}:00, {peakOverlap:F0}% overlap): {CurrencyHelper.FormatTariffRate(PeakTariffRate * taxFactor, symbol)}";
        }
        if (taxPct > 0.01)
        {
            summary += $" (+{taxPct:F0}% tax)";
        }

        CostPreviewText = summary;
    }

    [RelayCommand]
    private void IncrementRateSmall() => StepRate(0.01);

    [RelayCommand]
    private void DecrementRateSmall() => StepRate(-0.01);

    [RelayCommand]
    private void IncrementRateMedium() => StepRate(0.10);

    [RelayCommand]
    private void DecrementRateMedium() => StepRate(-0.10);

    [RelayCommand]
    private void IncrementRateLarge() => StepRate(1.0);

    [RelayCommand]
    private void DecrementRateLarge() => StepRate(-1.0);

    private void StepRate(double delta)
    {
        ElectricityTariffRate = Math.Max(0, Math.Round(ElectricityTariffRate + delta, 4));
        ElectricityTariffRateText = ElectricityTariffRate.ToString("0.####", CultureInfo.InvariantCulture);
        UpdateCostPreview();
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (!string.IsNullOrEmpty(RateValidationWarning))
        {
            StatusMessage = "Please correct the rate value before saving.";
            return;
        }

        string activeSymbol = IsCustomCurrency
            ? (string.IsNullOrWhiteSpace(CustomCurrencySymbol) ? "$" : CustomCurrencySymbol.Trim())
            : (SelectedCurrency?.Symbol ?? "$");

        string activeCode = IsCustomCurrency
            ? (string.IsNullOrWhiteSpace(CustomCurrencyCode) ? "CUSTOM" : CustomCurrencyCode.Trim().ToUpperInvariant())
            : (SelectedCurrency?.Code ?? "USD");

        string normalizedTheme = NormalizeTheme(SelectedTheme);
        var prev = _settingsService.CurrentSettings;
        var settings = new AppSettings
        {
            Theme = normalizedTheme,
            PollingIntervalMs = PollingIntervalMs,
            SmoothingAlpha = SmoothingAlpha,
            StartMinimizedToTray = StartMinimizedToTray,
            CompactOverlayAlwaysOnTop = CompactOverlayAlwaysOnTop,
            OverlayPositionX = prev.OverlayPositionX,
            OverlayPositionY = prev.OverlayPositionY,
            HasCompletedInitialSetup = true,
            EnableThermalSensors = EnableThermalSensors,
            PsuRatingCode = SelectedPsuRating?.Code ?? "Gold",
            PsuRatedWatts = PsuRatedWatts,
            PsuEfficiencyPercent = PsuEfficiencyPercent,
            ElectricityTariffRate = ElectricityTariffRate,
            DailyUsageHours = double.IsFinite(DailyUsageHours) && DailyUsageHours > 0
                ? Math.Clamp(Math.Round(DailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
                : 24.0,
            CurrencyCode = activeCode,
            CurrencySymbol = activeSymbol,
            CarbonIntensityGramsPerKWh = CarbonIntensityGramsPerKWh,
            CaseFanCount = CaseFanCount,
            HasRgbLighting = HasRgbLighting,
            HasAioWaterPump = HasAioWaterPump,
            MechanicalHddCount = MechanicalHddCount,
            SataSsdCount = SataSsdCount,
            NvmeDriveCount = NvmeDriveCount,
            RamStickCount = RamStickCount,
            HasInitializedAccuracyV2 = true,
            EnableVrmLossModeling = EnableVrmLossModeling,
            EnableDynamicFanPhysics = EnableDynamicFanPhysics,
            LearnedLaptopBaseOtherWatts = prev.LearnedLaptopBaseOtherWatts,
            IncludeExternalMonitors = IncludeExternalMonitors,
            ExternalMonitorCount = ExternalMonitorCount,
            MonitorSizeInches = MonitorSizeInches,
            MonitorRefreshRateHz = MonitorRefreshRateHz,
            EnableTimeOfUsePricing = EnableTimeOfUsePricing,
            PeakTariffRate = PeakTariffRate,
            PeakStartHour = Math.Clamp((int)Math.Round(double.IsFinite(PeakStartHour) ? PeakStartHour : 18.0), 0, 23),
            PeakEndHour = Math.Clamp((int)Math.Round(double.IsFinite(PeakEndHour) ? PeakEndHour : 22.0), 0, 23),
            EnableTieredSlabPricing = EnableTieredSlabPricing,
            SlabThresholdMonthlyKWh = double.IsFinite(SlabThresholdMonthlyKWh) && SlabThresholdMonthlyKWh > 0 ? Math.Clamp(SlabThresholdMonthlyKWh, 10.0, 50000.0) : 200.0,
            SlabTier2TariffRate = SlabTier2TariffRate,
            UtilityTaxAndSurchargePercent = double.IsFinite(UtilityTaxAndSurchargePercent) && UtilityTaxAndSurchargePercent >= 0 ? Math.Clamp(UtilityTaxAndSurchargePercent, 0.0, 200.0) : 0.0,
            HasInitializedAccuracyV3 = true,
            EnableLaptopBrickModeling = EnableLaptopBrickModeling,
            LaptopBrickRatedWatts = LaptopBrickRatedWatts,
            ActiveUsageStartHour = SelectedActiveUsageStartOption?.HourValue ?? -1,
            EnableSmartPlug = EnableSmartPlug,
            SmartPlugProvider = SelectedSmartPlugProvider?.Code ?? "ShellyGen2",
            SmartPlugEndpoint = (SmartPlugEndpoint ?? string.Empty).Trim(),
            SmartPlugAutoCalibrate = SmartPlugAutoCalibrate,
            EnableIdleWasteAlert = EnableIdleWasteAlert,
            IdleWasteThresholdWatts = double.IsFinite(IdleWasteThresholdWatts) ? Math.Clamp(IdleWasteThresholdWatts, 25.0, 600.0) : 90.0
        };

        try
        {
            _settingsService.SaveSettings(settings);
            App.ApplyThemeToAllWindows(normalizedTheme);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to save application settings.");
            StatusMessage = $"Failed to save settings: {ex.Message}";
            return;
        }

        try
        {
            var existingTariff = _powerService.GetActiveTariff();
            var tariff = new Tariff
            {
                Id = existingTariff?.Id ?? 0,
                Name = $"User Tariff ({activeCode})",
                RatePerKWh = ElectricityTariffRate,
                CurrencyCode = activeCode,
                CurrencySymbol = activeSymbol,
                IsActive = true
            };
            await _powerService.SetActiveTariffAsync(tariff);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Settings saved, but failed to persist active tariff.");
            StatusMessage = $"Settings saved, but tariff update failed: {ex.Message}";
            return;
        }

        StatusMessage = $"Saved! Active Rate: {CurrencyHelper.FormatTariffRate(ElectricityTariffRate, activeSymbol)} · PSU: {SelectedPsuRating?.Name ?? "Custom"}";
    }

    [RelayCommand]
    private async Task AutoDetectHardwareAsync()
    {
        try
        {
            var detected = await Task.Run(() =>
            {
                int hdds = 0;
                int satas = 0;
                int nvmes = 0;

                using (var searcher = new ManagementObjectSearcher("SELECT Model, MediaType, InterfaceType FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string model = obj["Model"]?.ToString() ?? string.Empty;
                        string iface = obj["InterfaceType"]?.ToString() ?? string.Empty;
                        string media = obj["MediaType"]?.ToString() ?? string.Empty;

                        if (string.IsNullOrWhiteSpace(model)) continue;

                        if (model.Contains("NVME", StringComparison.OrdinalIgnoreCase) ||
                            iface.Contains("NVME", StringComparison.OrdinalIgnoreCase) ||
                            iface.Contains("PCIE", StringComparison.OrdinalIgnoreCase) ||
                            (iface.Contains("SCSI", StringComparison.OrdinalIgnoreCase) && !media.Contains("Hard disk", StringComparison.OrdinalIgnoreCase)))
                        {
                            if (model.Contains("NVME", StringComparison.OrdinalIgnoreCase) || model.Contains("SN", StringComparison.OrdinalIgnoreCase) || model.Contains("980", StringComparison.OrdinalIgnoreCase) || model.Contains("990", StringComparison.OrdinalIgnoreCase))
                                nvmes++;
                            else if (model.Contains("SSD", StringComparison.OrdinalIgnoreCase))
                                satas++;
                            else
                                nvmes++;
                        }
                        else if (model.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
                                 media.Contains("SSD", StringComparison.OrdinalIgnoreCase))
                        {
                            satas++;
                        }
                        else
                        {
                            hdds++;
                        }
                    }
                }

                int ramCount = 0;
                try
                {
                    using var ramSearcher = new ManagementObjectSearcher("SELECT DeviceLocator FROM Win32_PhysicalMemory");
                    foreach (var _ in ramSearcher.Get())
                    {
                        ramCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "WMI Win32_PhysicalMemory query failed during hardware detection.");
                }

                return (hdds, satas, nvmes, ramCount);
            });

            MechanicalHddCount = detected.hdds;
            SataSsdCount = detected.satas;
            NvmeDriveCount = detected.nvmes;
            if (detected.ramCount > 0) RamStickCount = detected.ramCount;

            CalculateEstimatedPeripheralsWatts();

            string diskSummary = $"{detected.hdds}x HDD, {detected.satas}x SATA SSD, {detected.nvmes}x NVMe";
            HardwareDetectionSummary = $"Auto-detected: {diskSummary}, {RamStickCount}x RAM modules.";
            StatusMessage = $"Hardware scanned! {HardwareDetectionSummary}";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Hardware auto-detection failed.");
            HardwareDetectionSummary = "Hardware scan completed (manual adjustment available).";
            StatusMessage = "Auto-detect encountered an error; please adjust counts manually.";
        }
    }

    [RelayCommand]
    private void IncrementFans() { CaseFanCount = Math.Min(16, CaseFanCount + 1); CalculateEstimatedPeripheralsWatts(); }
    [RelayCommand]
    private void DecrementFans() { CaseFanCount = Math.Max(0, CaseFanCount - 1); CalculateEstimatedPeripheralsWatts(); }

    [RelayCommand]
    private void IncrementHdds() { MechanicalHddCount = Math.Min(10, MechanicalHddCount + 1); CalculateEstimatedPeripheralsWatts(); }
    [RelayCommand]
    private void DecrementHdds() { MechanicalHddCount = Math.Max(0, MechanicalHddCount - 1); CalculateEstimatedPeripheralsWatts(); }

    [RelayCommand]
    private void IncrementSataSsds() { SataSsdCount = Math.Min(10, SataSsdCount + 1); CalculateEstimatedPeripheralsWatts(); }
    [RelayCommand]
    private void DecrementSataSsds() { SataSsdCount = Math.Max(0, SataSsdCount - 1); CalculateEstimatedPeripheralsWatts(); }

    [RelayCommand]
    private void IncrementNvmes() { NvmeDriveCount = Math.Min(8, NvmeDriveCount + 1); CalculateEstimatedPeripheralsWatts(); }
    [RelayCommand]
    private void DecrementNvmes() { NvmeDriveCount = Math.Max(0, NvmeDriveCount - 1); CalculateEstimatedPeripheralsWatts(); }

    [RelayCommand]
    private void IncrementRamSticks() { RamStickCount = Math.Min(8, RamStickCount + 1); CalculateEstimatedPeripheralsWatts(); }
    [RelayCommand]
    private void DecrementRamSticks() { RamStickCount = Math.Max(1, RamStickCount - 1); CalculateEstimatedPeripheralsWatts(); }

    partial void OnHasRgbLightingChanged(bool value) => CalculateEstimatedPeripheralsWatts();
    partial void OnHasAioWaterPumpChanged(bool value) => CalculateEstimatedPeripheralsWatts();
    partial void OnCaseFanCountChanged(int value) => CalculateEstimatedPeripheralsWatts();
    partial void OnMechanicalHddCountChanged(int value) => CalculateEstimatedPeripheralsWatts();
    partial void OnSataSsdCountChanged(int value) => CalculateEstimatedPeripheralsWatts();
    partial void OnNvmeDriveCountChanged(int value) => CalculateEstimatedPeripheralsWatts();
    partial void OnRamStickCountChanged(int value) => CalculateEstimatedPeripheralsWatts();

    partial void OnEnableVrmLossModelingChanged(bool value) => CalculateEstimatedPeripheralsWatts();
    partial void OnEnableDynamicFanPhysicsChanged(bool value) => CalculateEstimatedPeripheralsWatts();
    partial void OnIncludeExternalMonitorsChanged(bool value) => CalculateEstimatedMonitorWatts();
    partial void OnExternalMonitorCountChanged(int value) => CalculateEstimatedMonitorWatts();
    partial void OnMonitorSizeInchesChanged(int value) => CalculateEstimatedMonitorWatts();
    partial void OnMonitorRefreshRateHzChanged(int value) => CalculateEstimatedMonitorWatts();

    private void CalculateEstimatedMonitorWatts()
    {
        EstimatedMonitorWatts = IncludeExternalMonitors
            ? PowerMathHelper.CalculateExternalMonitorWatts(ExternalMonitorCount, MonitorSizeInches, MonitorRefreshRateHz)
            : 0.0;
    }

    [RelayCommand]
    private void IncrementMonitors() => ExternalMonitorCount = Math.Min(8, ExternalMonitorCount + 1);
    [RelayCommand]
    private void DecrementMonitors() => ExternalMonitorCount = Math.Max(1, ExternalMonitorCount - 1);

    [RelayCommand]
    private void IncrementMonitorInches() => MonitorSizeInches = Math.Min(65, MonitorSizeInches + 1);
    [RelayCommand]
    private void DecrementMonitorInches() => MonitorSizeInches = Math.Max(13, MonitorSizeInches - 1);

    [RelayCommand]
    private void IncrementMonitorHz()
    {
        int[] steps = { 30, 60, 75, 100, 120, 144, 165, 180, 240, 360, 480 };
        int next = steps.FirstOrDefault(s => s > MonitorRefreshRateHz);
        MonitorRefreshRateHz = next > 0 ? next : Math.Min(540, MonitorRefreshRateHz + 60);
    }

    [RelayCommand]
    private void DecrementMonitorHz()
    {
        int[] steps = { 30, 60, 75, 100, 120, 144, 165, 180, 240, 360, 480 };
        int prev = steps.LastOrDefault(s => s < MonitorRefreshRateHz);
        MonitorRefreshRateHz = prev > 0 ? prev : 30;
    }

    [RelayCommand]
    private async Task AutoDetectDisplaysAsync()
    {
        try
        {
            var detected = await Task.Run(() =>
            {
                int count = 0;
                var diagonalsIn = new List<double>();
                try
                {
                    using var edidSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT MaxHorizontalImageSize, MaxVerticalImageSize, Active FROM WmiMonitorBasicDisplayParams");
                    foreach (ManagementObject obj in edidSearcher.Get())
                    {
                        bool active = obj["Active"] is bool b ? b : true;
                        if (!active) continue;
                        count++;
                        double wCm = Convert.ToDouble(obj["MaxHorizontalImageSize"] ?? 0);
                        double hCm = Convert.ToDouble(obj["MaxVerticalImageSize"] ?? 0);
                        if (wCm > 5 && hCm > 5)
                        {
                            diagonalsIn.Add(Math.Sqrt((wCm * wCm) + (hCm * hCm)) / 2.54);
                        }
                    }
                }
                catch { }

                int maxHz = 60;
                try
                {
                    using var vidSearcher = new ManagementObjectSearcher("SELECT CurrentRefreshRate FROM Win32_VideoController");
                    foreach (ManagementObject obj in vidSearcher.Get())
                    {
                        if (obj["CurrentRefreshRate"] != null)
                        {
                            int hz = Convert.ToInt32(obj["CurrentRefreshRate"]);
                            if (hz >= 30 && hz <= 540)
                            {
                                maxHz = Math.Max(maxHz, hz);
                            }
                        }
                    }
                }
                catch { }

                return (Count: Math.Clamp(count > 0 ? count : 1, 1, 8),
                        AvgDiagonalIn: diagonalsIn.Count > 0 ? (int)Math.Clamp(Math.Round(diagonalsIn.Average()), 13, 65) : 27,
                        Hz: maxHz);
            });

            ExternalMonitorCount = detected.Count;
            MonitorSizeInches = detected.AvgDiagonalIn;
            MonitorRefreshRateHz = detected.Hz;
            IncludeExternalMonitors = true;
            CalculateEstimatedMonitorWatts();

            DisplayDetectionSummary = $"Detected {detected.Count} active display(s) · ~{detected.AvgDiagonalIn}\" @ {detected.Hz} Hz (+{EstimatedMonitorWatts:F1}W AC).";
            StatusMessage = DisplayDetectionSummary;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Display EDID auto-detection failed.");
            DisplayDetectionSummary = "Could not query display EDID; adjust monitor count, size, and Hz manually.";
        }
    }

    private void CalculateEstimatedPeripheralsWatts()
    {
        var tempSettings = new AppSettings
        {
            CaseFanCount = CaseFanCount,
            HasRgbLighting = HasRgbLighting,
            HasAioWaterPump = HasAioWaterPump,
            MechanicalHddCount = MechanicalHddCount,
            SataSsdCount = SataSsdCount,
            NvmeDriveCount = NvmeDriveCount,
            RamStickCount = RamStickCount,
            EnableVrmLossModeling = EnableVrmLossModeling,
            EnableDynamicFanPhysics = EnableDynamicFanPhysics
        };
        EstimatedPeripheralsWatts = HardwareTdpHelper.InferPeripheralsPowerWatts(
            false, null, null, tempSettings, 0.0, fanSpeedPercent: 45.0, cpuWattsForVrm: 35.0);
    }

    [RelayCommand]
    private async Task TestSmartPlugAsync()
    {
        if (_smartPlugService == null)
        {
            SmartPlugTestStatus = "Smart plug service unavailable in this host.";
            return;
        }

        SmartPlugTestStatus = "Probing smart plug endpoint...";
        string provider = SelectedSmartPlugProvider?.Code ?? "ShellyGen2";
        var res = await _smartPlugService.ProbeEndpointAsync(provider, SmartPlugEndpoint);
        SmartPlugTestStatus = res.Message;
        if (res.Success)
        {
            StatusMessage = res.Message;
        }
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync()
    {
        var defaults = new AppSettings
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
        LoadFromSettings(defaults);

        try
        {
            _settingsService.SaveSettings(defaults);
            App.ApplyThemeToAllWindows(defaults.Theme);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to save default settings.");
            StatusMessage = $"Failed to reset settings: {ex.Message}";
            return;
        }

        try
        {
            var existingTariff = _powerService.GetActiveTariff();
            var tariff = new Tariff
            {
                Id = existingTariff?.Id ?? 0,
                Name = "Default",
                RatePerKWh = defaults.ElectricityTariffRate,
                CurrencyCode = defaults.CurrencyCode,
                CurrencySymbol = defaults.CurrencySymbol,
                IsActive = true
            };
            await _powerService.SetActiveTariffAsync(tariff);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to reset active tariff in database.");
            StatusMessage = $"Settings reset, but tariff database update failed: {ex.Message}";
            return;
        }
        StatusMessage = "Settings reset to defaults.";
    }
}
