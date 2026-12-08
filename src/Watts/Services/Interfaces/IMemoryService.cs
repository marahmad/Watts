using Watts.Models;

namespace Watts.Services.Interfaces;

public interface IMemoryService : IDisposable
{
    MemorySnapshot GetSnapshot();
}
