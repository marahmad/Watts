using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public sealed record TelemetryHistorySnapshot(
    double[] Cpu,
    double[] Ram,
    double[] Gpu,
    double[] NetworkRecv,
    double[] NetworkSent,
    double[] Disk,
    double[] Power);

public class MetricAggregator : IDisposable
{
    private readonly ILogger<MetricAggregator> _logger;
    private readonly ICpuService _cpuService;
    private readonly IMemoryService _memoryService;
    private readonly IGpuService _gpuService;
    private readonly IDiskService _diskService;
    private readonly INetworkService _networkService;
    private readonly IProcessService _processService;
    private readonly IBatteryService _batteryService;
    private readonly IHardwareMonitorBridge _hardwareMonitor;
    private readonly ISettingsService _settingsService;
    private readonly IPowerService _powerService;
    private readonly IDatabaseService? _databaseService;

    // 1D Innovation-Gated Adaptive Kalman Smoothers for zero-jitter, zero-lag telemetry
    private readonly AdaptiveKalmanSmoother _cpuSmoother;
    private readonly AdaptiveKalmanSmoother _ramSmoother;
    private readonly AdaptiveKalmanSmoother _gpuSmoother;
    private readonly AdaptiveKalmanSmoother _diskSmoother;
    private readonly AdaptiveKalmanSmoother _powerSmoother;

