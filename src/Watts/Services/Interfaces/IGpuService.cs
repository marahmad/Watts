using Watts.Models;

namespace Watts.Services.Interfaces;

public interface IGpuService : IDisposable
{
    GpuSnapshot GetSnapshot();
}
