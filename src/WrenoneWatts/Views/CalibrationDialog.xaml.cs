using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Windows.UI;

namespace WrenoneWatts.Views;

public sealed partial class CalibrationDialog : ContentDialog
{
    private static readonly Color DarkPrimaryColor = Color.FromArgb(255, 0x00, 0xD4, 0xAA);
    private static readonly Color LightPrimaryColor = Color.FromArgb(255, 0x00, 0x7A, 0x63);
    private static readonly Color DarkDangerColor = Color.FromArgb(255, 0xFF, 0x6B, 0x6B);
    private static readonly Color LightDangerColor = Color.FromArgb(255, 0xDC, 0x26, 0x26);

    private readonly IPowerService _powerService;
    private readonly IDatabaseService _databaseService;
    private readonly ISettingsService? _settingsService;
    private readonly IReadOnlyList<PsuRatingOption> _psuRatings = HardwareTdpHelper.PredefinedPsuRatings;
    private bool _isLoadingPsu;
    private double _lastUncalibratedWatts;

    public CalibrationDialog(IPowerService powerService, IDatabaseService databaseService)
    {
        this.InitializeComponent();
        _powerService = powerService;
        _databaseService = databaseService;
        _settingsService = App.Services.GetService<ISettingsService>();

        LoadPsuSelector();
        _ = LoadCurrentCalibrationAsync();
    }

