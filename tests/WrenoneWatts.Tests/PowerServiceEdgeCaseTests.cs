using Microsoft.Extensions.Logging.Abstractions;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Xunit;

namespace WrenoneWatts.Tests;

public class PowerServiceEdgeCaseTests
{
    [Fact]
    public async Task IntegratedGpu_WhenCpuRaplMeasuredAndGpuUnmeasured_AvoidsDoubleCountAndConservesEnergy()
    {
        var db = new RecordingDb();
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge(),
            new StubBattery(),
            db,
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        var cpuSnap = new CpuSnapshot
        {
            ProcessorName = "AMD Ryzen 7 7840HS",
            CoreCount = 8,
            TotalUsagePercent = 40.0,
            EmiPackagePowerWatts = 30.0
        };
        var gpuSnap = new GpuSnapshot
        {
            Name = "AMD Radeon(TM) Graphics",
            IsIntegrated = true,
            UtilizationPercent = 75.0,
            PowerWatts = null,
            NominalTdpWatts = 20.0
        };

        var s1 = svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, new DiskSnapshot(), new StubBattery().GetSnapshot(), TimeSpan.FromSeconds(0.2));
        var s2 = svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, new DiskSnapshot(), new StubBattery().GetSnapshot(), TimeSpan.FromSeconds(0.2));

        Assert.Equal("[Measured: RAPL]", s1.CpuConfidenceTag);
        Assert.Equal("[Derived: Measured Rails]", s1.TotalConfidenceTag);
        // iGPU power is still reported for display, but NOT double-counted into DcSystemWatts
        Assert.True(s1.GpuWatts > 0);
        Assert.Equal(Math.Round(s1.CpuWatts + s1.EstimatedOtherWatts, 1), s1.DcSystemWatts, precision: 1);

        await svc.FlushAsync();

        var logged = Assert.Single(db.LoggedHistories);
        Assert.True(logged.EnergyConsumedWh > 0);
        Assert.Equal(0.0, logged.GpuEnergyWh, precision: 6);
        double sum = logged.CpuEnergyWh + logged.GpuEnergyWh + logged.OtherEnergyWh;
        Assert.Equal(logged.EnergyConsumedWh, sum, precision: 6);
        Assert.True(s2.TotalSystemWatts > 0);
    }

    [Fact]
    public async Task FlushAsync_OnDbFailure_RestoresUnpersistedEnergyAndPersistsOnRetry()
    {
        var db = new RecordingDb { ThrowOnLogHistory = true };
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge { CpuW = 80.0, GpuW = 100.0 },
            new StubBattery(),
            db,
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        // Accumulate 2 seconds of high power (>30 Ws)
        var cpuSnap = new CpuSnapshot { TotalUsagePercent = 50.0, EmiPackagePowerWatts = 80.0 };
        var gpuSnap = new GpuSnapshot { Name = "Discrete GPU", PowerWatts = 100.0, UtilizationPercent = 50.0 };
        svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, new DiskSnapshot(), new StubBattery().GetSnapshot(), TimeSpan.FromSeconds(2.0));

        // First flush fails -> energy must remain in unpersisted counters
        await svc.FlushAsync();
        Assert.Empty(db.LoggedHistories);

        var totalsWhileUnpersisted = await svc.GetEnergyTotalsAsync();
        Assert.True(totalsWhileUnpersisted.TodayKWh > 0, "Unpersisted energy should still be preserved after failed flush");

        // Recover DB and retry flush -> energy is persisted cleanly
        db.ThrowOnLogHistory = false;
        await svc.FlushAsync();

        var logged = Assert.Single(db.LoggedHistories);
        Assert.True(logged.EnergyConsumedWh > 0);
        Assert.Equal(totalsWhileUnpersisted.TodayKWh, logged.EnergyConsumedWh / 1000.0, precision: 4);
    }

    [Fact]
    public async Task ConcurrentEvaluateFlushAndIdempotentDispose_DoNotDeadlockOrThrow()
    {
        var db = new RecordingDb();
        var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge { CpuW = 45.0, GpuW = 65.0 },
            new StubBattery(),
            db,
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        svc.StartSession();
        var cpuSnap = new CpuSnapshot { TotalUsagePercent = 30.0, EmiPackagePowerWatts = 45.0 };
        var gpuSnap = new GpuSnapshot { Name = "Discrete GPU", PowerWatts = 65.0, UtilizationPercent = 25.0 };
        var batSnap = new StubBattery().GetSnapshot();

        var evalTasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 25; i++)
            {
                svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, new DiskSnapshot(), batSnap, TimeSpan.FromSeconds(0.5));
            }
        }));

        var flushTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            for (int i = 0; i < 10; i++)
            {
                await svc.FlushAsync();
            }
        }));

        await Task.WhenAll(evalTasks.Concat(flushTasks));

        // Idempotent disposal without deadlock
        svc.Dispose();
        svc.Dispose();

        Assert.True(db.SessionEndedCount >= 1);
    }

    [Fact]
    public void BatteryDischargeShunt_ProvidesGroundTruthSystemWatts()
    {
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge(),
            new StubBattery(),
            new RecordingDb(),
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        var cpuSnap = new CpuSnapshot { ProcessorName = "Intel Core i7-13700H", CoreCount = 14, EmiPackagePowerWatts = 12.0 };
        var gpuSnap = new GpuSnapshot { Name = "Intel(R) Iris(R) Xe Graphics", IsIntegrated = true, UtilizationPercent = 10.0 };
        var batSnap = new BatterySnapshot
        {
            HasBattery = true,
            IsCharging = false,
            DischargeRateMilliwatts = 25_000.0
        };

        var snap = svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, new DiskSnapshot(), batSnap, TimeSpan.FromSeconds(1.0));

        Assert.True(snap.IsBatteryDischargeVerified);
        Assert.Equal(DataConfidence.High, snap.Confidence);
        Assert.Equal("[Measured: Battery Gas-Gauge]", snap.TotalConfidenceTag);
        Assert.Equal(25.0, snap.TotalSystemWatts);
        Assert.Equal(25.0, snap.DcSystemWatts);
        Assert.Equal(13.0, snap.EstimatedOtherWatts); // 25.0 - 12.0 CPU - 0 (iGPU covered by CPU RAPL)
    }

    [Fact]
    public void NonFiniteSensorInputs_NeverProduceNaNOrInfinityInSnapshots()
    {
        var badBridge = new StubBridge
        {
            CpuW = double.NaN,
            GpuW = double.PositiveInfinity,
            MbW = double.NaN,
            DramW = double.NegativeInfinity
        };
        var badSettings = new StubSettings
        {
            CurrentSettings = new AppSettings
            {
                PsuEfficiencyPercent = double.NaN,
                PsuRatedWatts = 650,
                ElectricityTariffRate = double.NaN,
                CarbonIntensityGramsPerKWh = double.PositiveInfinity
            }
        };

        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            badBridge,
            new StubBattery(),
            new RecordingDb(),
            badSettings,
            new StubCpu(),
            new StubGpu());

        svc.ApplyCalibration(new Calibration
        {
            Component = "System",
            ScaleMultiplier = double.NaN,
            OffsetW = double.PositiveInfinity
        });

        var badCpu = new CpuSnapshot
        {
            ProcessorName = "Test CPU",
            CoreCount = 8,
            TotalUsagePercent = double.NaN,
            CurrentClockGhz = double.PositiveInfinity,
            BaseClockGhz = double.NaN,
            TemperatureCelsius = double.NaN,
            EmiPackagePowerWatts = double.NaN,
            EmiDramPowerWatts = double.PositiveInfinity,
            EmiIntervalEnergyWh = double.NaN,
            NominalTdpWatts = double.NaN,
            MaxPowerWatts = double.NegativeInfinity
        };
        var badGpu = new GpuSnapshot
        {
            Name = "Test GPU",
            UtilizationPercent = double.PositiveInfinity,
            PowerWatts = double.NaN,
            TemperatureCelsius = double.NegativeInfinity,
            NominalTdpWatts = double.NaN
        };
        var badDisk = new DiskSnapshot { ActiveTimePercent = double.NaN };
        var badBattery = new BatterySnapshot
        {
            HasBattery = true,
            IsCharging = false,
            DischargeRateMilliwatts = double.NaN
        };

        var snap = svc.EvaluateAndAccumulate(badCpu, badGpu, badDisk, badBattery, TimeSpan.FromSeconds(1.0));
        var current = svc.GetCurrentPower();

        foreach (var s in new[] { snap, current })
        {
            Assert.True(double.IsFinite(s.CpuWatts) && s.CpuWatts >= 0);
            Assert.True(double.IsFinite(s.GpuWatts) && s.GpuWatts >= 0);
            Assert.True(double.IsFinite(s.EstimatedOtherWatts) && s.EstimatedOtherWatts >= 0);
            Assert.True(double.IsFinite(s.DcSystemWatts) && s.DcSystemWatts >= 0);
            Assert.True(double.IsFinite(s.TotalSystemWatts) && s.TotalSystemWatts >= 0);
            Assert.True(double.IsFinite(s.RollingAverageWatts));
            Assert.True(double.IsFinite(s.P95Watts));
            Assert.True(double.IsFinite(s.P99Watts));
            Assert.True(double.IsFinite(s.PeakWatts));
            Assert.True(double.IsFinite(s.MinWatts));
            Assert.True(double.IsFinite(s.VolatilityWatts));
            Assert.True(double.IsFinite(s.CarbonGramsPerHour));
        }
    }

    [Fact]
    public void NegativeTickInterval_IsClampedToZero_WithoutNegativeElapsedOrEnergy()
    {
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge { CpuW = 50.0, GpuW = 50.0 },
            new StubBattery(),
            new RecordingDb(),
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        svc.StartSession();
        svc.EvaluateAndAccumulate(
            new CpuSnapshot { EmiPackagePowerWatts = 50.0 },
            new GpuSnapshot { PowerWatts = 50.0 },
            new DiskSnapshot(),
            new StubBattery().GetSnapshot(),
            TimeSpan.FromSeconds(-15.0));

        var session = svc.GetSessionSnapshot();
        Assert.Equal(TimeSpan.Zero, session.Elapsed);
        Assert.Equal(0.0, session.TotalEnergyWh);
        Assert.Equal(1, session.SampleCount);
    }

    [Fact]
    public void SessionSamples_AreBoundedAtFiftyThousandEntries()
    {
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            new StubBridge(),
            new StubBattery(),
            new RecordingDb { SessionIdToReturn = 0 },
            new StubSettings(),
            new StubCpu(),
            new StubGpu());

        svc.StartSession();
        var cpuSnap = new CpuSnapshot { EmiPackagePowerWatts = 20.0 };
        var gpuSnap = new GpuSnapshot { PowerWatts = 10.0 };
        var diskSnap = new DiskSnapshot();
        var batSnap = new StubBattery().GetSnapshot();
        var dt = TimeSpan.FromMilliseconds(100);

        for (int i = 0; i < 50_050; i++)
        {
            svc.EvaluateAndAccumulate(cpuSnap, gpuSnap, diskSnap, batSnap, dt);
        }

        var session = svc.GetSessionSnapshot();
        Assert.Equal(50_000, session.SampleCount);
        Assert.True(session.TotalEnergyWh > 0);
    }

    private sealed class StubBridge : IHardwareMonitorBridge
    {
        public double? CpuW { get; set; }
        public double? GpuW { get; set; }
        public double? MbW { get; set; }
        public double? DramW { get; set; }

        public void Update() { }
        public double? GetCpuTemperature() => null;
        public double? GetGpuTemperature() => null;
        public double? GetCpuCoreClock() => null;
        public double? GetGpuCoreClock() => null;
        public double? GetGpuMemoryClock() => null;
        public double? GetGpuFanSpeed() => null;
        public double? GetCpuPowerWatts() => CpuW;
        public double? GetGpuPowerWatts() => GpuW;
        public (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes() => (null, null);
        public double? GetMotherboardPowerWatts() => MbW;
        public double? GetMemoryPowerWatts() => DramW;
        public void Dispose() { }
    }

    private sealed class StubBattery : IBatteryService
    {
        public BatterySnapshot GetSnapshot() => new() { HasBattery = false, IsCharging = true };
        public void Dispose() { }
    }

    private sealed class StubSettings : ISettingsService
    {
        public AppSettings CurrentSettings { get; set; } = new() { PsuEfficiencyPercent = 80.0, PsuRatingCode = "Custom", ElectricityTariffRate = 0.20 };
        public event EventHandler<AppSettings>? SettingsChanged;
        public void SaveSettings(AppSettings settings) { CurrentSettings = settings; SettingsChanged?.Invoke(this, settings); }
    }

    private sealed class StubCpu : ICpuService
    {
        public CpuSnapshot GetSnapshot() => new() { TotalUsagePercent = 10.0 };
        public void Dispose() { }
    }

    private sealed class StubGpu : IGpuService
    {
        public GpuSnapshot GetSnapshot() => new() { UtilizationPercent = 10.0 };
        public void Dispose() { }
    }

    private sealed class RecordingDb : IDatabaseService
    {
        public bool ThrowOnLogHistory { get; set; }
        public long SessionIdToReturn { get; set; } = 1L;
        public List<EnergyHistory> LoggedHistories { get; } = new();
        public int SessionEndedCount { get; private set; }

        public Task InitializeAsync() => Task.CompletedTask;
        public Task<long> StartSessionAsync(long? tariffId = null) => Task.FromResult(SessionIdToReturn);
        public Task EndSessionAsync(long sessionId) { SessionEndedCount++; return Task.CompletedTask; }
        public Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds) => Task.CompletedTask;

        public Task LogHistoryAsync(EnergyHistory history)
        {
            if (ThrowOnLogHistory) throw new InvalidOperationException("Simulated DB write failure");
            lock (LoggedHistories)
            {
                LoggedHistories.Add(history);
            }
            return Task.CompletedTask;
        }

        public Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution) =>
            Task.FromResult(Enumerable.Empty<EnergyHistory>());
        public Task<IEnumerable<Tariff>> GetTariffsAsync() =>
            Task.FromResult<IEnumerable<Tariff>>(new[] { new Tariff { Id = 1, RatePerKWh = 0.20, IsActive = true } });
        public Task AddTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task UpdateTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task<Calibration?> GetCalibrationAsync(string component) => Task.FromResult<Calibration?>(null);
        public Task SaveCalibrationAsync(Calibration calibration) => Task.CompletedTask;
        public Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh)
        {
            double totalWh;
            lock (LoggedHistories)
            {
                totalWh = LoggedHistories.Sum(h => h.EnergyConsumedWh);
            }
            double kwh = totalWh / 1000.0;
            return Task.FromResult(new EnergyTotals
            {
                TodayKWh = Math.Round(kwh, 4),
                TodayCost = Math.Round(kwh * activeRatePerKWh, 4)
            });
        }
    }
}
