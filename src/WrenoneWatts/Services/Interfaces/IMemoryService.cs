using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface IMemoryService : IDisposable
{
    MemorySnapshot GetSnapshot();
}
