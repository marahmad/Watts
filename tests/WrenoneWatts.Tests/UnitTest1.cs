using Microsoft.Extensions.Logging.Abstractions;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Xunit;

namespace WrenoneWatts.Tests;

public class CuttingEdgeAnalyticsTests
{
    [Fact]
    public void AdaptiveKalmanSmoother_SuppressesIdleJitter_AndSnapsToStepChange()
    {
        var kalman = new AdaptiveKalmanSmoother(0.35);

        // 1. Prime steady-state around 10% with micro-jitter (±0.4%)
        double[] idleSamples = { 10.0, 10.3, 9.7, 10.2, 9.8, 10.1, 9.9, 10.0 };
        double lastIdle = 0;
        foreach (var s in idleSamples)
        {
            lastIdle = kalman.Filter(s);
        }
        Assert.InRange(lastIdle, 9.8, 10.2);

        // 2. Sudden step change to 90% load: innovation-gated maneuver boost should snap >75% on very first step!
        double step1 = kalman.Filter(90.0);
        Assert.True(step1 > 75.0, $"Expected fast maneuver snap > 75%, got {step1:F2}%");

        double step2 = kalman.Filter(90.0);
        Assert.True(step2 > 88.0, $"Expected near-complete convergence > 88% by 2nd sample, got {step2:F2}%");
    }

    [Theory]
    [InlineData("Titanium", 50.0, 1000.0, 86.0, 91.5)]  // 5% low-load vampire region
    [InlineData("Gold", 50.0, 750.0, 78.0, 84.5)]       // ~6.7% idle load on 750W Gold PSU (< nominal 90%!)
    [InlineData("Gold", 375.0, 750.0, 89.5, 91.5)]      // 50% sweet-spot on 750W Gold PSU (~90.5%)
    [InlineData("Gold", 750.0, 750.0, 86.5, 88.5)]      // 100% full load I^2*R droop (~87.3%)
    [InlineData("Bronze", 325.0, 650.0, 84.5, 86.5)]    // 50% load on 650W Bronze PSU (~85.4%)
    public void EvaluatePsuEfficiencyCurvePercent_FollowsNonLinearPhysics(
        string tier, double dcWatts, double ratedWatts, double minExpectedEff, double maxExpectedEff)
    {
        double eff = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(dcWatts, ratedWatts, tier, 85.0);
        Assert.InRange(eff, minExpectedEff, maxExpectedEff);
    }

    [Fact]
    public void SolveTwoPointCalibration_ComputesExactLinearFit()
    {
        // Suppose uncalibrated app reads 50W idle & 250W load, while physical Kill-A-Watt reads 60W idle & 280W load:
        // True relation: y = 1.10 * x + 5.0 -> 1.1*50+5 = 60, 1.1*250+5 = 280
        var (scale, offset) = PowerMathHelper.SolveTwoPointCalibration(
            appIdleWatts: 50.0,
            meterIdleWatts: 60.0,
            appLoadWatts: 250.0,
            meterLoadWatts: 280.0);

        Assert.Equal(1.10, scale, precision: 3);
        Assert.Equal(5.0, offset, precision: 2);
    }

    [Fact]
    public void CalculatePhysicsCpuAndGpuWatts_RespectsIdleFloorAndBoostEnvelopes()
    {
        // Desktop 65W CPU (88W PPT): idle at 0% should be ~11.7W, 100% boosted (4.4 GHz / 3.7 GHz) should exceed 65W up toward 88W PPT
        double idleCpu = PowerMathHelper.CalculatePhysicsCpuWatts(0.0, 65.0, 88.0, 3.5, 3.7, 40.0, isMobile: false);
        double boostCpu = PowerMathHelper.CalculatePhysicsCpuWatts(100.0, 65.0, 88.0, 4.4, 3.7, 78.0, isMobile: false);
        Assert.InRange(idleCpu, 8.0, 15.0);
        Assert.InRange(boostCpu, 65.0, 88.0);

        // Integrated GPU idle should be < 2W, NOT 12W!
        double idleIgpu = PowerMathHelper.CalculatePhysicsGpuWatts(0.0, 20.0, isIntegrated: true);
        Assert.InRange(idleIgpu, 0.5, 1.5);

        // Discrete 125W GTX 1660 SUPER at 100% load should be ~125W, not 137W
        double fullDgpu = PowerMathHelper.CalculatePhysicsGpuWatts(100.0, 125.0, isIntegrated: false, 68.0);
        Assert.InRange(fullDgpu, 120.0, 131.25);
    }

