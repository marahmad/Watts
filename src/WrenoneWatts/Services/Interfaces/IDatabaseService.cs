namespace WrenoneWatts.Services.Interfaces;
using WrenoneWatts.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public interface IDatabaseService
{
    Task InitializeAsync();
    Task<long> StartSessionAsync(long? tariffId = null);
    Task EndSessionAsync(long sessionId);
    Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds);
    Task LogHistoryAsync(EnergyHistory history);
    Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution);
    Task<IEnumerable<Tariff>> GetTariffsAsync();
    Task AddTariffAsync(Tariff tariff);
    Task UpdateTariffAsync(Tariff tariff);
    Task<Calibration?> GetCalibrationAsync(string component);
    Task SaveCalibrationAsync(Calibration calibration);
    Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh);
    Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh, AppSettings? billingSettings) => GetTotalsAsync(activeRatePerKWh);
    Task LogAppEnergyBatchAsync(DateTime bucketUtc, IEnumerable<AppEnergyRecord> records) => Task.CompletedTask;
    Task<IReadOnlyList<AppEnergySummary>> GetTopAppEnergyAsync(TimeSpan period, int limit = 15) =>
        Task.FromResult<IReadOnlyList<AppEnergySummary>>(Array.Empty<AppEnergySummary>());
    Task<double?> GetEmpiricalPeakUsageRatioAsync(int peakStartHour, int peakEndHour, int daysBack = 30) =>
        Task.FromResult<double?>(null);
}
