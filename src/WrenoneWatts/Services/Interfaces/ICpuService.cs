using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface ICpuService : IDisposable
{
    CpuSnapshot GetSnapshot();
}
