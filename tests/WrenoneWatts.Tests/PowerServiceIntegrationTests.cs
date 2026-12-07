using Microsoft.Extensions.Logging.Abstractions;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Xunit;

namespace WrenoneWatts.Tests;

public class PowerServiceIntegrationTests
{
    private class FakeHardwareBridge : IHardwareMonitorBridge
    {
        public double? CpuWatts { get; set; } = 45.0;
        public double? GpuWatts { get; set; } = 80.0;
        public double? CpuTemp { get; set; } = 60.0;
        public double? GpuTemp { get; set; } = 65.0;
        public double? GetCpuPowerWatts() => CpuWatts;
        public double? GetGpuPowerWatts() => GpuWatts;
        public double? GetCpuTemperature() => CpuTemp;
        public double? GetGpuTemperature() => GpuTemp;
        public double? GetGpuCoreClock() => 1500.0;
        public double? GetGpuMemoryClock() => 7000.0;
        public double? GetGpuFanSpeed() => 1200.0;
        public double? GetCpuCoreClock() => 3500.0;
        public (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes() => (null, null);
        public double? GetMotherboardPowerWatts() => null;
        public double? GetMemoryPowerWatts() => null;
        public void Update() { }
        public void Dispose() { }
    }

    private class FakeBatteryService : IBatteryService
    {
        public bool HasBattery { get; set; } = false;
        public double? DischargeRateMilliwatts { get; set; } = null;
        public BatterySnapshot GetSnapshot() => new()
        {
            HasBattery = HasBattery,
            IsCharging = !HasBattery,
            DischargeRateMilliwatts = DischargeRateMilliwatts,
            BatteryStatusText = HasBattery ? "Discharging" : "AC Powered"
        };
        public void Dispose() { }
    }

    private class FakeDatabaseService : IDatabaseService
    {
        public List<Tariff> Tariffs { get; } = new() { new Tariff { Id = 1, Name = "Test Tariff", RatePerKWh = 0.20, IsActive = true } };
        public Calibration? SystemCalibration { get; set; }
        public double TotalAccumulatedWattSeconds { get; set; } = 0;

