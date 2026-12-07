using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class ProcessService : IProcessService
{
    private readonly ILogger<ProcessService> _logger;
    private readonly object _lock = new();
    private bool _isDisposed;
    private readonly Dictionary<int, (TimeSpan CpuTime, ulong IoBytes, long TimestampTicks)> _previousProcessStats = new();
    private readonly Dictionary<int, (string Name, string FilePath)> _pathCache = new();
    private readonly int _processorCount = Math.Max(1, Environment.ProcessorCount);

    public ProcessService(ILogger<ProcessService> logger)
    {
        _logger = logger;
    }

    public ProcessSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_isDisposed) return new ProcessSnapshot();

            long nowTicks = Stopwatch.GetTimestamp();
            var processList = new List<ProcessMetricItem>(256);

            // 1. Fetch exact kernel process/thread/handle totals in O(1) (~1 microsecond) via Psapi GetPerformanceInfo
            int kernelProcessCount = 0;
            int kernelThreadCount = 0;
            int kernelHandleCount = 0;
            try
            {
                var perfInfo = NativeInterop.PERFORMANCE_INFORMATION.Create();
                if (NativeInterop.GetPerformanceInfo(ref perfInfo, (uint)Marshal.SizeOf<NativeInterop.PERFORMANCE_INFORMATION>()))
                {
                    kernelProcessCount = (int)perfInfo.ProcessCount;
                    kernelThreadCount = (int)perfInfo.ThreadCount;
                    kernelHandleCount = (int)perfInfo.HandleCount;
                }
            }
            catch { }

            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query process list.");
                return new ProcessSnapshot();
            }

            var activePids = new HashSet<int>(processes.Length);
            char[] pathBuffer = new char[1024];

            foreach (var p in processes)
            {
                int pid = p.Id;
                activePids.Add(pid);

                try
                {
                    string procName = p.ProcessName;
                    if (pid == 0)
                    {
                        continue; // Skip System Idle Process
                    }

                    double cpuPercent = 0.0;
                    double diskBytesPerSec = 0.0;
                    ulong workingSet = 0;
                    int threadCount = 0;

                    try
                    {
                        workingSet = (ulong)Math.Max(0, p.WorkingSet64);
                    }
                    catch { }

                    // Open lightweight limited query handle once for fast zero-exception path + I/O telemetry
                    ulong currentIoBytes = 0;
                    string filePath = string.Empty;

                    if (_pathCache.TryGetValue(pid, out var cached) && cached.Name == procName)
                    {
                        filePath = cached.FilePath;
                    }

                    IntPtr hProc = NativeInterop.OpenProcess(NativeInterop.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (hProc != IntPtr.Zero)
                    {
                        try
                        {
                            if (NativeInterop.GetProcessIoCounters(hProc, out var io))
                            {
                                currentIoBytes = io.ReadTransferCount + io.WriteTransferCount;
                            }

                            if (string.IsNullOrEmpty(filePath))
                            {
                                uint size = (uint)pathBuffer.Length;
                                if (NativeInterop.QueryFullProcessImageNameW(hProc, 0, pathBuffer, ref size) && size > 0)
                                {
                                    filePath = new string(pathBuffer, 0, (int)size);
                                    _pathCache[pid] = (procName, filePath);
                                }
                                else
                                {
                                    _pathCache[pid] = (procName, string.Empty);
                                }
                            }
                        }
                        finally
                        {
                            NativeInterop.CloseHandle(hProc);
                        }
                    }

                    TimeSpan totalCpuTime = TimeSpan.Zero;
                    bool hasCpuTime = false;
                    try
                    {
                        totalCpuTime = p.TotalProcessorTime;
                        hasCpuTime = true;
                    }
                    catch { }

                    if (hasCpuTime)
                    {
                        if (_previousProcessStats.TryGetValue(pid, out var prev))
                        {
                            double elapsedSec = (double)(nowTicks - prev.TimestampTicks) / Stopwatch.Frequency;
                            if (elapsedSec > 0.05)
                            {
                                double cpuSec = (totalCpuTime - prev.CpuTime).TotalSeconds;
                                if (cpuSec > 0)
                                {
                                    cpuPercent = (cpuSec / (elapsedSec * _processorCount)) * 100.0;
                                }

                                if (currentIoBytes >= prev.IoBytes)
                                {
                                    diskBytesPerSec = (currentIoBytes - prev.IoBytes) / elapsedSec;
                                }
                            }
                        }

                        _previousProcessStats[pid] = (totalCpuTime, currentIoBytes, nowTicks);
                    }

                    processList.Add(new ProcessMetricItem
                    {
                        ProcessId = pid,
                        Name = procName,
                        CpuPercent = double.IsFinite(cpuPercent) ? Math.Clamp(cpuPercent, 0.0, 100.0) : 0.0,
                        WorkingSetBytes = workingSet,
                        DiskBytesPerSec = double.IsFinite(diskBytesPerSec) ? Math.Max(0.0, diskBytesPerSec) : 0.0,
                        FilePath = filePath,
                        ThreadCount = threadCount
                    });
                }
                catch
                {
                    // Process exited mid-query
                }
                finally
                {
                    p.Dispose();
                }
            }

            // Purge exited PIDs from state caches
            if (_previousProcessStats.Count > activePids.Count + 16)
            {
                var deadPids = _previousProcessStats.Keys.Where(id => !activePids.Contains(id)).ToList();
                foreach (var id in deadPids)
                {
                    _previousProcessStats.Remove(id);
                    _pathCache.Remove(id);
                }
            }

            var sortedAll = processList.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.WorkingSetBytes).ToList();
            var topCpu = sortedAll.Take(10).ToList();

            return new ProcessSnapshot
            {
                TotalProcessCount = kernelProcessCount > 0 ? kernelProcessCount : processList.Count,
                TotalThreadCount = kernelThreadCount,
                TotalHandleCount = kernelHandleCount,
                TopCpuProcesses = topCpu,
                AllProcesses = sortedAll
            };
        }
    }

    public bool KillProcess(int processId, out string errorMessage)
    {
        if (processId <= 4 || processId == Environment.ProcessId)
        {
            errorMessage = processId == Environment.ProcessId
                ? "Cannot terminate Wrenone Watts itself."
                : "Cannot terminate protected system processes (PID <= 4).";
            return false;
        }

        errorMessage = string.Empty;
        try
        {
            using var p = Process.GetProcessById(processId);
            p.Kill(entireProcessTree: true);
            p.WaitForExit(2000);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            _logger.LogWarning(ex, "Failed to terminate process ID {Pid}", processId);
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _previousProcessStats.Clear();
            _pathCache.Clear();
        }
        GC.SuppressFinalize(this);
    }
}
