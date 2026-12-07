using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface IBatteryService : IDisposable
{
    BatterySnapshot GetSnapshot();
}
