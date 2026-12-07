using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface IProcessService : IDisposable
{
    ProcessSnapshot GetSnapshot();
    bool KillProcess(int processId, out string errorMessage);
}