        public Task InitializeAsync() => Task.CompletedTask;
        public Task<long> StartSessionAsync(long? tariffId) => Task.FromResult(1L);
        public Task EndSessionAsync(long sessionId) => Task.CompletedTask;
        public Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds)
        {
            TotalAccumulatedWattSeconds += wattSeconds;
            return Task.CompletedTask;
        }
        public Task LogHistoryAsync(EnergyHistory history) => Task.CompletedTask;
        public Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution) =>
            Task.FromResult<IEnumerable<EnergyHistory>>(new List<EnergyHistory>());
        public Task<EnergyTotals> GetTotalsAsync(double tariffRate) =>
            Task.FromResult(new EnergyTotals { TodayKWh = 1.5, TodayCost = 0.30 });
        public Task<IEnumerable<Tariff>> GetTariffsAsync() => Task.FromResult<IEnumerable<Tariff>>(Tariffs);
        public Task AddTariffAsync(Tariff tariff) { Tariffs.Add(tariff); return Task.CompletedTask; }
        public Task UpdateTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task<Calibration?> GetCalibrationAsync(string component) => Task.FromResult(SystemCalibration);
        public Task SaveCalibrationAsync(Calibration calibration) { SystemCalibration = calibration; return Task.CompletedTask; }
    }

    private class FakeSettingsService : ISettingsService
    {
        public AppSettings CurrentSettings { get; set; } = new AppSettings { PsuEfficiencyPercent = 85.0, ElectricityTariffRate = 0.20 };
        public event EventHandler<AppSettings>? SettingsChanged;
        public void SaveSettings(AppSettings settings)
        {
            CurrentSettings = settings;
            SettingsChanged?.Invoke(this, settings);
        }
    }

    private class FakeCpuService : ICpuService
    {
        public double Usage { get; set; } = 25.0;
        public CpuSnapshot GetSnapshot() => new() { TotalUsagePercent = Usage };
        public void Dispose() { }
    }

    private class FakeGpuService : IGpuService
    {
        public double Usage { get; set; } = 30.0;
        public GpuSnapshot GetSnapshot() => new() { UtilizationPercent = Usage };
        public void Dispose() { }
    }

    [Fact]
    public void SessionTracker_Lifecycle_StartAccumulatePauseReset()
    {
        var hw = new FakeHardwareBridge();
        var bat = new FakeBatteryService();
        var db = new FakeDatabaseService();
        var settings = new FakeSettingsService();
        var cpu = new FakeCpuService();
        var gpu = new FakeGpuService();

        var powerService = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, bat, db, settings, cpu, gpu);

        // Initial state: not tracking
        Assert.False(powerService.IsSessionActive);
        var initialSnap = powerService.GetSessionSnapshot();
        Assert.Equal(0, initialSnap.SampleCount);
        Assert.Equal(0.0, initialSnap.TotalEnergyWh);

        // 1. Start Session
        powerService.StartSession();
        Assert.True(powerService.IsSessionActive);

        // 2. Accumulate energy across 3 ticks (1 second each)
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));

        var activeSnap = powerService.GetSessionSnapshot();
        Assert.True(activeSnap.IsTracking);
        Assert.Equal(3, activeSnap.SampleCount);
        Assert.True(activeSnap.AverageWatts > 0, "Average watts should be positive");
        Assert.True(activeSnap.PeakWatts > 0, "Peak watts should be positive");
        Assert.True(activeSnap.TotalEnergyWh > 0, "Total Wh should be positive");

        // 3. Pause Session
        powerService.PauseSession();
        Assert.False(powerService.IsSessionActive);

        // Accumulate while paused -> should NOT increment session sample count
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));
        var pausedSnap = powerService.GetSessionSnapshot();
        Assert.Equal(3, pausedSnap.SampleCount);

        // 4. Reset Session
        powerService.ResetSession();
        var resetSnap = powerService.GetSessionSnapshot();
        Assert.False(resetSnap.IsTracking);
        Assert.Equal(0, resetSnap.SampleCount);
        Assert.Equal(0.0, resetSnap.TotalEnergyWh);
        Assert.Equal(0.0, resetSnap.PeakWatts);
        Assert.Equal(0.0, resetSnap.AverageWatts);
    }

    [Fact]
    public async Task SessionTracker_ExportCsv_ProducesValidCsvFormat()
    {
        var hw = new FakeHardwareBridge { CpuWatts = 50.0, GpuWatts = 100.0 };
        var bat = new FakeBatteryService();
        var db = new FakeDatabaseService();
        var settings = new FakeSettingsService();
        var cpu = new FakeCpuService();
        var gpu = new FakeGpuService();

        var powerService = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, bat, db, settings, cpu, gpu);

        powerService.StartSession();
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));
        powerService.AccumulateEnergy(TimeSpan.FromSeconds(1.0));

        string tempCsv = Path.Combine(Path.GetTempPath(), $"PulseSession_{Guid.NewGuid():N}.csv");
        try
        {
            await powerService.ExportSessionCsvAsync(tempCsv);
            Assert.True(File.Exists(tempCsv), "CSV file should be created");

            string[] lines = await File.ReadAllLinesAsync(tempCsv);
            Assert.True(lines.Length >= 3, "CSV should contain header + at least 2 data rows");

            // Verify header
            Assert.Equal("TimestampUTC,CpuWatts,GpuWatts,OtherWatts,TotalWatts,CumulativeWh,CostUSD,Confidence", lines[0]);

            // Verify data line columns
            string[] cols = lines[1].Split(',');
            Assert.Equal(8, cols.Length);
            Assert.True(double.TryParse(cols[1], out double cpuW) && cpuW == 50.0);
            Assert.True(double.TryParse(cols[2], out double gpuW) && gpuW == 100.0);
            Assert.True(double.TryParse(cols[4], out double totalW) && totalW > 0);
            Assert.True(double.TryParse(cols[5], out double cumWh) && cumWh > 0);
        }
        finally
        {
            if (File.Exists(tempCsv)) File.Delete(tempCsv);
        }
    }

    [Fact]
    public void Calibration_AppliesScaleAndOffset_AndIsReversible()
    {
        var hw = new FakeHardwareBridge { CpuWatts = 40.0, GpuWatts = 60.0 };
        var bat = new FakeBatteryService();
        var db = new FakeDatabaseService();
        var settings = new FakeSettingsService { CurrentSettings = new AppSettings { PsuEfficiencyPercent = 80.0 } };
        var cpu = new FakeCpuService();
        var gpu = new FakeGpuService();

        var powerService = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, bat, db, settings, cpu, gpu);

        // Baseline: DC = 40 (CPU) + 60 (GPU) + 20 (Peripherals: 8W chipset + 7.5W fans + 1.5W SSD + 3W RAM) = 120W. Wall = 120 / 0.8 = 150.0W
        var snap1 = powerService.GetCurrentPower();
        double baselineWall = snap1.TotalSystemWatts;
        Assert.Equal(150.0, baselineWall);

        // Apply Calibration: Offset +10W, Scale 1.1x
        powerService.ApplyCalibration(new Calibration
        {
            Component = "System",
            ScaleMultiplier = 1.1,
            OffsetW = 10.0
        });

        // Expected: (150.0 * 1.1) + 10 = 165.0 + 10 = 175.0W
        var snap2 = powerService.GetCurrentPower();
        Assert.Equal(175.0, snap2.TotalSystemWatts);

        // Reversibility test: revert back to 1.0x and 0.0W offset
        powerService.ApplyCalibration(new Calibration
        {
            Component = "System",
            ScaleMultiplier = 1.0,
            OffsetW = 0.0
        });

        var snap3 = powerService.GetCurrentPower();
        Assert.Equal(baselineWall, snap3.TotalSystemWatts);
    }

    [Fact]
    public void NonAdminFallback_NoSensorsAvailable_DerivesWattsFromUtilization()
    {
        // Simulate non-admin where hardware monitor returns null
        var hw = new FakeHardwareBridge { CpuWatts = null, GpuWatts = null };
        var bat = new FakeBatteryService();
        var db = new FakeDatabaseService();
        var settings = new FakeSettingsService();
        var cpu = new FakeCpuService { Usage = 50.0 };
        var gpu = new FakeGpuService { Usage = 40.0 };

        var powerService = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, bat, db, settings, cpu, gpu);

        var snap = powerService.GetCurrentPower();

        // Must NOT return 0 or NaN
        Assert.True(snap.CpuWatts > 0, "CPU watts must be estimated, not zero");
        Assert.True(snap.GpuWatts > 0, "GPU watts must be estimated, not zero");
        Assert.True(snap.TotalSystemWatts > 0, "Total system watts must be estimated, not zero");

        // Confidence tags must indicate Derived / Modeled
        Assert.Contains("Derived", snap.CpuConfidenceTag);
        Assert.Contains("Derived", snap.GpuConfidenceTag);
        Assert.True(!string.IsNullOrEmpty(snap.OtherConfidenceTag));
        Assert.True(!string.IsNullOrEmpty(snap.TotalConfidenceTag));
    }
}
