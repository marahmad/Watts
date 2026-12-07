using System.Diagnostics;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class DiskService : IDiskService
{
    private readonly ILogger<DiskService> _logger;
    private readonly object _lock = new();
    private bool _isDisposed;
    private PerformanceCounter? _readBytesCounter;
    private PerformanceCounter? _writeBytesCounter;
    private PerformanceCounter? _diskTimeCounter;
    private PerformanceCounter? _queueLengthCounter;

    public DiskService(ILogger<DiskService> logger)
    {
        _logger = logger;
        InitializeCounters();
    }

    private void InitializeCounters()
    {
        try
        {
            if (PerformanceCounterCategory.Exists("PhysicalDisk"))
            {
                _readBytesCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                _writeBytesCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                _diskTimeCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
                _queueLengthCounter = new PerformanceCounter("PhysicalDisk", "Avg. Disk Queue Length", "_Total", true);

                _readBytesCounter.NextValue();
                _writeBytesCounter.NextValue();
                _diskTimeCounter.NextValue();
                _queueLengthCounter.NextValue();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize PhysicalDisk performance counters.");
        }
    }

    public DiskSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_isDisposed) return new DiskSnapshot();

            double readBytes = 0;
            double writeBytes = 0;
            double activeTime = 0;
            double queueLen = 0;

            try
            {
                if (_readBytesCounter != null)
                {
                    float v = _readBytesCounter.NextValue();
                    if (float.IsFinite(v)) readBytes = Math.Max(0, v);
                }
                if (_writeBytesCounter != null)
                {
                    float v = _writeBytesCounter.NextValue();
                    if (float.IsFinite(v)) writeBytes = Math.Max(0, v);
                }
                if (_diskTimeCounter != null)
                {
                    float v = _diskTimeCounter.NextValue();
                    if (float.IsFinite(v)) activeTime = Math.Clamp(v, 0.0, 100.0);
                }
                if (_queueLengthCounter != null)
                {
                    float v = _queueLengthCounter.NextValue();
                    if (float.IsFinite(v)) queueLen = Math.Max(0, v);
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Error reading disk counters.");
            }

            var driveList = new List<DriveDetail>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;

                        driveList.Add(new DriveDetail
                        {
                            Name = d.Name,
                            VolumeLabel = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.DriveType.ToString() : d.VolumeLabel,
                            DriveFormat = d.DriveFormat,
                            TotalSizeBytes = (ulong)Math.Max(0L, d.TotalSize),
                            FreeSpaceBytes = (ulong)Math.Max(0L, d.AvailableFreeSpace)
                        });
                    }
                    catch (Exception ex)
                    {
                        _logger.LogTrace(ex, "Error reading drive details for {DriveName}.", d.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "Error enumerating drives.");
            }

            return new DiskSnapshot
            {
                ActiveTimePercent = activeTime,
                ReadBytesPerSec = readBytes,
                WriteBytesPerSec = writeBytes,
                QueueLength = queueLen,
                Drives = driveList
            };
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _readBytesCounter?.Dispose();
            _readBytesCounter = null;
            _writeBytesCounter?.Dispose();
            _writeBytesCounter = null;
            _diskTimeCounter?.Dispose();
            _diskTimeCounter = null;
            _queueLengthCounter?.Dispose();
            _queueLengthCounter = null;
        }
        GC.SuppressFinalize(this);
    }
}
