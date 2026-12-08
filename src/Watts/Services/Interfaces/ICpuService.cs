using Watts.Models;

namespace Watts.Services.Interfaces;

public interface ICpuService : IDisposable
{
    CpuSnapshot GetSnapshot();
}
