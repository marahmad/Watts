using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Dispatching;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using SkiaSharp;

namespace WrenoneWatts.ViewModels;

public partial class CoreItem : ObservableObject
{
    [ObservableProperty]
    private string _label = string.Empty;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _wattText = string.Empty;

    public CoreItem(string label, double percent, string wattText = "")
    {
        _label = label;
        _percent = percent;
        _wattText = wattText;
    }
}

public partial class CpuViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    [ObservableProperty]
    private string _processorName = "Processor";

    [ObservableProperty]
    private double _totalUsage;

    [ObservableProperty]
    private string _baseSpeedText = "-- GHz";

    [ObservableProperty]
    private string _currentSpeedText = "-- GHz";

    [ObservableProperty]
    private string _peakSpeedText = "-- GHz";

    [ObservableProperty]
    private string _packagePowerText = "-- W";

    [ObservableProperty]
    private string _socPowerText = "-- W";

    [ObservableProperty]
    private string _efficiencyText = "-- GHz/W";

    [ObservableProperty]
    private string _temperatureText = "--°C";

    [ObservableProperty]
    private string _thermalStatusSubtitle = string.Empty;

    [ObservableProperty]
    private int _coreCount;

    [ObservableProperty]
    private int _threadCount;

    [ObservableProperty]
    private string _uptimeText = "--";

    public ObservableCollection<CoreItem> CoreItems { get; } = new();

    private readonly ObservableCollection<double> _historyValues = new();
    private readonly ObservableCollection<double> _powerHistoryValues = new();

    public ISeries[] CpuChartSeries { get; }
    public ISeries[] CpuPowerChartSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesPercent { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, MaxLimit = 100, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesPower { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public CpuViewModel(MetricAggregator aggregator)
    {
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_historyValues, history.Cpu);
        SeedHistory(_powerHistoryValues, history.Power);

        CpuChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "CPU Utilization (%)",
                Values = _historyValues,
                Fill = new LinearGradientPaint(
                    new SKColor(0, 212, 170, 160),
                    new SKColor(0, 212, 170, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(0, 212, 170)) { StrokeThickness = 2.5f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        };

        CpuPowerChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Package Power (W)",
                Values = _powerHistoryValues,
                Fill = new LinearGradientPaint(
                    new SKColor(255, 179, 0, 130),
                    new SKColor(255, 179, 0, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(255, 179, 0)) { StrokeThickness = 2.2f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        };

        var latest = _aggregator.LatestSnapshot;
        if (latest.Cpu.LogicalProcessorCount > 0 || latest.Cpu.CoreCount > 0 || !string.IsNullOrWhiteSpace(latest.Cpu.ProcessorName))
        {
            ApplySnapshot(latest, appendHistory: false);
        }

        _aggregator.SnapshotAvailable += OnSnapshotAvailable;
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

    private static void SeedHistory(ObservableCollection<double> target, double[] source)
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
            double v = source[start + i];
            target.Add(double.IsFinite(v) && v >= 0.0 ? v : 0.0);
        }
    }

    private void OnSnapshotAvailable(object? sender, SystemSnapshot snapshot)
    {
        EnqueueOnUi(() => ApplySnapshot(snapshot, appendHistory: true));
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool appendHistory)
    {
        var cpu = snapshot.Cpu;
        var pwr = snapshot.Power;

        ProcessorName = string.IsNullOrWhiteSpace(cpu.ProcessorName) ? "Processor" : cpu.ProcessorName;
        TotalUsage = double.IsFinite(cpu.TotalUsagePercent) ? cpu.TotalUsagePercent : 0.0;
        BaseSpeedText = FormatHelper.FormatGhz(cpu.BaseClockGhz);
        CurrentSpeedText = FormatHelper.FormatGhz(cpu.CurrentClockGhz);
        PeakSpeedText = FormatHelper.FormatGhz(cpu.PeakClockGhz > 0 ? cpu.PeakClockGhz : cpu.CurrentClockGhz);

        PackagePowerText = $"{pwr.CpuWatts:F1} W {pwr.CpuConfidenceTag}";
        SocPowerText = cpu.SocUncorePowerWatts.HasValue ? $"{cpu.SocUncorePowerWatts.Value:F1} W" : "Integrated";

        if (pwr.CpuWatts > 0.5 && cpu.CurrentClockGhz > 0)
        {
            double ghzPerWatt = (cpu.CurrentClockGhz * Math.Max(1, cpu.CoreCount) * (Math.Max(5.0, cpu.TotalUsagePercent) / 100.0)) / pwr.CpuWatts;
            EfficiencyText = $"{ghzPerWatt:F2} eff GHz/W";
        }
        else
        {
            EfficiencyText = "-- GHz/W";
        }

        if (cpu.TemperatureCelsius.HasValue)
        {
            TemperatureText = FormatHelper.FormatCelsius(cpu.TemperatureCelsius);
            ThermalStatusSubtitle = $"Package Thermal ({TemperatureText}) · Silicon Power History (60s)";
        }
        else
        {
            TemperatureText = "Admin Ring-0 Req.";
            ThermalStatusSubtitle = "CPU Silicon Package Power History (60s) — Direct RAPL Telemetry";
        }

        CoreCount = cpu.CoreCount;
        ThreadCount = cpu.LogicalProcessorCount;
        UptimeText = FormatHelper.FormatUptime(cpu.UpTime);

        // In-place update of per-thread/core items (zero UI flicker!)
        int smtRatio = cpu.CorePowerWatts.Length > 0 && cpu.CoreUsagePercents.Length >= cpu.CorePowerWatts.Length
            ? Math.Max(1, cpu.CoreUsagePercents.Length / cpu.CorePowerWatts.Length)
            : 0;

        for (int i = 0; i < cpu.CoreUsagePercents.Length; i++)
        {
            string wattBadge = string.Empty;
            if (smtRatio > 0)
            {
                int physCore = i / smtRatio;
                if (physCore < cpu.CorePowerWatts.Length && i % smtRatio == 0)
                {
                    wattBadge = $"{cpu.CorePowerWatts[physCore]:F2}W";
                }
            }

            string label = smtRatio == 2 ? $"T{i} (C{i / 2})" : $"Core {i}";
            if (i < CoreItems.Count)
            {
                CoreItems[i].Label = label;
                CoreItems[i].Percent = cpu.CoreUsagePercents[i];
                CoreItems[i].WattText = wattBadge;
            }
            else
            {
                CoreItems.Add(new CoreItem(label, cpu.CoreUsagePercents[i], wattBadge));
            }
        }
        while (CoreItems.Count > cpu.CoreUsagePercents.Length)
        {
            CoreItems.RemoveAt(CoreItems.Count - 1);
        }

        if (appendHistory)
        {
            if (_historyValues.Count >= 60) _historyValues.RemoveAt(0);
            _historyValues.Add(double.IsFinite(cpu.TotalUsagePercent) && cpu.TotalUsagePercent >= 0.0 ? cpu.TotalUsagePercent : 0.0);

            if (_powerHistoryValues.Count >= 60) _powerHistoryValues.RemoveAt(0);
            _powerHistoryValues.Add(double.IsFinite(pwr.CpuWatts) && pwr.CpuWatts >= 0.0 ? pwr.CpuWatts : 0.0);
        }
    }
}
