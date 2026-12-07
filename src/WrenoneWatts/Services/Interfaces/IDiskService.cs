using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface IDiskService : IDisposable
{
    DiskSnapshot GetSnapshot();
}
