using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class MemoryService : IMemoryService
{
    private readonly ILogger<MemoryService> _logger;

    public MemoryService(ILogger<MemoryService> logger)
    {
        _logger = logger;
    }

    public MemorySnapshot GetSnapshot()
    {
        ulong totalPhys = 0;
        ulong availPhys = 0;
        ulong committedBytes = 0;
        ulong commitLimitBytes = 0;
        ulong cachedBytes = 0;
        ulong pagedPool = 0;
        ulong nonPagedPool = 0;

        try
        {
            var memStatus = NativeInterop.MEMORYSTATUSEX.Create();
            if (NativeInterop.GlobalMemoryStatusEx(ref memStatus))
            {
                totalPhys = memStatus.ullTotalPhys;
                availPhys = memStatus.ullAvailPhys;
            }

            var perfInfo = NativeInterop.PERFORMANCE_INFORMATION.Create();
            if (NativeInterop.GetPerformanceInfo(ref perfInfo, (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeInterop.PERFORMANCE_INFORMATION>()))
            {
                ulong pageSize = (ulong)perfInfo.PageSize;
                committedBytes = (ulong)perfInfo.CommitTotal * pageSize;
                commitLimitBytes = (ulong)perfInfo.CommitLimit * pageSize;
                cachedBytes = (ulong)perfInfo.SystemCache * pageSize;
                pagedPool = (ulong)perfInfo.KernelPaged * pageSize;
                nonPagedPool = (ulong)perfInfo.KernelNonpaged * pageSize;
            }
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Error getting memory status.");
        }

        return new MemorySnapshot
        {
            TotalPhysicalBytes = totalPhys,
            AvailablePhysicalBytes = availPhys,
            CommittedBytes = committedBytes,
            CommitLimitBytes = commitLimitBytes,
            CachedBytes = cachedBytes,
            PagedPoolBytes = pagedPool,
            NonPagedPoolBytes = nonPagedPool
        };
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
