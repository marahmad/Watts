using Watts.Models;

namespace Watts.Services.Interfaces;

public interface IBatteryService : IDisposable
{
    BatterySnapshot GetSnapshot();
}