    private void LoadPsuSelector()
    {
        if (PsuTierComboBox == null || PsuValueBox == null) return;
        _isLoadingPsu = true;
        try
        {
            PsuTierComboBox.ItemsSource = _psuRatings;
            var s = _settingsService?.CurrentSettings;
            string code = s?.PsuRatingCode ?? "Gold";
            var match = _psuRatings.FirstOrDefault(p => p.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                        ?? _psuRatings.First(p => p.Code == "Gold");
            PsuTierComboBox.SelectedItem = match;
            UpdatePsuValueBoxBounds(match, s?.PsuRatedWatts ?? 650, s?.PsuEfficiencyPercent ?? 85.0);
        }
        finally
        {
            _isLoadingPsu = false;
        }
    }

    private void UpdatePsuValueBoxBounds(PsuRatingOption option, int ratedWatts, double effPercent)
    {
        if (option.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            PsuValueBox.Minimum = 50;
            PsuValueBox.Maximum = 99;
            PsuValueBox.SmallChange = 1;
            PsuValueBox.Value = Math.Clamp(double.IsFinite(effPercent) ? effPercent : 85.0, 50.0, 99.0);
            PsuModeLabel.Text = "Flat Efficiency (%)";
        }
        else
        {
            PsuValueBox.Minimum = 200;
            PsuValueBox.Maximum = 2500;
            PsuValueBox.SmallChange = 50;
            PsuValueBox.Value = ratedWatts > 0 ? Math.Clamp(ratedWatts, 200, 2500) : 650;
            PsuModeLabel.Text = "Rated Watts (80+ Curve)";
        }
    }

    private void PsuProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingPsu || PsuTierComboBox.SelectedItem is not PsuRatingOption selected) return;
        _isLoadingPsu = true;
        try
        {
            var cur = _settingsService?.CurrentSettings;
            double eff = selected.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
                ? (cur?.PsuEfficiencyPercent ?? 85.0)
                : selected.EfficiencyPercent;
            UpdatePsuValueBoxBounds(selected, cur?.PsuRatedWatts ?? 650, eff);
        }
        finally
        {
            _isLoadingPsu = false;
        }
        PersistAndRefreshPsuFromDialog();
    }

    private void PsuValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoadingPsu || double.IsNaN(args.NewValue)) return;
        PersistAndRefreshPsuFromDialog();
    }

    private void PersistAndRefreshPsuFromDialog()
    {
        if (_settingsService == null || PsuTierComboBox.SelectedItem is not PsuRatingOption selected) return;
        var updated = _settingsService.CurrentSettings.Clone();
        updated.PsuRatingCode = selected.Code;
        if (selected.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            updated.PsuEfficiencyPercent = Math.Clamp(double.IsFinite(PsuValueBox.Value) ? PsuValueBox.Value : 85.0, 50.0, 99.0);
        }
        else
        {
            updated.PsuRatedWatts = Math.Clamp((int)Math.Round(double.IsFinite(PsuValueBox.Value) ? PsuValueBox.Value : 650.0), 200, 2500);
            updated.PsuEfficiencyPercent = selected.EfficiencyPercent;
        }

        if (!App.IsCaptureAutomationActive)
        {
            _settingsService.SaveSettings(updated);
        }

        var cal = _powerService.GetCurrentCalibration();
        var snap = _powerService.GetCurrentPower();
        _lastUncalibratedWatts = ComputeUncalibratedCurrentWatts(snap, cal);
        CurrentTotalText.Text = $"Current App Wall Power: {snap.TotalSystemWatts:F1} W  ({snap.TotalConfidenceTag})";
        UncalibratedBaseText.Text = $"Uncalibrated Base AC: {_lastUncalibratedWatts:F1} W  (DC Rails: {snap.DcSystemWatts:F1} W @ {snap.EffectivePsuEfficiencyPercent:F1}% PSU)";
    }

    private static bool TryParseFlexible(string? text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
            return true;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value))
            return true;
        value = 0.0;
        return false;
    }

    private static bool TryParseNonNegativeWattage(string? text, out double value) =>
        TryParseFlexible(text, out value) && value >= 0.0;

    private void SetValidationMessage(string message, bool isError = false)
    {
        bool isLight = this.ActualTheme == ElementTheme.Light;
        string themeKey = isLight ? "Light" : "Dark";
        string brushKey = isError ? "PulseDangerBrush" : "PulseAccentPrimaryBrush";
        Color fallbackColor = isError
            ? (isLight ? LightDangerColor : DarkDangerColor)
            : (isLight ? LightPrimaryColor : DarkPrimaryColor);

        Brush brush;
        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(brushKey, out var brushObj) &&
            brushObj is Brush themeBrush)
        {
            brush = themeBrush;
        }
        else
        {
            brush = new SolidColorBrush(fallbackColor);
        }

        ValidationText.Foreground = brush;
        ValidationText.Text = message;
    }

    private double ComputeUncalibratedCurrentWatts(PowerSnapshot snapshot, Calibration currentCal)
    {
        double total = double.IsFinite(snapshot.TotalSystemWatts) ? snapshot.TotalSystemWatts : 0.0;
        double offset = double.IsFinite(currentCal.OffsetW) ? currentCal.OffsetW : 0.0;
        double scale = double.IsFinite(currentCal.ScaleMultiplier) && Math.Abs(currentCal.ScaleMultiplier) > 0.01
            ? currentCal.ScaleMultiplier
            : 1.0;
        return Math.Max(1.0, Math.Round((total - offset) / scale, 1));
    }

    private async Task LoadCurrentCalibrationAsync()
    {
        try
        {
            var cal = await _databaseService.GetCalibrationAsync("System") ?? _powerService.GetCurrentCalibration();
            double scale = cal != null && double.IsFinite(cal.ScaleMultiplier) ? cal.ScaleMultiplier : 1.0;
            double offset = cal != null && double.IsFinite(cal.OffsetW) ? cal.OffsetW : 0.0;

            ScaleBox.Text = scale.ToString("F3", CultureInfo.InvariantCulture);
            OffsetBox.Text = offset.ToString("F1", CultureInfo.InvariantCulture);

            var snapshot = _powerService.GetCurrentPower();
            _lastUncalibratedWatts = ComputeUncalibratedCurrentWatts(snapshot, new Calibration { ScaleMultiplier = scale, OffsetW = offset });

            CurrentTotalText.Text = $"Current App Wall Power: {snapshot.TotalSystemWatts:F1} W  ({snapshot.TotalConfidenceTag})";
            UncalibratedBaseText.Text = $"Uncalibrated Base AC: {_lastUncalibratedWatts:F1} W  (DC Rails: {snapshot.DcSystemWatts:F1} W @ {snapshot.EffectivePsuEfficiencyPercent:F1}% PSU)";

            if (snapshot.IsBatteryDischargeVerified)
            {
                BatteryDischargeText.Visibility = Visibility.Visible;
                BatteryDischargeText.Text = $"Battery Hardware Shunt Ground Truth: {snapshot.TotalSystemWatts:F1} W";
                AutoBatteryButton.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to load current calibration state.");
            ScaleBox.Text = "1.000";
            OffsetBox.Text = "0.0";
            SetValidationMessage("Could not load saved calibration; showing default 1.000x / 0.0W.", isError: true);
        }
    }

    private void GrabIdle_Click(object sender, RoutedEventArgs e)
    {
        var cal = _powerService.GetCurrentCalibration();
        var snap = _powerService.GetCurrentPower();
        double uncal = ComputeUncalibratedCurrentWatts(snap, cal);
        AppIdleBox.Text = uncal.ToString("F1", CultureInfo.InvariantCulture);
        SetValidationMessage($"Captured current uncalibrated idle power ({uncal:F1} W). Enter your wall meter's idle reading next.");
    }

    private void GrabLoad_Click(object sender, RoutedEventArgs e)
    {
        var cal = _powerService.GetCurrentCalibration();
        var snap = _powerService.GetCurrentPower();
        double uncal = ComputeUncalibratedCurrentWatts(snap, cal);
        AppLoadBox.Text = uncal.ToString("F1", CultureInfo.InvariantCulture);
        SetValidationMessage($"Captured current uncalibrated load power ({uncal:F1} W). Enter your wall meter's load reading next.");
    }

    private void SolveTwoPoint_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseNonNegativeWattage(AppIdleBox.Text, out double appIdle) ||
            !TryParseNonNegativeWattage(MeterIdleBox.Text, out double meterIdle))
        {
            SetValidationMessage("Enter valid non-negative wattages for at least App Idle (W) and Meter Idle (W).", isError: true);
            return;
        }

        // If Load boxes are empty, perform 1-Point Instant Offset Match!
        if (string.IsNullOrWhiteSpace(AppLoadBox.Text) && string.IsNullOrWhiteSpace(MeterLoadBox.Text))
        {
            double singleOffset = Math.Round(Math.Clamp(meterIdle - appIdle, -150.0, 250.0), 2);
            ScaleBox.Text = "1.000";
            OffsetBox.Text = singleOffset.ToString("F2", CultureInfo.InvariantCulture);
            SetValidationMessage($"Solved 1-Point Offset: Scale = 1.000x, Offset = {singleOffset:+0.00;-0.00;0.00} W.");
            return;
        }

        if (!TryParseNonNegativeWattage(AppLoadBox.Text, out double appLoad) ||
            !TryParseNonNegativeWattage(MeterLoadBox.Text, out double meterLoad))
        {
            SetValidationMessage("Please enter valid non-negative load wattages or leave both load fields blank for 1-point match.", isError: true);
            return;
        }

        var (solvedScale, solvedOffset) = PowerMathHelper.SolveTwoPointCalibration(appIdle, meterIdle, appLoad, meterLoad);
        ScaleBox.Text = solvedScale.ToString("F3", CultureInfo.InvariantCulture);
        OffsetBox.Text = solvedOffset.ToString("F2", CultureInfo.InvariantCulture);
        SetValidationMessage($"Solved Exact 2-Point Fit: Scale = {solvedScale:F3}x, Offset = {solvedOffset:+0.00;-0.00;0.00} W.");
    }

    private void AutoCalibrate_Click(object sender, RoutedEventArgs e)
    {
        var snapshot = _powerService.GetCurrentPower();
        if (snapshot.IsBatteryDischargeVerified && double.IsFinite(snapshot.TotalSystemWatts))
        {
            var aggregator = App.Services.GetService<MetricAggregator>();
            var latest = aggregator?.LatestSnapshot;

            bool isIntegratedGpu = latest?.Gpu.IsIntegrated ?? false;
            bool isCpuMeasured = snapshot.CpuConfidenceTag.Contains("Measured", StringComparison.OrdinalIgnoreCase);
            bool isGpuMeasured = snapshot.GpuConfidenceTag.Contains("Measured", StringComparison.OrdinalIgnoreCase);
            double nonOverlappingGpuDcW = (isIntegratedGpu && isCpuMeasured && !isGpuMeasured) ? 0.0 : snapshot.GpuWatts;
            double diskActivePct = latest?.Disk.ActiveTimePercent ?? 0.0;

            double modeledPeripherals = HardwareTdpHelper.InferPeripheralsPowerWatts(
                hasBattery: true,
                mbPower: null,
                dramPower: null,
                settings: null,
                diskActivePercent: diskActivePct);
            double modeledDcBaseline = snapshot.CpuWatts + nonOverlappingGpuDcW + modeledPeripherals;
            double diff = Math.Clamp(Math.Round(snapshot.TotalSystemWatts - modeledDcBaseline, 1), -150.0, 250.0);

            OffsetBox.Text = diff.ToString("F1", CultureInfo.InvariantCulture);
            ScaleBox.Text = "1.000";
            SetValidationMessage($"Matched to battery shunt ({snapshot.TotalSystemWatts:F1} W vs {modeledDcBaseline:F1} W modeled DC): Offset = {diff:+0.0;-0.0;0.0} W.");
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (TryParseFlexible(OffsetBox.Text, out double offset) &&
                TryParseFlexible(ScaleBox.Text, out double scale))
            {
                scale = Math.Clamp(scale, 0.50, 2.00);
                offset = Math.Clamp(offset, -150.0, 250.0);

                var cal = new Calibration
                {
                    Component = "System",
                    OffsetW = offset,
                    ScaleMultiplier = scale
                };
                await _powerService.ApplyCalibrationAsync(cal);
            }
            else
            {
                args.Cancel = true;
                SetValidationMessage("Invalid Scale or Offset value. Please enter finite numeric values.", isError: true);
            }
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            Serilog.Log.Error(ex, "Failed to save calibration.");
            SetValidationMessage($"Failed to save calibration: {ex.Message}", isError: true);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var defaultCal = new Calibration
            {
                Component = "System",
                OffsetW = 0.0,
                ScaleMultiplier = 1.0
            };
            await _powerService.ApplyCalibrationAsync(defaultCal);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            Serilog.Log.Error(ex, "Failed to reset calibration.");
            SetValidationMessage($"Failed to reset calibration: {ex.Message}", isError: true);
        }
        finally
        {
            deferral.Complete();
        }
    }
}
