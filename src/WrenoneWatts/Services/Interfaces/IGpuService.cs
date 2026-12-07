using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface IGpuService : IDisposable
{
    GpuSnapshot GetSnapshot();
}
