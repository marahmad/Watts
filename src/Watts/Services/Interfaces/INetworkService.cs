using Watts.Models;

namespace Watts.Services.Interfaces;

public interface INetworkService : IDisposable
{
    NetworkSnapshot GetSnapshot();
}
