using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Dispatching;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using SkiaSharp;

namespace WrenoneWatts.ViewModels;

public sealed record AnalyticsPeriodOption(string Key, string DisplayName, TimeSpan Lookback);

public sealed record AppCostDisplayItem
{
    public string AppName { get; init; } = string.Empty;
    public string EnergyText { get; init; } = "0.00 Wh";
    public string CostText { get; init; } = "$0.00";
    public string PeakWattsText { get; init; } = "0.0 W peak";
    public double SharePercent { get; init; }
}

public partial class AnalyticsViewModel : ObservableObject
{
    private readonly IDatabaseService _databaseService;
    private readonly IPowerService _powerService;
    private readonly ISettingsService _settingsService;
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    public ObservableCollection<AnalyticsPeriodOption> PeriodOptions { get; } = new()
    {
        new AnalyticsPeriodOption("24h", "Last 24 Hours (Hourly)", TimeSpan.FromHours(24)),
        new AnalyticsPeriodOption("7d", "Last 7 Days (Daily)", TimeSpan.FromDays(7)),
        new AnalyticsPeriodOption("30d", "Last 30 Days (Daily)", TimeSpan.FromDays(30))
    };

    [ObservableProperty]
    private AnalyticsPeriodOption _selectedPeriod;

    [ObservableProperty]
    private string _totalEnergyKWhText = "0.000 kWh";

    [ObservableProperty]
    private string _totalCostText = "$0.00";

    [ObservableProperty]
    private string _averageActiveWattsText = "0.0 W";

    [ObservableProperty]
    private string _peakShareText = "0.0% Peak";

    [ObservableProperty]
    private string _peakShareSubtitle = "Off-Peak: 100.0%";