    [Fact]
    public void PercentilesAndProcessAttribution_ComputeAccurately()
    {
        var samples = Enumerable.Range(1, 100).Select(x => (double)x).ToList();
        Assert.Equal(95.05, PowerMathHelper.CalculatePercentile(samples, 95.0), precision: 2);
        Assert.Equal(99.01, PowerMathHelper.CalculatePercentile(samples, 99.0), precision: 2);
        Assert.True(PowerMathHelper.CalculateStandardDeviation(samples) > 28.0);

        // Process consuming half of total CPU activity gets half of active CPU watts
        double pWatts = PowerMathHelper.AttributeProcessWatts(25.0, 50.0, activeCpuPowerWatts: 40.0);
        Assert.Equal(20.0, pWatts, precision: 2);
    }

    [Fact]
    public void HardwareTdpHelper_ProfilesNextGenSiliconAndSocketEnvelopes()
    {
        Assert.Equal(65.0, HardwareTdpHelper.InferCpuTdpWatts("AMD Ryzen 5 5600 6-Core Processor", 6));
        Assert.Equal(88.0, HardwareTdpHelper.InferCpuMaxPowerWatts("AMD Ryzen 5 5600 6-Core Processor", 6));
        Assert.Equal(120.0, HardwareTdpHelper.InferCpuTdpWatts("AMD Ryzen 7 9800X3D", 8));
        Assert.Equal(17.0, HardwareTdpHelper.InferCpuTdpWatts("Intel(R) Core(TM) Ultra 7 258V", 8));
        Assert.Equal(253.0, HardwareTdpHelper.InferCpuMaxPowerWatts("Intel(R) Core(TM) i9-14900K", 24));
        Assert.Equal(575.0, HardwareTdpHelper.InferGpuTdpWatts("NVIDIA GeForce RTX 5090", 34359738368));
        Assert.Equal(150.0, HardwareTdpHelper.InferGpuTdpWatts("NVIDIA GeForce RTX 4090 Laptop GPU", 17179869184));
        Assert.True(HardwareTdpHelper.IsIntegratedGpu("AMD Radeon(TM) Graphics", 536870912));
        Assert.False(HardwareTdpHelper.IsIntegratedGpu("NVIDIA GeForce GTX 1660 SUPER", 6442450944));
    }

    [Fact]
    public async Task PowerService_TrueTrapezoidalRamp_AndZeroAdminEmiRapl_ConservesEnergy()
    {
        EnergyHistory? loggedHistory = null;
        var fakeHw = new NullSensorBridge(); // Ring-0 sensors unavailable (non-admin)
        var fakeBat = new DesktopBattery();
        var fakeDb = new CapturingDb(h => loggedHistory = h);
        var fakeSettings = new SimpleSettings();
        var fakeCpu = new EmiCpuStub { EmiWatts = 22.0 };
        var fakeGpu = new ShuntGpuStub { ShuntWatts = 38.0 };

        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            fakeHw, fakeBat, fakeDb, fakeSettings, fakeCpu, fakeGpu);

        // Tick 1: CPU=22W (EMI RAPL) + GPU=38W + Other=20W = 80W DC / 0.80 = 100W Wall
        var s1 = svc.EvaluateAndAccumulate(fakeCpu.GetSnapshot(), fakeGpu.GetSnapshot(), new DiskSnapshot(), fakeBat.GetSnapshot(), TimeSpan.FromSeconds(1.0));
        Assert.Equal("[Measured: RAPL]", s1.CpuConfidenceTag);
        Assert.Equal("[Derived: Measured Rails]", s1.TotalConfidenceTag);
        Assert.Equal(100.0, s1.TotalSystemWatts);

