using Watts.Models;

namespace Watts.Services.Interfaces;

public interface IProcessService : IDisposable
{
    ProcessSnapshot GetSnapshot();
    bool KillProcess(int processId, out string errorMessage);
}
