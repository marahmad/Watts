using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface INetworkService : IDisposable
{
    NetworkSnapshot GetSnapshot();
}