    private Timer? _samplingTimer;
    private bool _isCollecting;
    private bool _isDisposed;
    private int _consecutiveZeroGpuBatteryTicks;
    private DateTime _lastAppFlushUtc = DateTime.UtcNow;
    private readonly Dictionary<string, (double Ws, double PeakW)> _sessionAppEnergy = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double Ws, double PeakW)> _unflushedAppEnergy = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly ManualResetEventSlim _tickIdleEvent = new(true);
    private readonly System.Diagnostics.Stopwatch _stopwatch = new();

    public event EventHandler<SystemSnapshot>? SnapshotAvailable;
    public SystemSnapshot LatestSnapshot { get; private set; } = new();

    // History ring buffers (60 samples each for 60-second charts)
    public List<double> CpuHistory { get; } = new(60);
    public List<double> RamHistory { get; } = new(60);
    public List<double> GpuHistory { get; } = new(60);
    public List<double> NetworkRecvHistory { get; } = new(60);
    public List<double> NetworkSentHistory { get; } = new(60);
    public List<double> DiskHistory { get; } = new(60);
    public List<double> PowerHistory { get; } = new(60);

    public MetricAggregator(
        ILogger<MetricAggregator> logger,
        ICpuService cpuService,
        IMemoryService memoryService,
        IGpuService gpuService,
        IDiskService diskService,
        INetworkService networkService,
        IProcessService processService,
        IBatteryService batteryService,
        IHardwareMonitorBridge hardwareMonitor,
        ISettingsService settingsService,
        IPowerService powerService,
        IDatabaseService? databaseService = null)
    {
        _logger = logger;
        _cpuService = cpuService;
        _memoryService = memoryService;
        _gpuService = gpuService;
        _diskService = diskService;
        _networkService = networkService;
        _processService = processService;
        _batteryService = batteryService;
        _hardwareMonitor = hardwareMonitor;
        _settingsService = settingsService;
        _powerService = powerService;
        _databaseService = databaseService;

        double alpha = _settingsService.CurrentSettings.SmoothingAlpha;
        _cpuSmoother = new AdaptiveKalmanSmoother(alpha);
        _ramSmoother = new AdaptiveKalmanSmoother(alpha);
        _gpuSmoother = new AdaptiveKalmanSmoother(alpha);
        _diskSmoother = new AdaptiveKalmanSmoother(alpha);
        _powerSmoother = new AdaptiveKalmanSmoother(Math.Clamp(alpha + 0.15, 0.2, 1.0));

        _settingsService.SettingsChanged += OnSettingsChanged;

        StartSampling();
    }

    public TelemetryHistorySnapshot GetHistorySnapshot()
    {
        lock (_lock)
        {
            return new TelemetryHistorySnapshot(
                CpuHistory.ToArray(),
                RamHistory.ToArray(),
                GpuHistory.ToArray(),
                NetworkRecvHistory.ToArray(),
                NetworkSentHistory.ToArray(),
                DiskHistory.ToArray(),
                PowerHistory.ToArray());
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        lock (_lock)
        {
            if (_isDisposed) return;

            _cpuSmoother.Responsiveness = settings.SmoothingAlpha;
            _ramSmoother.Responsiveness = settings.SmoothingAlpha;
            _gpuSmoother.Responsiveness = settings.SmoothingAlpha;
            _diskSmoother.Responsiveness = settings.SmoothingAlpha;
            _powerSmoother.Responsiveness = Math.Clamp(settings.SmoothingAlpha + 0.15, 0.2, 1.0);

            int interval = Math.Max(250, settings.PollingIntervalMs);
            try
            {
                _samplingTimer?.Change(0, interval);
            }
            catch (ObjectDisposedException) { }
        }
    }

    public void StartSampling()
    {
        int interval;
        lock (_lock)
        {
            if (_isDisposed) return;
            interval = Math.Max(250, _settingsService.CurrentSettings.PollingIntervalMs);
            _stopwatch.Start();
            _samplingTimer?.Dispose();
            _samplingTimer = new Timer(OnSampleTimerTick, null, 0, interval);
        }
        _logger.LogInformation("Metric sampling loop started with {Interval}ms interval (Adaptive Kalman filtering enabled).", interval);
    }

    private void OnSampleTimerTick(object? state)
    {
        lock (_lock)
        {
            if (_isCollecting || _isDisposed) return;
            _isCollecting = true;
            _tickIdleEvent.Reset();
        }

        try
        {
            // Always update hardware monitor so power and clock sensors stay live
            _hardwareMonitor.Update();

            // Single-pass hardware & PDH collection (never double-reads rate counters!)
            var rawCpu = _cpuService.GetSnapshot();
            var rawMem = _memoryService.GetSnapshot();
            var rawGpu = _gpuService.GetSnapshot();
            var rawDisk = _diskService.GetSnapshot();
            var rawNet = _networkService.GetSnapshot();
            var rawProc = _processService.GetSnapshot();
            var rawBat = _batteryService.GetSnapshot();

            if (!_settingsService.CurrentSettings.EnableThermalSensors)
            {
                rawCpu = rawCpu with { TemperatureCelsius = null };
                rawGpu = rawGpu with { TemperatureCelsius = null };
            }

            var elapsed = _stopwatch.Elapsed;
            _stopwatch.Restart();

            // Hybrid D3cold sleep guard: throttle discrete GPU hardware polling when laptop runs idle on battery
            if (rawBat.HasBattery && !rawBat.IsCharging && rawGpu.UtilizationPercent < 0.5)
            {
                _consecutiveZeroGpuBatteryTicks++;
                _hardwareMonitor.SetDiscreteGpuIdleSleepHint(_consecutiveZeroGpuBatteryTicks >= 5);
            }
            else
            {
                _consecutiveZeroGpuBatteryTicks = 0;
                _hardwareMonitor.SetDiscreteGpuIdleSleepHint(false);
            }

            var powerSnapshot = _powerService.EvaluateAndAccumulate(rawCpu, rawGpu, rawDisk, rawBat, elapsed);

            // Apply 1D Adaptive Kalman Filtering for jitter-free steady-state + instant step response
            double smoothedCpuPercent = Math.Clamp(_cpuSmoother.Filter(rawCpu.TotalUsagePercent), 0.0, 100.0);
            double smoothedRamPercent = Math.Clamp(_ramSmoother.Filter(rawMem.UsagePercent), 0.0, 100.0);
            double smoothedGpuPercent = Math.Clamp(_gpuSmoother.Filter(rawGpu.UtilizationPercent), 0.0, 100.0);
            double smoothedDiskPercent = Math.Clamp(_diskSmoother.Filter(rawDisk.ActiveTimePercent), 0.0, 100.0);
            double smoothedTotalWatts = Math.Round(Math.Max(0.0, _powerSmoother.Filter(powerSnapshot.TotalSystemWatts)), 1);

            powerSnapshot.TotalSystemWatts = smoothedTotalWatts;

            // Attribute live dynamic CPU, Disk I/O, and hardware GPU engine power (Watts) across all active processes
            double totalProcCpuSum = rawProc.AllProcesses.Sum(p => p.CpuPercent);
            double totalDiskIoSum = Math.Max(rawDisk.TotalBytesPerSec, rawProc.AllProcesses.Sum(p => p.DiskBytesPerSec));
            // Attributable active CPU power above deep idle C-state baseline
            double idleCpuBaseline = Math.Min(powerSnapshot.CpuWatts * 0.45, rawCpu.NominalTdpWatts * 0.16);
            double activeCpuWatts = Math.Max(1.0, powerSnapshot.CpuWatts - idleCpuBaseline);

            // Attributable active GPU board power above idle rail baseline (avoid double-count when iGPU shares CPU RAPL)
            double activeGpuWatts = 0.0;
            if (!(rawGpu.IsIntegrated && powerSnapshot.CpuConfidenceTag.Contains("RAPL", StringComparison.OrdinalIgnoreCase)) &&
                powerSnapshot.GpuWatts > 1.0)
            {
                double idleGpuBaseline = rawGpu.IsIntegrated
                    ? Math.Min(1.5, powerSnapshot.GpuWatts * 0.25)
                    : Math.Min(10.0, powerSnapshot.GpuWatts * 0.15);
                activeGpuWatts = Math.Max(0.0, powerSnapshot.GpuWatts - idleGpuBaseline);
            }

            double totalProcGpuScore = rawGpu.ProcessGpuWeightedLoad.Values.Where(double.IsFinite).Sum();

            var attributedAll = new List<ProcessMetricItem>(rawProc.AllProcesses.Count);
            for (int i = 0; i < rawProc.AllProcesses.Count; i++)
            {
                var proc = rawProc.AllProcesses[i];
                double procGpuPct = rawGpu.ProcessGpuPercent.TryGetValue(proc.ProcessId, out double gPct) ? gPct : 0.0;
                double procGpuScore = rawGpu.ProcessGpuWeightedLoad.TryGetValue(proc.ProcessId, out double gScore) ? gScore : 0.0;

                double estW = PowerMathHelper.AttributeProcessWatts(
                    proc.CpuPercent,
                    totalProcCpuSum,
                    activeCpuWatts,
                    proc.DiskBytesPerSec,
                    totalDiskIoSum,
                    procGpuScore,
                    totalProcGpuScore,
                    activeGpuWatts);

                attributedAll.Add(proc with
                {
                    GpuPercent = Math.Round(procGpuPct, 1),
                    EstimatedWatts = estW
                });
            }

            var attributedTop = attributedAll
                .OrderByDescending(p => p.EstimatedWatts)
                .ThenByDescending(p => p.CpuPercent)
                .Take(10)
                .ToList();

            var enrichedProc = rawProc with
            {
                AllProcesses = attributedAll,
                TopCpuProcesses = attributedTop
            };

            // Accumulate per-app Wh attribution (for Analytics History & live breakdown)
            double dtSecForApps = Math.Clamp(elapsed.TotalSeconds, 0.0, 5.0);
            List<AppEnergyRecord>? batchToFlush = null;
            if (dtSecForApps > 0.05)
            {
                lock (_lock)
                {
                    foreach (var proc in attributedAll)
                    {
                        if (string.IsNullOrWhiteSpace(proc.Name) || !double.IsFinite(proc.EstimatedWatts) || proc.EstimatedWatts < 0.05)
                            continue;

                        double dWs = proc.EstimatedWatts * dtSecForApps;
                        if (_sessionAppEnergy.TryGetValue(proc.Name, out var curSess))
                        {
                            _sessionAppEnergy[proc.Name] = (curSess.Ws + dWs, Math.Max(curSess.PeakW, proc.EstimatedWatts));
                        }
                        else
                        {
                            _sessionAppEnergy[proc.Name] = (dWs, proc.EstimatedWatts);
                        }

                        if (_unflushedAppEnergy.TryGetValue(proc.Name, out var curUnf))
                        {
                            _unflushedAppEnergy[proc.Name] = (curUnf.Ws + dWs, Math.Max(curUnf.PeakW, proc.EstimatedWatts));
                        }
                        else
                        {
                            _unflushedAppEnergy[proc.Name] = (dWs, proc.EstimatedWatts);
                        }
                    }

                    if (_databaseService != null &&
                        !SettingsService.IsCaptureAutomationActive &&
                        (DateTime.UtcNow - _lastAppFlushUtc).TotalSeconds >= 30.0 &&
                        _unflushedAppEnergy.Count > 0)
                    {
                        _lastAppFlushUtc = DateTime.UtcNow;
                        batchToFlush = _unflushedAppEnergy
                            .Select(kvp => new AppEnergyRecord(kvp.Key, kvp.Value.Ws / 3600.0, Math.Round(kvp.Value.PeakW, 1)))
                            .ToList();
                        _unflushedAppEnergy.Clear();
                    }
                }
            }

            if (batchToFlush != null && _databaseService != null)
            {
                var flushItems = batchToFlush;
                var bucket = DateTime.UtcNow;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _databaseService.LogAppEnergyBatchAsync(bucket, flushItems).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed persisting per-app energy history batch.");
                    }
                });
            }

            var smoothedCpu = rawCpu with { TotalUsagePercent = smoothedCpuPercent };
            var smoothedGpu = rawGpu with { UtilizationPercent = smoothedGpuPercent };
            var smoothedDisk = rawDisk with { ActiveTimePercent = smoothedDiskPercent };

            var snapshot = new SystemSnapshot
            {
                Timestamp = DateTime.UtcNow,
                Cpu = smoothedCpu,
                Memory = rawMem,
                Gpu = smoothedGpu,
                Disk = smoothedDisk,
                Network = rawNet,
                Processes = enrichedProc,
                Battery = rawBat,
                Power = powerSnapshot
            };

            bool shouldNotify;
            lock (_lock)
            {
                if (_isDisposed) return;

                AppendHistory(CpuHistory, smoothedCpuPercent);
                AppendHistory(RamHistory, smoothedRamPercent);
                AppendHistory(GpuHistory, smoothedGpuPercent);
                AppendHistory(NetworkRecvHistory, double.IsFinite(rawNet.TotalBytesReceivedPerSec) ? Math.Max(0.0, rawNet.TotalBytesReceivedPerSec) : 0.0);
                AppendHistory(NetworkSentHistory, double.IsFinite(rawNet.TotalBytesSentPerSec) ? Math.Max(0.0, rawNet.TotalBytesSentPerSec) : 0.0);
                AppendHistory(DiskHistory, smoothedDiskPercent);
                AppendHistory(PowerHistory, powerSnapshot.TotalSystemWatts);

                LatestSnapshot = snapshot;
                shouldNotify = !_isDisposed;
            }

            if (shouldNotify)
            {
                SnapshotAvailable?.Invoke(this, snapshot);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error in metric aggregation tick.");
        }
        finally
        {
            lock (_lock)
            {
                _isCollecting = false;
                _tickIdleEvent.Set();
            }
        }
    }

    private static void AppendHistory(List<double> list, double value)
    {
        list.Add(double.IsFinite(value) ? value : 0.0);
        if (list.Count > 60)
        {
            list.RemoveAt(0);
        }
    }

    public IReadOnlyList<AppEnergySummary> GetSessionAppEnergySnapshot()
    {
        lock (_lock)
        {
            return _sessionAppEnergy
                .Select(kvp => new AppEnergySummary
                {
                    AppName = kvp.Key,
                    TotalEnergyWh = kvp.Value.Ws / 3600.0,
                    PeakWatts = Math.Round(kvp.Value.PeakW, 1)
                })
                .OrderByDescending(x => x.TotalEnergyWh)
                .ToList();
        }
    }

    public IReadOnlyList<AppEnergyRecord> GetUnflushedAppEnergySnapshot()
    {
        lock (_lock)
        {
            return _unflushedAppEnergy
                .Select(kvp => new AppEnergyRecord(kvp.Key, kvp.Value.Ws / 3600.0, Math.Round(kvp.Value.PeakW, 1)))
                .ToList();
        }
    }

    public void Dispose()
    {
        Timer? timerToDispose;
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            timerToDispose = _samplingTimer;
            _samplingTimer = null;
        }

        _settingsService.SettingsChanged -= OnSettingsChanged;
        timerToDispose?.Dispose();

        // Wait for any in-flight tick to finish before disposing child services
        try
        {
            _tickIdleEvent.Wait(TimeSpan.FromSeconds(5));
        }
        catch { }

        _powerService.Dispose();
        _cpuService.Dispose();
        _memoryService.Dispose();
        _gpuService.Dispose();
        _diskService.Dispose();
        _networkService.Dispose();
        _processService.Dispose();
        _batteryService.Dispose();
        _hardwareMonitor.Dispose();
        _tickIdleEvent.Dispose();
        GC.SuppressFinalize(this);
    }
}
