using Watts.Models;

namespace Watts.Services.Interfaces;

public interface IDiskService : IDisposable
{
    DiskSnapshot GetSnapshot();
}
