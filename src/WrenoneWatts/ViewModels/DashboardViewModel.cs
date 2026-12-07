using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Dispatching;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using SkiaSharp;

namespace WrenoneWatts.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly IPowerService _powerService;
    private readonly ISettingsService _settingsService;
    private readonly IDatabaseService? _databaseService;
    private int _tickCounter;
    private double _lastInstantWatts;
    private double _lastForecastWatts;
    private double _cachedMonthKWh;
    private double? _learnedPeakRatio;
    private int _consecutiveHighIdleTicks;
    private bool _idleAlertDismissed;
    private bool _isSyncingUsageHours;
    private CancellationTokenSource? _saveHoursDebounceCts;
    private bool _isSyncingPsuSettings;
    private CancellationTokenSource? _savePsuDebounceCts;

    [ObservableProperty]
    private double _totalPower;

    [ObservableProperty]
    private double _totalMaxWatts = 500.0;

    [ObservableProperty]
    private string _totalPowerSubtitle = string.Empty;

    [ObservableProperty]
    private string _totalPowerConfidenceTag = "[Estimated]";

    [ObservableProperty]
    private double _cpuPower;

    [ObservableProperty]
    private double _cpuMaxWatts = 150.0;

    [ObservableProperty]
    private string _cpuPowerSubtitle = string.Empty;

    [ObservableProperty]
    private string _cpuPowerConfidenceTag = "[Measured]";

    [ObservableProperty]
    private double _gpuPower;

    [ObservableProperty]
    private double _gpuMaxWatts = 250.0;

    [ObservableProperty]
    private string _gpuPowerSubtitle = string.Empty;

    [ObservableProperty]
    private string _gpuPowerConfidenceTag = "[Measured]";

    [ObservableProperty]
    private double _otherPower;

    [ObservableProperty]
    private double _otherMaxWatts = 100.0;

    [ObservableProperty]
    private string _otherPowerSubtitle = string.Empty;

    [ObservableProperty]
    private string _otherPowerConfidenceTag = "[Estimated]";

    [ObservableProperty]
    private string _wallPowerNoticeText = "Initializing silicon telemetry...";

    // Cutting-Edge Power Analytics Strip
    [ObservableProperty]
    private string _rollingAvgWattsText = "-- W";

    [ObservableProperty]
    private string _p95P99WattsText = "-- / -- W";

    [ObservableProperty]
    private string _volatilityWattsText = "±0.0 W";

    [ObservableProperty]
    private string _psuLiveEfficiencyText = "--%";

    [ObservableProperty]
    private string _carbonRateText = "-- gCO₂/hr";

    [ObservableProperty]
    private string _networkUploadText = "0 B/s";

    [ObservableProperty]
    private string _networkDownloadText = "0 B/s";

    // Energy & Cost Totals
    [ObservableProperty]
    private string _todayEnergyText = "0.000 kWh";

    [ObservableProperty]
    private string _todayCostText = "$0.00";

    [ObservableProperty]
    private string _monthEnergyText = "0.00 kWh";

    [ObservableProperty]
    private string _monthCostText = "$0.00";

    [ObservableProperty]
    private string _lifetimeEnergyText = "0.00 kWh";

    [ObservableProperty]
    private string _lifetimeCostText = "$0.00";

    [ObservableProperty]
    private string _projectedDailyCostText = "$0.00/day";

    [ObservableProperty]
    private string _projectedMonthlyCostText = "$0.00/mo";

    [ObservableProperty]
    private string _instantBurnRateText = "$0.000/hr";

    [ObservableProperty]
    private double _dailyUsageHours = 24.0;

    [ObservableProperty]
    private string _dailyUsageHoursText = "24h / day";

    [ObservableProperty]
    private string _dailyForecastHeaderText = "Est. Daily (24h)";

    [ObservableProperty]
    private string _monthlyForecastHeaderText = "Est. Monthly (24h)";

    [ObservableProperty]
    private string _projectedDailyKWhText = "0.00 kWh/day";

    [ObservableProperty]
    private string _projectedMonthlyKWhText = "0.0 kWh/mo";

    // Everywhere Quick-Tune PSU Efficiency Controls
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
    private string _psuFlyoutPreviewText = string.Empty;

    public Microsoft.UI.Xaml.Visibility ManualPsuVisibility =>
        SelectedPsuRating == null || SelectedPsuRating.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility RatedPsuVisibility =>
        SelectedPsuRating != null && !SelectedPsuRating.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    // Session Tracker
    [ObservableProperty]
    private bool _isSessionActive;

    [ObservableProperty]
    private string _sessionButtonText = "Start Tracking";

    [ObservableProperty]
    private string _sessionStatusText = "Tracker Inactive";

    [ObservableProperty]
    private string _sessionElapsedText = "00:00:00";

    [ObservableProperty]
    private string _sessionAverageWattsText = "0.0 W";

    [ObservableProperty]
    private string _sessionPeakWattsText = "0.0 W";

    [ObservableProperty]
    private string _sessionEnergyWhText = "0.00 Wh";

    [ObservableProperty]
    private string _sessionCostText = "$0.0000";

    [ObservableProperty]
    private string _sessionExportMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdleAlertVisibility))]
    private bool _isIdleAlertActive;

    [ObservableProperty]
    private string _idleAlertText = string.Empty;

    public Microsoft.UI.Xaml.Visibility IdleAlertVisibility =>
        IsIdleAlertActive ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public ObservableCollection<ProcessMetricItem> TopProcesses { get; } = new();

    private readonly ObservableCollection<double> _powerHistoryValues = new();
    private readonly ObservableCollection<double> _netRecvHistoryValues = new();
    private readonly ObservableCollection<double> _netSentHistoryValues = new();

    public ISeries[] PowerSeries { get; }
    public ISeries[] NetworkSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] PowerYAxes { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis
        {
            MinLimit = 0,
            IsVisible = false
        }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] NetworkYAxes { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis
        {
            MinLimit = 0,
            IsVisible = false
        }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public DashboardViewModel(MetricAggregator aggregator, IPowerService powerService, ISettingsService settingsService, IDatabaseService? databaseService = null)
    {
        _aggregator = aggregator;
        _powerService = powerService;
        _settingsService = settingsService;
        _databaseService = databaseService;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_powerHistoryValues, history.Power);
        SeedHistory(_netRecvHistoryValues, history.NetworkRecv, 1024.0 * 1024.0);
        SeedHistory(_netSentHistoryValues, history.NetworkSent, 1024.0 * 1024.0);

        PowerSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Wall Power (W)",
                Values = _powerHistoryValues,
                Fill = new LinearGradientPaint(
                    new SKColor(255, 165, 0, 160),
                    new SKColor(255, 165, 0, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(255, 165, 0)) { StrokeThickness = 2.5f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        };

        NetworkSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Download",
                Values = _netRecvHistoryValues,
                Fill = new LinearGradientPaint(
                    new SKColor(51, 153, 255, 140),
                    new SKColor(51, 153, 255, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(51, 153, 255)) { StrokeThickness = 2.0f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            },
            new LineSeries<double>
            {
                Name = "Upload",
                Values = _netSentHistoryValues,
                Fill = null,
                Stroke = new SolidColorPaint(new SKColor(0, 212, 170)) { StrokeThickness = 2.0f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        };

        _isSyncingUsageHours = true;
        _isSyncingPsuSettings = true;
        try
        {
            var curSettings = _settingsService.CurrentSettings;
            double initialHours = curSettings.DailyUsageHours;
            DailyUsageHours = double.IsFinite(initialHours) && initialHours > 0
                ? Math.Clamp(Math.Round(initialHours * 2.0) / 2.0, 0.5, 24.0)
                : 24.0;

            SyncPsuPropertiesFromSettings(curSettings);
        }
        finally
        {
            _isSyncingUsageHours = false;
            _isSyncingPsuSettings = false;
        }

        var latest = _aggregator.LatestSnapshot;
        if (latest.Cpu.LogicalProcessorCount > 0 ||
            latest.Memory.TotalPhysicalBytes > 0 ||
            latest.Processes.AllProcesses.Count > 0 ||
            latest.Power.TotalSystemWatts > 0)
        {
            ApplySnapshot(latest, appendHistory: false);
        }
        else
        {
            RecalculateCostProjections();
            UpdateSessionDisplay();
        }

        _aggregator.SnapshotAvailable += OnSnapshotAvailable;
        _settingsService.SettingsChanged += (s, e) =>
        {
            EnqueueOnUi(() =>
            {
                if (Math.Abs(e.DailyUsageHours - DailyUsageHours) > 0.01)
                {
                    _isSyncingUsageHours = true;
                    try
                    {
                        DailyUsageHours = e.DailyUsageHours;
                    }
                    finally
                    {
                        _isSyncingUsageHours = false;
                    }
                }
                _isSyncingPsuSettings = true;
                try
                {
                    SyncPsuPropertiesFromSettings(e);
                }
                finally
                {
                    _isSyncingPsuSettings = false;
                }
                RecalculateCostProjections();
                _ = RefreshTotalsAsync();
                UpdateSessionDisplay();
            });
        };

        _ = RefreshTotalsAsync();
    }

    private void EnqueueOnUi(Action action)
    {
        if (_dispatcherQueue != null)
        {
            _dispatcherQueue.TryEnqueue(() => action());
        }
        else
        {
            action();
        }
    }

    private static void SeedHistory(ObservableCollection<double> target, double[] source, double divisor = 1.0)
    {
        int count = Math.Min(60, source.Length);
        int pad = 60 - count;
        for (int i = 0; i < pad; i++)
        {
            target.Add(0.0);
        }
        int start = source.Length - count;
        for (int i = 0; i < count; i++)
        {
            double v = source[start + i] / divisor;
            target.Add(double.IsFinite(v) && v >= 0.0 ? v : 0.0);
        }
    }

    partial void OnDailyUsageHoursChanged(double value)
    {
        double clamped = double.IsFinite(value) && value > 0
            ? Math.Clamp(Math.Round(value * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        RecalculateCostProjections();

        if (_isSyncingUsageHours || App.IsCaptureAutomationActive)
        {
            return;
        }

        _saveHoursDebounceCts?.Cancel();
        _saveHoursDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _saveHoursDebounceCts = cts;
        _ = SaveDailyUsageHoursDebouncedAsync(clamped, cts.Token);
    }

    private async Task SaveDailyUsageHoursDebouncedAsync(double hours, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            if (ct.IsCancellationRequested) return;
            PersistDailyUsageHours(hours);
        }
        catch (TaskCanceledException) { }
    }

    private void PersistDailyUsageHours(double hours)
    {
        double clamped = double.IsFinite(hours) && hours > 0
            ? Math.Clamp(Math.Round(hours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        var current = _settingsService.CurrentSettings;
        if (Math.Abs(current.DailyUsageHours - clamped) > 0.01)
        {
            var updated = current.Clone();
            updated.DailyUsageHours = clamped;
            _settingsService.SaveSettings(updated);
        }
    }

    [RelayCommand]
    public void SetUsageHoursPreset(string? hoursParam)
    {
        if (double.TryParse(hoursParam, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            double clamped = Math.Clamp(Math.Round(parsed * 2.0) / 2.0, 0.5, 24.0);
            _saveHoursDebounceCts?.Cancel();
            _isSyncingUsageHours = true;
            try
            {
                DailyUsageHours = clamped;
            }
            finally
            {
                _isSyncingUsageHours = false;
            }
            RecalculateCostProjections();
            if (!App.IsCaptureAutomationActive)
            {
                PersistDailyUsageHours(clamped);
            }
        }
    }

    private void SyncPsuPropertiesFromSettings(AppSettings s)
    {
        var matched = PsuRatings.FirstOrDefault(p => p.Code.Equals(s.PsuRatingCode, StringComparison.OrdinalIgnoreCase))
                      ?? PsuRatings.First(p => p.Code == "Gold");
        if (!ReferenceEquals(SelectedPsuRating, matched))
        {
            SelectedPsuRating = matched;
        }
        int rated = s.PsuRatedWatts > 0 ? Math.Clamp(s.PsuRatedWatts, 200, 2500) : 650;
        if (PsuRatedWatts != rated)
        {
            PsuRatedWatts = rated;
        }
        double eff = double.IsFinite(s.PsuEfficiencyPercent) ? Math.Clamp(s.PsuEfficiencyPercent, 50.0, 99.0) : 85.0;
        if (Math.Abs(PsuEfficiencyPercent - eff) > 0.05)
        {
            PsuEfficiencyPercent = eff;
        }
        UpdatePsuFlyoutPreview();
    }

    partial void OnSelectedPsuRatingChanged(PsuRatingOption? value)
    {
        if (value != null && !value.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase) && !_isSyncingPsuSettings)
        {
            _isSyncingPsuSettings = true;
            try
            {
                PsuEfficiencyPercent = value.EfficiencyPercent;
            }
            finally
            {
                _isSyncingPsuSettings = false;
            }
        }
        UpdatePsuFlyoutPreview();
        SchedulePsuSave();
    }

    partial void OnPsuRatedWattsChanged(int value)
    {
        UpdatePsuFlyoutPreview();
        SchedulePsuSave();
    }

    partial void OnPsuEfficiencyPercentChanged(double value)
    {
        UpdatePsuFlyoutPreview();
        SchedulePsuSave();
    }

    private void UpdatePsuFlyoutPreview()
    {
        string code = SelectedPsuRating?.Code ?? "Gold";
        if (code.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            PsuFlyoutPreviewText = $"Fixed {PsuEfficiencyPercent:F0}% across all loads";
            return;
        }

        double eIdle = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(PsuRatedWatts * 0.10, PsuRatedWatts, code, PsuEfficiencyPercent);
        double eMid = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(PsuRatedWatts * 0.50, PsuRatedWatts, code, PsuEfficiencyPercent);
        PsuFlyoutPreviewText = $"80+ {code} ({PsuRatedWatts}W): {eIdle:F1}% @ 10% · {eMid:F1}% @ 50%";
    }

    private void SchedulePsuSave()
    {
        if (_isSyncingPsuSettings || App.IsCaptureAutomationActive)
        {
            return;
        }

        _savePsuDebounceCts?.Cancel();
        _savePsuDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _savePsuDebounceCts = cts;
        string ratingCode = SelectedPsuRating?.Code ?? "Gold";
        int ratedWatts = Math.Clamp(PsuRatedWatts, 200, 2500);
        double effPct = Math.Clamp(double.IsFinite(PsuEfficiencyPercent) ? PsuEfficiencyPercent : 85.0, 50.0, 99.0);
        _ = SavePsuSettingsDebouncedAsync(ratingCode, ratedWatts, effPct, cts.Token);
    }

    private async Task SavePsuSettingsDebouncedAsync(string ratingCode, int ratedWatts, double effPct, CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct);
            if (ct.IsCancellationRequested) return;
            PersistPsuSettings(ratingCode, ratedWatts, effPct);
        }
        catch (TaskCanceledException) { }
    }

    private void PersistPsuSettings(string ratingCode, int ratedWatts, double effPct)
    {
        var cur = _settingsService.CurrentSettings;
        if (!string.Equals(cur.PsuRatingCode, ratingCode, StringComparison.OrdinalIgnoreCase) ||
            cur.PsuRatedWatts != ratedWatts ||
            Math.Abs(cur.PsuEfficiencyPercent - effPct) > 0.05)
        {
            var clone = cur.Clone();
            clone.PsuRatingCode = ratingCode;
            clone.PsuRatedWatts = ratedWatts;
            clone.PsuEfficiencyPercent = effPct;
            _settingsService.SaveSettings(clone);
        }
    }

    [RelayCommand]
    private void IncrementPsuWatts() => PsuRatedWatts = Math.Min(2500, PsuRatedWatts + 50);

    [RelayCommand]
    private void DecrementPsuWatts() => PsuRatedWatts = Math.Max(200, PsuRatedWatts - 50);

    [RelayCommand]
    private void SetCustomPsuPercent(string? pctParam)
    {
        if (double.TryParse(pctParam, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) &&
            double.IsFinite(pct))
        {
            double clamped = Math.Clamp(pct, 50.0, 99.0);
            _savePsuDebounceCts?.Cancel();
            _isSyncingPsuSettings = true;
            try
            {
                SelectedPsuRating = PsuRatings.FirstOrDefault(p => p.Code.Equals("Custom", StringComparison.OrdinalIgnoreCase));
                PsuEfficiencyPercent = clamped;
            }
            finally
            {
                _isSyncingPsuSettings = false;
            }
            UpdatePsuFlyoutPreview();
            if (!App.IsCaptureAutomationActive)
            {
                PersistPsuSettings("Custom", PsuRatedWatts, clamped);
            }
        }
    }

    private void RecalculateCostProjections()
    {
        double hours = double.IsFinite(DailyUsageHours) && DailyUsageHours > 0
            ? Math.Clamp(Math.Round(DailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        string hTag = PowerMathHelper.FormatHoursCompact(hours);
        DailyUsageHoursText = $"{hTag} / day";
        DailyForecastHeaderText = $"Est. Daily ({hTag})";
        MonthlyForecastHeaderText = $"Est. Monthly ({hTag})";

        double tariffRate = _powerService.GetActiveTariff().RatePerKWh;
        var curSettings = _settingsService.CurrentSettings;
        string symbol = curSettings.CurrencySymbol ?? "$";

        var proj = PowerMathHelper.CalculateProjectedUsage(
            _lastInstantWatts,
            _lastForecastWatts,
            hours,
            tariffRate,
            curSettings,
            DateTime.Now,
            _cachedMonthKWh,
            _learnedPeakRatio);

        InstantBurnRateText = $"{CurrencyHelper.FormatCost(proj.HourlyCost, symbol, 3)}/hr";
        ProjectedDailyCostText = $"{CurrencyHelper.FormatCost(proj.DailyCost, symbol, 2)}/day";
        ProjectedMonthlyCostText = $"{CurrencyHelper.FormatCost(proj.MonthlyCost, symbol, 2)}/mo";
        ProjectedDailyKWhText = $"{proj.DailyKWh:F2} kWh/day";
        ProjectedMonthlyKWhText = $"{proj.MonthlyKWh:F1} kWh/mo";
    }

    [RelayCommand]
    public void ToggleSession()
    {
        if (_powerService.IsSessionActive)
        {
            _powerService.PauseSession();
        }
        else
        {
            _powerService.StartSession();
        }
        UpdateSessionDisplay();
    }

    [RelayCommand]
    public void ResetSession()
    {
        _powerService.ResetSession();
        UpdateSessionDisplay();
        SessionExportMessage = "Session reset.";
    }

    [RelayCommand]
    public async Task ExportSessionCsvAsync()
    {
        try
        {
            string folder = AppDataPaths.GetExportsDirectory();
            string fileName = $"Session_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv";
            string path = Path.Combine(folder, fileName);
            await _powerService.ExportSessionCsvAsync(path);
            SessionExportMessage = $"Exported: {fileName}";
        }
        catch (Exception ex)
        {
            SessionExportMessage = $"Export failed: {ex.Message}";
        }
    }

    private void UpdateSessionDisplay()
    {
        var sess = _powerService.GetSessionSnapshot();
        string symbol = _settingsService.CurrentSettings.CurrencySymbol ?? "$";
        IsSessionActive = sess.IsTracking;
        SessionButtonText = sess.IsTracking ? "Pause Tracking" : (sess.Elapsed > TimeSpan.Zero ? "Resume Tracking" : "Start Tracking");
        SessionStatusText = sess.IsTracking
            ? $"Recording · Peak {sess.PeakWatts:F1}W · P95 {sess.P95Watts:F1}W"
            : (sess.Elapsed > TimeSpan.Zero ? "Session Paused" : "Tracker Inactive");
        SessionElapsedText = sess.Elapsed.ToString(@"hh\:mm\:ss");
        SessionAverageWattsText = $"{sess.AverageWatts:F1} W";
        SessionPeakWattsText = $"{sess.PeakWatts:F1} W";
        SessionEnergyWhText = $"{sess.TotalEnergyWh:F2} Wh";
        SessionCostText = CurrencyHelper.FormatCost(sess.EstimatedCost, symbol, 4);
    }

    private async Task RefreshTotalsAsync()
    {
        try
        {
            var totals = await _powerService.GetEnergyTotalsAsync();
            _cachedMonthKWh = totals.MonthKWh;
            var cur = _settingsService.CurrentSettings;
            if (_databaseService != null && cur.EnableTimeOfUsePricing && cur.ActiveUsageStartHour < 0)
            {
                _learnedPeakRatio = await _databaseService.GetEmpiricalPeakUsageRatioAsync(cur.PeakStartHour, cur.PeakEndHour, 30);
            }
            else
            {
                _learnedPeakRatio = null;
            }
            string symbol = cur.CurrencySymbol ?? "$";
            EnqueueOnUi(() =>
            {
                TodayEnergyText = $"{totals.TodayKWh:F3} kWh";
                TodayCostText = CurrencyHelper.FormatCost(totals.TodayCost, symbol, 2);
                MonthEnergyText = $"{totals.MonthKWh:F2} kWh";
                MonthCostText = CurrencyHelper.FormatCost(totals.MonthCost, symbol, 2);
                LifetimeEnergyText = $"{totals.LifetimeKWh:F2} kWh";
                LifetimeCostText = CurrencyHelper.FormatCost(totals.LifetimeCost, symbol, 2);
            });
        }
        catch { }
    }

    private void OnSnapshotAvailable(object? sender, SystemSnapshot snapshot)
    {
        EnqueueOnUi(() => ApplySnapshot(snapshot, appendHistory: true));
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool appendHistory)
    {
        var pwr = snapshot.Power;

        TotalMaxWatts = pwr.TotalMaxWatts;
        CpuMaxWatts = pwr.CpuMaxWatts;
        GpuMaxWatts = pwr.GpuMaxWatts;
        OtherMaxWatts = pwr.OtherMaxWatts;

        TotalPower = double.IsFinite(pwr.TotalSystemWatts) ? pwr.TotalSystemWatts : 0.0;
        TotalPowerSubtitle = pwr.IsBatteryDischargeVerified
            ? "Battery Shunt"
            : $"DC {pwr.DcSystemWatts:F1}W + {pwr.PsuConversionLossWatts:F1}W AC";
        TotalPowerConfidenceTag = pwr.TotalConfidenceTag;

        CpuPower = double.IsFinite(pwr.CpuWatts) ? pwr.CpuWatts : 0.0;
        CpuPowerSubtitle = pwr.CpuConfidenceTag.Contains("RAPL", StringComparison.OrdinalIgnoreCase)
            ? "Silicon RAPL"
            : (pwr.CpuConfidenceTag == "[Measured]" ? "MSR Sensor" : "DVFS Model");
        CpuPowerConfidenceTag = pwr.CpuConfidenceTag;

        GpuPower = double.IsFinite(pwr.GpuWatts) ? pwr.GpuWatts : 0.0;
        GpuPowerSubtitle = pwr.GpuConfidenceTag == "[Measured]" ? "Board Shunt" : "TGP Model";
        GpuPowerConfidenceTag = pwr.GpuConfidenceTag;

        OtherPower = double.IsFinite(pwr.EstimatedOtherWatts) ? pwr.EstimatedOtherWatts : 0.0;
        OtherPowerSubtitle = pwr.BatteryChargingWatts > 0.0
            ? $"Board + {pwr.BatteryChargingWatts:F0}W Charge"
            : "VRM / RAM / I/O";
        OtherPowerConfidenceTag = pwr.OtherConfidenceTag;

        WallPowerNoticeText = pwr.NoticeText;

        // Runaway High-Idle Power Waste Alert check
        var curSettings = _settingsService.CurrentSettings;
        if (curSettings.EnableIdleWasteAlert && !App.IsCaptureAutomationActive)
        {
            double thresholdW = curSettings.IdleWasteThresholdWatts > 20.0 ? curSettings.IdleWasteThresholdWatts : 90.0;
            bool isIdleUsage = snapshot.Cpu.TotalUsagePercent < 15.0 && snapshot.Gpu.UtilizationPercent < 15.0;
            if (isIdleUsage && pwr.TotalSystemWatts >= thresholdW)
            {
                _consecutiveHighIdleTicks++;
                if (_consecutiveHighIdleTicks >= 25 && !_idleAlertDismissed)
                {
                    var topApp = snapshot.Processes.TopCpuProcesses.FirstOrDefault();
                    string suspect = topApp != null && topApp.EstimatedWatts >= 1.0
                        ? $" Top consumer: {topApp.Name} ({topApp.EstimatedWatts:F1}W)."
                        : string.Empty;
                    IdleAlertText = $"High idle power waste detected: PC is nearly idle ({snapshot.Cpu.TotalUsagePercent:F0}% CPU, {snapshot.Gpu.UtilizationPercent:F0}% GPU) but pulling {pwr.TotalSystemWatts:F1}W at the wall.{suspect}";
                    IsIdleAlertActive = true;
                }
            }
            else
            {
                _consecutiveHighIdleTicks = 0;
                if (pwr.TotalSystemWatts < thresholdW - 10.0)
                {
                    _idleAlertDismissed = false;
                }
                IsIdleAlertActive = false;
            }
        }
        else
        {
            _consecutiveHighIdleTicks = 0;
            IsIdleAlertActive = false;
        }

        // Statistical Power Analytics Strip
        RollingAvgWattsText = $"{pwr.RollingAverageWatts:F1} W";
        P95P99WattsText = $"{pwr.P95Watts:F1} / {pwr.P99Watts:F1} W";
        VolatilityWattsText = $"±{pwr.VolatilityWatts:F1} W";
        PsuLiveEfficiencyText = pwr.IsBatteryDischargeVerified
            ? "Direct DC"
            : $"{pwr.EffectivePsuEfficiencyPercent:F1}% ({pwr.PsuLoadPercent:F0}% Load)";
        CarbonRateText = $"{pwr.CarbonGramsPerHour:F1} gCO₂e/hr";

        // Smart EWMA Cost Forecaster scaled to user's actual daily active hours + Instant Burn Rate
        _lastInstantWatts = pwr.TotalSystemWatts;
        _lastForecastWatts = pwr.RollingAverageWatts > 0 ? pwr.RollingAverageWatts : pwr.TotalSystemWatts;
        RecalculateCostProjections();

        NetworkDownloadText = FormatHelper.FormatBytesPerSec(snapshot.Network.TotalBytesReceivedPerSec);
        NetworkUploadText = FormatHelper.FormatBytesPerSec(snapshot.Network.TotalBytesSentPerSec);

        if (appendHistory)
        {
            UpdateHistoryCollection(_powerHistoryValues, pwr.TotalSystemWatts);
            UpdateHistoryCollection(_netRecvHistoryValues, snapshot.Network.TotalBytesReceivedPerSec / 1024.0 / 1024.0);
            UpdateHistoryCollection(_netSentHistoryValues, snapshot.Network.TotalBytesSentPerSec / 1024.0 / 1024.0);
        }

        // Sync Top 5 Processes without unnecessary collection churn when count matches
        var top5 = snapshot.Processes.TopCpuProcesses.Take(5).ToList();
        for (int i = 0; i < top5.Count; i++)
        {
            if (i < TopProcesses.Count)
                TopProcesses[i] = top5[i];
            else
                TopProcesses.Add(top5[i]);
        }
        while (TopProcesses.Count > top5.Count)
        {
            TopProcesses.RemoveAt(TopProcesses.Count - 1);
        }

        UpdateSessionDisplay();

        if (appendHistory)
        {
            _tickCounter++;
            if (_tickCounter % 5 == 0)
            {
                _ = RefreshTotalsAsync();
            }
        }
    }

    [RelayCommand]
    public void DismissIdleAlert()
    {
        _idleAlertDismissed = true;
        IsIdleAlertActive = false;
    }

    private static void UpdateHistoryCollection(ObservableCollection<double> collection, double newValue)
    {
        if (collection.Count >= 60)
        {
            collection.RemoveAt(0);
        }
        collection.Add(double.IsFinite(newValue) && newValue >= 0.0 ? newValue : 0.0);
    }
}
