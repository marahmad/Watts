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

public record NetworkAdapterDisplayItem(
    string Name,
    string Description,
    string InterfaceType,
    string SpeedText,
    string Ipv4Address,
    string RecvSpeedText,
    string SentSpeedText,
    string TotalRecvText,
    string TotalSentText,
    bool IsOperational);

public partial class NetworkViewModel : ObservableObject
{
    private readonly MetricAggregator _aggregator;
    private readonly DispatcherQueue? _dispatcherQueue;

    [ObservableProperty]
    private string _downloadSpeedText = "0 B/s";

    [ObservableProperty]
    private string _uploadSpeedText = "0 B/s";

    [ObservableProperty]
    private string _totalThroughputText = "0 B/s";

    public ObservableCollection<NetworkAdapterDisplayItem> Adapters { get; } = new();

    private readonly ObservableCollection<double> _recvHistory = new();
    private readonly ObservableCollection<double> _sentHistory = new();

    public ISeries[] NetworkChartSeries { get; }

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] YAxesThroughput { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { MinLimit = 0, IsVisible = false }
    };

    public LiveChartsCore.Kernel.Sketches.ICartesianAxis[] XAxesHidden { get; } = new LiveChartsCore.Kernel.Sketches.ICartesianAxis[]
    {
        new Axis { IsVisible = false }
    };

    public NetworkViewModel(MetricAggregator aggregator)
    {
        _aggregator = aggregator;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        var history = _aggregator.GetHistorySnapshot();
        SeedHistory(_recvHistory, history.NetworkRecv, 1024.0 * 1024.0);
        SeedHistory(_sentHistory, history.NetworkSent, 1024.0 * 1024.0);

        NetworkChartSeries = new ISeries[]
        {
            new LineSeries<double>
            {
                Name = "Download (MB/s)",
                Values = _recvHistory,
                Fill = new LinearGradientPaint(
                    new SKColor(51, 153, 255, 140),
                    new SKColor(51, 153, 255, 0),
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                Stroke = new SolidColorPaint(new SKColor(51, 153, 255)) { StrokeThickness = 2.0f },
                GeometrySize = 0,
                LineSmoothness = 0.65
            },
            new LineSeries<double>
            {
                Name = "Upload (MB/s)",
                Values = _sentHistory,
                Fill = null,
                Stroke = new SolidColorPaint(new SKColor(0, 212, 170)) { StrokeThickness = 2.0f },
                GeometrySize = 0,
                LineSmoothness = 0.65
            }
        };

        var latest = _aggregator.LatestSnapshot;
        if (latest.Network.Adapters.Count > 0 || latest.Network.TotalThroughputBytesPerSec > 0)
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

    private void OnSnapshotAvailable(object? sender, SystemSnapshot snapshot)
    {
        EnqueueOnUi(() => ApplySnapshot(snapshot, appendHistory: true));
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool appendHistory)
    {
        var net = snapshot.Network;
        DownloadSpeedText = FormatHelper.FormatBytesPerSec(net.TotalBytesReceivedPerSec);
        UploadSpeedText = FormatHelper.FormatBytesPerSec(net.TotalBytesSentPerSec);
        TotalThroughputText = FormatHelper.FormatBytesPerSec(net.TotalThroughputBytesPerSec);

        if (appendHistory)
        {
            double recvMb = net.TotalBytesReceivedPerSec / 1024.0 / 1024.0;
            double sentMb = net.TotalBytesSentPerSec / 1024.0 / 1024.0;

            if (_recvHistory.Count >= 60) _recvHistory.RemoveAt(0);
            _recvHistory.Add(double.IsFinite(recvMb) && recvMb >= 0.0 ? recvMb : 0.0);

            if (_sentHistory.Count >= 60) _sentHistory.RemoveAt(0);
            _sentHistory.Add(double.IsFinite(sentMb) && sentMb >= 0.0 ? sentMb : 0.0);
        }

        for (int i = 0; i < net.Adapters.Count; i++)
        {
            var a = net.Adapters[i];
            string speed = a.SpeedBitsPerSec > 0
                ? (a.SpeedBitsPerSec >= 1_000_000_000 ? $"{a.SpeedBitsPerSec / 1_000_000_000.0:F1} Gbps" : $"{a.SpeedBitsPerSec / 1_000_000.0:F0} Mbps")
                : "--";
            var item = new NetworkAdapterDisplayItem(
                a.Name,
                a.Description,
                a.InterfaceType,
                speed,
                string.IsNullOrEmpty(a.Ipv4Address) ? "No IPv4" : a.Ipv4Address,
                FormatHelper.FormatBytesPerSec(a.BytesReceivedPerSec),
                FormatHelper.FormatBytesPerSec(a.BytesSentPerSec),
                FormatHelper.FormatBytes(a.TotalBytesReceived),
                FormatHelper.FormatBytes(a.TotalBytesSent),
                a.IsOperational);

            if (i < Adapters.Count)
                Adapters[i] = item;
            else
                Adapters.Add(item);
        }
        while (Adapters.Count > net.Adapters.Count)
        {
            Adapters.RemoveAt(Adapters.Count - 1);
        }
    }
}