        // Tick 2: Ramp CPU from 22W -> 102W => DC = 160W / 0.80 = 200W Wall over 2.0 seconds!
        // True Trapezoidal integral between 100W and 200W over 2s = ((100 + 200) / 2) * 2 = 300 Watt-seconds!
        // (Previously broken code overwrote _lastSnapshot first and would have computed 200 * 2 = 400 Ws!)
        svc.ResetSession();
        svc.StartSession();
        fakeCpu.EmiWatts = 102.0;
        var s2 = svc.EvaluateAndAccumulate(fakeCpu.GetSnapshot(), fakeGpu.GetSnapshot(), new DiskSnapshot(), fakeBat.GetSnapshot(), TimeSpan.FromSeconds(2.0));
        Assert.Equal(200.0, s2.TotalSystemWatts);

        var sess = svc.GetSessionSnapshot();
        Assert.Equal(300.0 / 3600.0, sess.TotalEnergyWh, precision: 3);

        await svc.FlushAsync();
        Assert.NotNull(loggedHistory);
        // Verify exact component energy conservation: CpuWh + GpuWh + OtherWh == EnergyConsumedWh
        double componentSum = loggedHistory!.CpuEnergyWh + loggedHistory.GpuEnergyWh + loggedHistory.OtherEnergyWh;
        Assert.Equal(loggedHistory.EnergyConsumedWh, componentSum, precision: 6);
    }

    private sealed class NullSensorBridge : IHardwareMonitorBridge
    {
        public void Update() { }
        public double? GetCpuTemperature() => null;
        public double? GetGpuTemperature() => 40.0;
        public double? GetCpuCoreClock() => 3700.0;
        public double? GetGpuCoreClock() => 1530.0;
        public double? GetGpuMemoryClock() => 7000.0;
        public double? GetGpuFanSpeed() => 0.0;
        public double? GetGpuPowerWatts() => null;
        public double? GetCpuPowerWatts() => null;
        public (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes() => (null, null);
        public double? GetMotherboardPowerWatts() => null;
        public double? GetMemoryPowerWatts() => null;
        public void Dispose() { }
    }

    private sealed class DesktopBattery : IBatteryService
    {
        public BatterySnapshot GetSnapshot() => new() { HasBattery = false, IsCharging = true };
        public void Dispose() { }
    }

    private sealed class CapturingDb : IDatabaseService
    {
        private readonly Action<EnergyHistory> _onHistory;
        public CapturingDb(Action<EnergyHistory> onHistory) => _onHistory = onHistory;
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<long> StartSessionAsync(long? tariffId = null) => Task.FromResult(1L);
        public Task EndSessionAsync(long sessionId) => Task.CompletedTask;
        public Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds) => Task.CompletedTask;
        public Task LogHistoryAsync(EnergyHistory history) { _onHistory(history); return Task.CompletedTask; }
        public Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution) => Task.FromResult(Enumerable.Empty<EnergyHistory>());
        public Task<IEnumerable<Tariff>> GetTariffsAsync() => Task.FromResult<IEnumerable<Tariff>>(new[] { new Tariff { Id = 1, RatePerKWh = 0.20, IsActive = true } });
        public Task AddTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task UpdateTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task<Calibration?> GetCalibrationAsync(string component) => Task.FromResult<Calibration?>(null);
        public Task SaveCalibrationAsync(Calibration calibration) => Task.CompletedTask;
        public Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh) => Task.FromResult(new EnergyTotals());
    }

    private sealed class SimpleSettings : ISettingsService
    {
        public AppSettings CurrentSettings { get; set; } = new() { PsuEfficiencyPercent = 80.0, PsuRatingCode = "Custom", ElectricityTariffRate = 0.20 };
        public event EventHandler<AppSettings>? SettingsChanged;
        public void SaveSettings(AppSettings settings) { CurrentSettings = settings; SettingsChanged?.Invoke(this, settings); }
    }

    private sealed class EmiCpuStub : ICpuService
    {
        public double EmiWatts { get; set; }
        public CpuSnapshot GetSnapshot() => new() { ProcessorName = "AMD Ryzen 5 5600", CoreCount = 6, TotalUsagePercent = 30.0, EmiPackagePowerWatts = EmiWatts };
        public void Dispose() { }
    }

    private sealed class ShuntGpuStub : IGpuService
    {
        public double ShuntWatts { get; set; }
        public GpuSnapshot GetSnapshot() => new() { Name = "NVIDIA GeForce GTX 1660 SUPER", UtilizationPercent = 15.0, PowerWatts = ShuntWatts };
        public void Dispose() { }
    }
}
