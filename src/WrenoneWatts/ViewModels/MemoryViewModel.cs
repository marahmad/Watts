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

public partial class MemoryViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    [ObservableProperty]
    private double _usagePercent;

    [ObservableProperty]
    private string _usedBytesText = "-- GB";

    [ObservableProperty]
    private string _availableBytesText = "-- GB";

    [ObservableProperty]
    private string _totalBytesText = "-- GB";

    [ObservableProperty]
    private string _committedText = "-- / -- GB";

    [ObservableProperty]
    private string _cachedText = "-- GB";

    [ObservableProperty]
    private string _pagedPoolText = "-- MB";

    [ObservableProperty]
    private string _nonPagedPoolText = "-- MB";

    public ObservableCollection<ProcessMetricItem> TopMemoryProcesses { get; } = new();

    private readonly ObservableCollection<double> _historyValues = new();
    public ISeries[] MemoryChartSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesPercent { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, MaxLimit = 100, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public MemoryViewModel(MetricAggregator aggregator)
    {
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_historyValues, history.Ram);

        MemoryChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Values = _historyValues,
                Fill = new LinearGradientPaint(
                    new SKColor(51, 153, 255, 150),
                    new SKColor(51, 153, 255, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(51, 153, 255)) { StrokeThickness = 2.5f },
                GeometrySize = 0,
                LineSmoothness = 0.65
            }
        };

        var latest = _aggregator.LatestSnapshot;
        if (latest.Memory.TotalPhysicalBytes > 0)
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
        var mem = snapshot.Memory;
        UsagePercent = double.IsFinite(mem.UsagePercent) ? mem.UsagePercent : 0.0;
        UsedBytesText = FormatHelper.FormatBytes(mem.UsedPhysicalBytes);
        AvailableBytesText = FormatHelper.FormatBytes(mem.AvailablePhysicalBytes);
        TotalBytesText = FormatHelper.FormatBytes(mem.TotalPhysicalBytes);
        CommittedText = $"{FormatHelper.FormatBytes(mem.CommittedBytes)} / {FormatHelper.FormatBytes(mem.CommitLimitBytes)}";
        CachedText = FormatHelper.FormatBytes(mem.CachedBytes);
        PagedPoolText = FormatHelper.FormatBytes(mem.PagedPoolBytes);
        NonPagedPoolText = FormatHelper.FormatBytes(mem.NonPagedPoolBytes);

        if (appendHistory)
        {
            if (_historyValues.Count >= 60) _historyValues.RemoveAt(0);
            _historyValues.Add(double.IsFinite(mem.UsagePercent) && mem.UsagePercent >= 0.0 ? mem.UsagePercent : 0.0);
        }

        var topMem = snapshot.Processes.AllProcesses
            .OrderByDescending(p => p.WorkingSetBytes)
            .Take(8)
            .ToList();

        for (int i = 0; i < topMem.Count; i++)
        {
            if (i < TopMemoryProcesses.Count)
                TopMemoryProcesses[i] = topMem[i];
            else
                TopMemoryProcesses.Add(topMem[i]);
        }
        while (TopMemoryProcesses.Count > topMem.Count)
        {
            TopMemoryProcesses.RemoveAt(TopMemoryProcesses.Count - 1);
        }
    }
}
