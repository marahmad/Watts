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

public partial class GpuViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    [ObservableProperty]
    private string _gpuName = "GPU";

    [ObservableProperty]
    private string _driverVersion = string.Empty;

    [ObservableProperty]
    private double _utilizationPercent;

    [ObservableProperty]
    private double _engine3DPercent;

    [ObservableProperty]
    private double _engineComputePercent;

    [ObservableProperty]
    private double _engineVideoPercent;

    [ObservableProperty]
    private double _engineCopyPercent;

    [ObservableProperty]
    private double _vramUsagePercent;

    [ObservableProperty]
    private string _vramText = "-- / -- GB";

    [ObservableProperty]
    private string _temperatureText = "--°C";

    [ObservableProperty]
    private string _coreClockText = "-- MHz";

    [ObservableProperty]
    private string _memoryClockText = "-- MHz";

    [ObservableProperty]
    private string _fanSpeedText = "--%";

    [ObservableProperty]
    private string _powerText = "-- W";

    [ObservableProperty]
    private double _tdpLoadPercent;

    [ObservableProperty]
    private string _tdpEnvelopeText = "-- / -- W";

    private readonly ObservableCollection<double> _historyValues = new();
    public ISeries[] GpuChartSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesPercent { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, MaxLimit = 100, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public GpuViewModel(MetricAggregator aggregator)
    {
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_historyValues, history.Gpu);

        GpuChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "GPU Load (%)",
                Values = _historyValues,
                Fill = new LinearGradientPaint(
                    new SKColor(16, 185, 129, 150),
                    new SKColor(16, 185, 129, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(16, 185, 129)) { StrokeThickness = 2.5f },
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        };

        var latest = _aggregator.LatestSnapshot;
        if (!string.IsNullOrWhiteSpace(latest.Gpu.Name) || latest.Gpu.VramTotalBytes > 0)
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
        var gpu = snapshot.Gpu;
        var pwr = snapshot.Power;

        GpuName = string.IsNullOrWhiteSpace(gpu.Name) ? "GPU" : gpu.Name;
        DriverVersion = gpu.DriverVersion;
        UtilizationPercent = double.IsFinite(gpu.UtilizationPercent) ? gpu.UtilizationPercent : 0.0;
        Engine3DPercent = double.IsFinite(gpu.Engine3DPercent) ? gpu.Engine3DPercent : 0.0;
        EngineComputePercent = double.IsFinite(gpu.EngineComputePercent) ? gpu.EngineComputePercent : 0.0;
        EngineVideoPercent = double.IsFinite(gpu.EngineVideoPercent) ? gpu.EngineVideoPercent : 0.0;
        EngineCopyPercent = double.IsFinite(gpu.EngineCopyPercent) ? gpu.EngineCopyPercent : 0.0;

        VramUsagePercent = double.IsFinite(gpu.VramUsagePercent) ? gpu.VramUsagePercent : 0.0;
        VramText = $"{FormatHelper.FormatBytes(gpu.VramUsedBytes)} / {FormatHelper.FormatBytes(gpu.VramTotalBytes)} ({gpu.VramUsagePercent:F1}%)";
        TemperatureText = FormatHelper.FormatCelsius(gpu.TemperatureCelsius, 1);
        CoreClockText = gpu.CoreClockMhz.HasValue && double.IsFinite(gpu.CoreClockMhz.Value) ? $"{gpu.CoreClockMhz.Value:F0} MHz" : "-- MHz";
        MemoryClockText = gpu.MemoryClockMhz.HasValue && double.IsFinite(gpu.MemoryClockMhz.Value) ? $"{gpu.MemoryClockMhz.Value:F0} MHz" : "-- MHz";
        FanSpeedText = gpu.FanSpeedPercent.HasValue && double.IsFinite(gpu.FanSpeedPercent.Value)
            ? (gpu.FanSpeedPercent.Value <= 0.1 ? "0% (Zero-RPM)" : $"{gpu.FanSpeedPercent.Value:F0}%")
            : "--%";

        double gpuW = double.IsFinite(pwr.GpuWatts) ? pwr.GpuWatts : 0.0;
        double tdpW = Math.Max(20.0, double.IsFinite(gpu.NominalTdpWatts) ? gpu.NominalTdpWatts : 120.0);
        PowerText = $"{gpuW:F1} W {pwr.GpuConfidenceTag}";
        TdpLoadPercent = Math.Clamp((gpuW / tdpW) * 100.0, 0.0, 100.0);
        TdpEnvelopeText = $"{gpuW:F1} W / {tdpW:F0} W TGP ({TdpLoadPercent:F0}%)";

        if (appendHistory)
        {
            if (_historyValues.Count >= 60) _historyValues.RemoveAt(0);
            _historyValues.Add(double.IsFinite(gpu.UtilizationPercent) && gpu.UtilizationPercent >= 0.0 ? gpu.UtilizationPercent : 0.0);
        }
    }
}