    [ObservableProperty]
    private string _railSplitSummaryText = "CPU 0% · GPU 0% · Sys 0%";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppDataVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyAppVisibility))]
    private bool _hasAppData;

    public Microsoft.UI.Xaml.Visibility HasAppDataVisibility =>
        HasAppData ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility EmptyAppVisibility =>
        HasAppData ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public ObservableCollection<AppCostDisplayItem> TopApps { get; } = new();

    private readonly ObservableCollection<double> _cpuWhSeries = new();
    private readonly ObservableCollection<double> _gpuWhSeries = new();
    private readonly ObservableCollection<double> _otherWhSeries = new();
    private readonly ObservableCollection<string> _axisLabels = new();

    public ISeries[] EnergyChartSeries { get; }
    public ICartesianAxis[] EnergyXAxes { get; }
    public ICartesianAxis[] EnergyYAxes { get; }
    public SolidColorPaint ChartLegendTextPaint { get; } = new(new SKColor(156, 163, 175));

    private List<(string BucketLabel, double TotalWh, double CpuWh, double GpuWh, double OtherWh, double Cost)> _lastExportRows = new();

    public AnalyticsViewModel(
        IDatabaseService databaseService,
        IPowerService powerService,
        ISettingsService settingsService,
        MetricAggregator aggregator)
    {
        _databaseService = databaseService;
        _powerService = powerService;
        _settingsService = settingsService;
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _selectedPeriod = PeriodOptions[1]; // Default 7d Daily view

        EnergyChartSeries = new ISeries[]
        {
            new StackedColumnSeries<double>
            {
                Name = "CPU (Wh)",
                Values = _cpuWhSeries,
                Fill = new SolidColorPaint(new SKColor(0, 212, 170))
            },
            new StackedColumnSeries<double>
            {
                Name = "GPU (Wh)",
                Values = _gpuWhSeries,
                Fill = new SolidColorPaint(new SKColor(16, 185, 129))
            },
            new StackedColumnSeries<double>
            {
                Name = "System & AC (Wh)",
                Values = _otherWhSeries,
                Fill = new SolidColorPaint(new SKColor(255, 179, 0))
            }
        };

        EnergyXAxes = new ICartesianAxis[]
        {
            new Axis
            {
                Labels = _axisLabels,
                LabelsPaint = new SolidColorPaint(new SKColor(150, 155, 165)),
                TextSize = 11
            }
        };

        EnergyYAxes = new ICartesianAxis[]
        {
            new Axis
            {
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(150, 155, 165)),
                SeparatorsPaint = new SolidColorPaint(new SKColor(120, 125, 135, 45)),
                TextSize = 11,
                Name = "Wh",
                NamePaint = new SolidColorPaint(new SKColor(150, 155, 165)),
                NameTextSize = 11
            }
        };
    }

    partial void OnSelectedPeriodChanged(AnalyticsPeriodOption value)
    {
        _ = RefreshAsync();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            var period = SelectedPeriod ?? PeriodOptions[1];
            var settings = _settingsService.CurrentSettings;
            string symbol = settings.CurrencySymbol ?? "$";

            var historyRows = (await _databaseService.GetHistoryAsync(period.Lookback, "Hour").ConfigureAwait(false)).ToList();
            var dbApps = (await _databaseService.GetTopAppEnergyAsync(period.Lookback, 12).ConfigureAwait(false)).ToList();
            var liveApps = _aggregator.GetUnflushedAppEnergySnapshot();
            var sessionApps = _aggregator.GetSessionAppEnergySnapshot();
            var totals = await _powerService.GetEnergyTotalsAsync().ConfigureAwait(false);
            double effectiveInstantRate = settings.EnableTimeOfUsePricing || settings.EnableTieredSlabPricing || settings.UtilityTaxAndSurchargePercent > 0.001
                ? PowerMathHelper.GetEffectiveInstantRate(settings, DateTime.Now, totals.MonthKWh)
                : Math.Max(0.0, _powerService.GetActiveTariff().RatePerKWh);

            // Merge SQLite persisted app Wh + live unflushed app Wh
            var appMerge = new Dictionary<string, (double Wh, double PeakW)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in dbApps)
            {
                appMerge[row.AppName] = (row.TotalEnergyWh, row.PeakWatts);
            }
            IEnumerable<AppEnergyRecord> liveSource = liveApps.Count > 0
                ? liveApps
                : sessionApps.Select(s => new AppEnergyRecord(s.AppName, s.TotalEnergyWh, s.PeakWatts));
            foreach (var rec in liveSource)
            {
                if (dbApps.Count > 0 && liveApps.Count == 0) continue; // Avoid double-counting already flushed session history
                if (appMerge.TryGetValue(rec.AppName, out var cur))
                {
                    appMerge[rec.AppName] = (cur.Wh + rec.EnergyWh, Math.Max(cur.PeakW, rec.PeakWatts));
                }
                else
                {
                    appMerge[rec.AppName] = (rec.EnergyWh, rec.PeakWatts);
                }
            }

            // Compute chart buckets + KPI stats
            var bucketMap = new SortedDictionary<DateTime, (string Label, double TotalWh, double CpuWh, double GpuWh, double OtherWh, double Cost, double PeakWh)>();
            double sumTotalWh = 0.0;
            double sumCpuWh = 0.0;
            double sumGpuWh = 0.0;
            double sumOtherWh = 0.0;
            double sumPeakWh = 0.0;
            double sumCost = 0.0;
            int activeHourBuckets = 0;

            foreach (var h in historyRows)
            {
                if (!double.IsFinite(h.EnergyConsumedWh) || h.EnergyConsumedWh <= 0) continue;

                var utc = h.Timestamp.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(h.Timestamp, DateTimeKind.Utc)
                    : h.Timestamp.ToUniversalTime();
                var local = utc.ToLocalTime();

                DateTime key = period.Key == "24h"
                    ? new DateTime(local.Year, local.Month, local.Day, local.Hour, 0, 0)
                    : new DateTime(local.Year, local.Month, local.Day, 0, 0, 0);
                string label = period.Key == "24h"
                    ? local.ToString("HH:00", CultureInfo.InvariantCulture)
                    : local.ToString("MMM dd", CultureInfo.InvariantCulture);

                double bucketCost = (h.EnergyConsumedWh / 1000.0) * PowerMathHelper.GetEffectiveInstantRate(settings, local, totals.MonthKWh);
                bool isPeak = settings.EnableTimeOfUsePricing && PowerMathHelper.IsPeakHour(local.Hour, settings.PeakStartHour, settings.PeakEndHour);
                double pWh = isPeak ? h.EnergyConsumedWh : 0.0;

                if (bucketMap.TryGetValue(key, out var existing))
                {
                    bucketMap[key] = (
                        existing.Label,
                        existing.TotalWh + h.EnergyConsumedWh,
                        existing.CpuWh + h.CpuEnergyWh,
                        existing.GpuWh + h.GpuEnergyWh,
                        existing.OtherWh + h.OtherEnergyWh,
                        existing.Cost + bucketCost,
                        existing.PeakWh + pWh);
                }
                else
                {
                    bucketMap[key] = (label, h.EnergyConsumedWh, h.CpuEnergyWh, h.GpuEnergyWh, h.OtherEnergyWh, bucketCost, pWh);
                }

                sumTotalWh += h.EnergyConsumedWh;
                sumCpuWh += h.CpuEnergyWh;
                sumGpuWh += h.GpuEnergyWh;
                sumOtherWh += h.OtherEnergyWh;
                sumPeakWh += pWh;
                sumCost += bucketCost;
                activeHourBuckets++;
            }

            // If SQLite is still empty on first run, seed live snapshot bucket so Analytics stays informative
            if (bucketMap.Count == 0)
            {
                var pwr = _aggregator.LatestSnapshot.Power;
                var nowLocal = DateTime.Now;
                double liveScaleWh = Math.Max(0.1, pwr.TotalSystemWatts);
                double rawSum = Math.Max(0.1, pwr.CpuWatts + pwr.GpuWatts + pwr.EstimatedOtherWatts);
                double cpuRatio = pwr.CpuWatts / rawSum;
                double gpuRatio = pwr.GpuWatts / rawSum;
                double otherRatio = Math.Max(0.0, 1.0 - cpuRatio - gpuRatio);
                double seedWh = Math.Max(totals.TodayKWh * 1000.0, liveScaleWh / 60.0);

                DateTime key = period.Key == "24h"
                    ? new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, 0, 0)
                    : nowLocal.Date;
                string lbl = period.Key == "24h"
                    ? nowLocal.ToString("HH:00", CultureInfo.InvariantCulture)
                    : nowLocal.ToString("MMM dd", CultureInfo.InvariantCulture);

                bucketMap[key] = (lbl, seedWh, seedWh * cpuRatio, seedWh * gpuRatio, seedWh * otherRatio, (seedWh / 1000.0) * effectiveInstantRate, 0.0);
                sumTotalWh = seedWh;
                sumCpuWh = seedWh * cpuRatio;
                sumGpuWh = seedWh * gpuRatio;
                sumOtherWh = seedWh * otherRatio;
                sumCost = (seedWh / 1000.0) * effectiveInstantRate;
            }

            double peakPct = sumTotalWh > 0 ? Math.Clamp((sumPeakWh / sumTotalWh) * 100.0, 0.0, 100.0) : 0.0;
            double avgW = activeHourBuckets > 0
                ? sumTotalWh / activeHourBuckets
                : _aggregator.LatestSnapshot.Power.RollingAverageWatts;

            double cpuPct = sumTotalWh > 0 ? Math.Round((sumCpuWh / sumTotalWh) * 100.0, 0) : 0.0;
            double gpuPct = sumTotalWh > 0 ? Math.Round((sumGpuWh / sumTotalWh) * 100.0, 0) : 0.0;
            double otherPct = Math.Max(0.0, 100.0 - cpuPct - gpuPct);

            var orderedApps = appMerge
                .OrderByDescending(kvp => kvp.Value.Wh)
                .Take(10)
                .ToList();
            double maxAppWh = orderedApps.Count > 0 ? Math.Max(0.001, orderedApps[0].Value.Wh) : 1.0;

            var uiApps = orderedApps.Select(kvp =>
            {
                double wh = kvp.Value.Wh;
                double cost = (wh / 1000.0) * effectiveInstantRate;
                string whFmt = wh >= 1000.0 ? $"{wh / 1000.0:F2} kWh" : $"{wh:F2} Wh";
                return new AppCostDisplayItem
                {
                    AppName = kvp.Key,
                    EnergyText = whFmt,
                    CostText = CurrencyHelper.FormatCost(cost, symbol, 3),
                    PeakWattsText = $"{kvp.Value.PeakW:F1} W peak",
                    SharePercent = Math.Clamp((wh / maxAppWh) * 100.0, 4.0, 100.0)
                };
            }).ToList();

            var exportRows = bucketMap.Values
                .Select(b => (b.Label, b.TotalWh, b.CpuWh, b.GpuWh, b.OtherWh, b.Cost))
                .ToList();

            void ApplyToUi()
            {
                _cpuWhSeries.Clear();
                _gpuWhSeries.Clear();
                _otherWhSeries.Clear();
                _axisLabels.Clear();

                foreach (var b in bucketMap.Values)
                {
                    _axisLabels.Add(b.Label);
                    _cpuWhSeries.Add(Math.Round(b.CpuWh, 1));
                    _gpuWhSeries.Add(Math.Round(b.GpuWh, 1));
                    _otherWhSeries.Add(Math.Round(b.OtherWh, 1));
                }

                TotalEnergyKWhText = $"{sumTotalWh / 1000.0:F3} kWh";
                TotalCostText = CurrencyHelper.FormatCost(sumCost, symbol, 2);
                AverageActiveWattsText = $"{avgW:F1} W";
                PeakShareText = settings.EnableTimeOfUsePricing ? $"{peakPct:F1}% Peak" : "Flat Tariff";
                PeakShareSubtitle = settings.EnableTimeOfUsePricing
                    ? $"Off-Peak: {100.0 - peakPct:F1}%"
                    : "Set TOU in Settings";
                RailSplitSummaryText = $"CPU {cpuPct:F0}% · GPU {gpuPct:F0}% · Sys {otherPct:F0}%";

                TopApps.Clear();
                foreach (var item in uiApps)
                {
                    TopApps.Add(item);
                }
                HasAppData = TopApps.Count > 0;
                _lastExportRows = exportRows;
                StatusMessage = $"Updated ({period.DisplayName})";
            }

            if (_dispatcherQueue != null)
            {
                _dispatcherQueue.TryEnqueue(ApplyToUi);
            }
            else
            {
                ApplyToUi();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Analytics refresh failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ExportAnalyticsCsvAsync()
    {
        try
        {
            string folder = AppDataPaths.GetExportsDirectory();
            string periodKey = SelectedPeriod?.Key ?? "7d";
            string fileName = $"Analytics_{periodKey}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv";
            string path = Path.Combine(folder, fileName);

            var sb = new StringBuilder();
            sb.AppendLine("Bucket,TotalWh,CpuWh,GpuWh,SystemAndAcLossWh,EstimatedCost");
            foreach (var r in _lastExportRows)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"\"{r.BucketLabel}\",{r.TotalWh:F2},{r.CpuWh:F2},{r.GpuWh:F2},{r.OtherWh:F2},{r.Cost:F4}");
            }

            await File.WriteAllTextAsync(path, sb.ToString()).ConfigureAwait(false);
            void SetMsg() => StatusMessage = $"Exported: {fileName}";
            if (_dispatcherQueue != null) _dispatcherQueue.TryEnqueue(SetMsg);
            else SetMsg();
        }
        catch (Exception ex)
        {
            StatusMessage = $"CSV export failed: {ex.Message}";
        }
    }
}
