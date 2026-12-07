namespace WrenoneWatts.Services.Interfaces;
using WrenoneWatts.Models;

public interface IPowerService : IDisposable
{
    PowerSnapshot GetCurrentPower();
    PowerSnapshot EvaluateAndAccumulate(
        CpuSnapshot cpuSnap,
        GpuSnapshot gpuSnap,
        DiskSnapshot diskSnap,
        BatterySnapshot batterySnap,
        TimeSpan elapsedSinceLastTick);

    Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution);
    void AccumulateEnergy(TimeSpan elapsedSinceLastTick);
    Task FlushAsync();
    double CalculateCost(double energyWh);
    Task SetActiveTariffAsync(Tariff tariff);
    Tariff GetActiveTariff();
    Task<EnergyTotals> GetEnergyTotalsAsync();
    void ApplyCalibration(Calibration calibration);
    Task ApplyCalibrationAsync(Calibration calibration)
    {
        ApplyCalibration(calibration);
        return Task.CompletedTask;
    }
    Calibration GetCurrentCalibration();

    // Session Tracker
    bool IsSessionActive { get; }
    void StartSession();
    void PauseSession();
    void ResetSession();
    SessionSnapshot GetSessionSnapshot();
    Task<string> ExportSessionCsvAsync(string targetFilePath);
}
