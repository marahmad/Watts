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

public record DriveDisplayItem(
    string Name,
    string VolumeLabel,
    string DriveFormat,
    string CapacityText,
    string UsedText,
    string FreeText,
    double UsagePercent);

public partial class DiskViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    [ObservableProperty]
    private double _activeTimePercent;

    [ObservableProperty]
    private string _readSpeedText = "0 B/s";

    [ObservableProperty]
    private string _writeSpeedText = "0 B/s";

    [ObservableProperty]
    private string _totalSpeedText = "0 B/s";

    [ObservableProperty]
    private string _queueLengthText = "0.0";

    public ObservableCollection<DriveDisplayItem> Drives { get; } = new();

    private readonly ObservableCollection<double> _historyValues = new();
    public ISeries[] DiskChartSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesPercent { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, MaxLimit = 100, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public DiskViewModel(MetricAggregator aggregator)
    {
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_historyValues, history.Disk);

        DiskChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Values = _historyValues,
                Fill = new LinearGradientPaint(
                    new SKColor(245, 158, 11, 150),
                    new SKColor(245, 158, 11, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(245, 158, 11)) { StrokeThickness = 2.5f },
                GeometrySize = 0,
                LineSmoothness = 0.65
            }
        };

        var latest = _aggregator.LatestSnapshot;
        if (latest.Disk.Drives.Count > 0 || latest.Disk.TotalBytesPerSec > 0)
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
        var disk = snapshot.Disk;
        ActiveTimePercent = double.IsFinite(disk.ActiveTimePercent) ? disk.ActiveTimePercent : 0.0;
        ReadSpeedText = FormatHelper.FormatBytesPerSec(disk.ReadBytesPerSec);
        WriteSpeedText = FormatHelper.FormatBytesPerSec(disk.WriteBytesPerSec);
        TotalSpeedText = FormatHelper.FormatBytesPerSec(disk.TotalBytesPerSec);
        QueueLengthText = double.IsFinite(disk.QueueLength) ? disk.QueueLength.ToString("F2") : "0.00";

        if (appendHistory)
        {
            if (_historyValues.Count >= 60) _historyValues.RemoveAt(0);
            _historyValues.Add(double.IsFinite(disk.ActiveTimePercent) && disk.ActiveTimePercent >= 0.0 ? disk.ActiveTimePercent : 0.0);
        }

        for (int i = 0; i < disk.Drives.Count; i++)
        {
            var d = disk.Drives[i];
            var item = new DriveDisplayItem(
                d.Name,
                d.VolumeLabel,
                d.DriveFormat,
                FormatHelper.FormatBytes(d.TotalSizeBytes),
                FormatHelper.FormatBytes(d.UsedSpaceBytes),
                FormatHelper.FormatBytes(d.FreeSpaceBytes),
                double.IsFinite(d.UsagePercent) ? d.UsagePercent : 0.0);

            if (i < Drives.Count)
                Drives[i] = item;
            else
                Drives.Add(item);
        }
        while (Drives.Count > disk.Drives.Count)
        {
            Drives.RemoveAt(Drives.Count - 1);
        }
    }
}
