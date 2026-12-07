using Microsoft.Extensions.Logging.Abstractions;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Xunit;

namespace WrenoneWatts.Tests;

public class AdvancedAccuracyUpgradesTests : IDisposable
{
    private readonly string _tempDir;

    public AdvancedAccuracyUpgradesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PulseAdvTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Theory]
    [InlineData("pid_12345_luid_0x00000000_0x00010A4F_phys_0_eng_0_engtype_3D", true, 12345)]
    [InlineData("PID_4096_LUID_0x0_engtype_Compute", true, 4096)]
    [InlineData("pid_0_engtype_3D", false, 0)]
    [InlineData("luid_0x1234_engtype_VideoDecode", false, 0)]
    [InlineData("", false, 0)]
    [InlineData(null, false, 0)]
    public void TryParsePidFromGpuCounterInstance_ExtractsValidPids(string? instanceName, bool expectedSuccess, int expectedPid)
    {
        bool ok = PowerMathHelper.TryParsePidFromGpuCounterInstance(instanceName, out int pid);
        Assert.Equal(expectedSuccess, ok);
        Assert.Equal(expectedPid, pid);
    }

    [Fact]
    public void AttributeProcessWatts_CreditsGpuHeavyWorkloadAlongsideCpuAndDisk()
    {
        // Gaming/AI app uses only 6% of CPU (4W share out of 40W active) plus 90% of active 160W GPU (~144W):
        double gpuAppWatts = PowerMathHelper.AttributeProcessWatts(
            processCpuPercent: 5.0,
            totalProcessCpuSum: 50.0,
            activeCpuPowerWatts: 40.0,
            processDiskBytesPerSec: 0.0,
            totalDiskBytesPerSec: 0.0,
            processGpuScore: 90.0,
            totalProcessGpuScore: 100.0,
            activeGpuPowerWatts: 160.0);

        Assert.Equal(4.0 + 144.0, gpuAppWatts, precision: 2);
    }

    [Fact]
    public void CalculateCpuVrmLossWatts_ScalesRealisticallyForDesktopAndLaptop()
    {
        Assert.Equal(0.0, PowerMathHelper.CalculateCpuVrmLossWatts(0.0, false));
        Assert.Equal(0.0, PowerMathHelper.CalculateCpuVrmLossWatts(double.NaN, true));

        // 88W desktop load (~91.2% VRM eff -> ~8.5W heat); 250W load (~88.0% VRM eff -> ~34W heat)
        double ryzenLoadLoss = PowerMathHelper.CalculateCpuVrmLossWatts(88.0, isMobile: false);
        double i9FullLoss = PowerMathHelper.CalculateCpuVrmLossWatts(250.0, isMobile: false);
        Assert.InRange(ryzenLoadLoss, 6.5, 11.5);
        Assert.InRange(i9FullLoss, 25.0, 40.0);
        Assert.True(i9FullLoss > ryzenLoadLoss * 2.5);

        // Mobile PMIC is slightly more efficient (~92.5–93.5% sweet spot at 25W -> ~1.7–2.2W)
        double mobileLoss = PowerMathHelper.CalculateCpuVrmLossWatts(25.0, isMobile: true);
        Assert.InRange(mobileLoss, 1.3, 2.8);
    }

    [Fact]
    public void CalculateCubicCoolingWatts_DropsMotorPowerAtIdle_WhileHoldingArgbConstant()
    {
        // Without RGB: 6 fans at 40% RPM -> cubic motor drop (~0.394W/fan = ~2.36W vs 15W static!)
        double idleNoRgb = PowerMathHelper.CalculateCubicCoolingWatts(6, hasRgbLighting: false, hasAioPump: false, fanSpeedPercent: 40.0);
        double fullNoRgb = PowerMathHelper.CalculateCubicCoolingWatts(6, hasRgbLighting: false, hasAioPump: false, fanSpeedPercent: 100.0);
        Assert.InRange(idleNoRgb, 1.8, 3.0);
        Assert.Equal(15.0, fullNoRgb, precision: 2);
        Assert.True(idleNoRgb < fullNoRgb * 0.25);

        // Adding RGB adds exact constant (6 * 2W + 3W = +15W) at both idle and full fan speed
        double idleRgb = PowerMathHelper.CalculateCubicCoolingWatts(6, hasRgbLighting: true, hasAioPump: false, fanSpeedPercent: 40.0);
        Assert.Equal(idleNoRgb + 15.0, idleRgb, precision: 2);
    }

    [Fact]
    public void PowerService_DigitalPsuTelemetry_ProvidesVerifiedWallTruth()
    {
        var hw = new AdvHwStub
        {
            CpuW = 55.0,
            GpuW = 120.0,
            DigitalPsuAcIn = 212.5,
            DigitalPsuDcOut = 195.0,
            DigitalPsuEff = 91.8,
            DigitalPsuName = "Corsair HX1000i"
        };
        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, new DesktopBatteryStub(), new AdvDbStub(), new AdvSettingsStub(), new CpuStub(), new GpuStub());

        var snap = svc.EvaluateAndAccumulate(
            new CpuSnapshot { ProcessorName = "AMD Ryzen 7 7800X3D", CoreCount = 8, EmiPackagePowerWatts = 55.0 },
            new GpuSnapshot { Name = "RTX 4070", PowerWatts = 120.0, UtilizationPercent = 65.0 },
            new DiskSnapshot(),
            new DesktopBatteryStub().GetSnapshot(),
            TimeSpan.FromSeconds(1.0));

        Assert.True(snap.IsBatteryDischargeVerified);
        Assert.Equal(DataConfidence.High, snap.Confidence);
        Assert.Equal("[Measured: Digital PSU]", snap.TotalConfidenceTag);
        Assert.Equal(212.5, snap.TotalSystemWatts);
        Assert.Equal(91.8, snap.EffectivePsuEfficiencyPercent);
        Assert.Contains("Corsair HX1000i", snap.NoticeText);
    }

    [Fact]
    public async Task TimeOfUse_Slabs_AndTax_ComputeAccurateProjectionsAndDatabaseTotals()
    {
        //Peak 18:00-22:00 (4h/day @ Rs 50), Off-peak Rs 30, Overnight wrap check 22:00-06:00
        Assert.True(PowerMathHelper.IsPeakHour(18, 18, 22));
        Assert.True(PowerMathHelper.IsPeakHour(21, 18, 22));
        Assert.False(PowerMathHelper.IsPeakHour(22, 18, 22));
        Assert.False(PowerMathHelper.IsPeakHour(17, 18, 22));
        Assert.Equal(4, PowerMathHelper.CountPeakHoursPerDay(18, 22));

        // Overnight wrap window 22..6 (8h peak)
        Assert.True(PowerMathHelper.IsPeakHour(23, 22, 6));
        Assert.True(PowerMathHelper.IsPeakHour(2, 22, 6));
        Assert.False(PowerMathHelper.IsPeakHour(12, 22, 6));
        Assert.Equal(8, PowerMathHelper.CountPeakHoursPerDay(22, 6));

        var billing = new AppSettings
        {
            ElectricityTariffRate = 30.0,
            EnableTimeOfUsePricing = true,
            PeakTariffRate = 50.0,
            PeakStartHour = 18,
            PeakEndHour = 22,
            EnableTieredSlabPricing = true,
            SlabThresholdMonthlyKWh = 200.0,
            SlabTier2TariffRate = 40.0,
            UtilityTaxAndSurchargePercent = 10.0 // +10% tax
        };

        // At 19:00 local (Peak), 1000W -> 1 kWh/hr * 50 * 1.10 = Rs 55.00/hr
        var peakProj = PowerMathHelper.CalculateProjectedUsage(
            instantWatts: 1000.0,
            forecastWatts: 1000.0,
            dailyUsageHours: 24.0,
            ratePerKWh: 30.0,
            advancedBilling: billing,
            localNow: new DateTime(2026, 12, 3, 19, 0, 0),
            monthToDateKWh: 50.0);
        Assert.Equal(55.0, peakProj.HourlyCost, precision: 4);

        // Daily blended (4h @ 50 + 20h @ 30 = 800) * 1.10 = 880.0
        Assert.Equal(880.0, peakProj.DailyCost, precision: 3);

        // Verify SQLite DatabaseService progressive monthly slab + local peak/off-peak + tax calculation
        string dbPath = Path.Combine(_tempDir, "tou_slab_test.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db.InitializeAsync();

        var localNoon = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1, 12, 0, 0, DateTimeKind.Local);
        var localPeak = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1, 19, 0, 0, DateTimeKind.Local);

        // Bucket 1: 150 kWh off-peak @ Rs 30 -> 4500 * 1.10 = 4950
        await db.LogHistoryAsync(new EnergyHistory
        {
            Timestamp = localNoon.ToUniversalTime(),
            Resolution = "Hour",
            EnergyConsumedWh = 150_000.0
        });
        // Bucket 2: 100 kWh during peak hour -> 50 kWh in Tier 1 + 50 kWh in Tier 2, both during Peak (50 & max(40,50)=50) -> 100 * 50 * 1.10 = 5500
        await db.LogHistoryAsync(new EnergyHistory
        {
            Timestamp = localPeak.ToUniversalTime(),
            Resolution = "Hour",
            EnergyConsumedWh = 100_000.0
        });

        var totals = await db.GetTotalsAsync(30.0, billing);
        Assert.Equal(250.0, totals.MonthKWh, precision: 2);
        Assert.Equal(4950.0 + 5500.0, totals.MonthCost, precision: 2);
    }

    [Fact]
    public void LaptopSelfCalibration_AndExternalMonitors_BehaveAccurately()
    {
        // Panel watts scales smoothly from 0% (0.8W) to 100% (7.0W)
        Assert.Equal(0.8, PowerMathHelper.CalculateLaptopPanelWatts(0.0), precision: 2);
        Assert.Equal(7.0, PowerMathHelper.CalculateLaptopPanelWatts(100.0), precision: 2);

        // External 27" 144Hz monitor (~24.8W) x 2 monitors (~49.6W)
        double one27_60 = PowerMathHelper.CalculateExternalMonitorWatts(1, 27, 60);
        double two27_144 = PowerMathHelper.CalculateExternalMonitorWatts(2, 27, 144);
        Assert.Equal(21.0, one27_60, precision: 1);
        Assert.InRange(two27_144, 48.0, 52.0);

        // Verify monitors are added AFTER ATX PSU efficiency division (not divided by 0.80)
        var settingsStub = new AdvSettingsStub
        {
            CurrentSettings = new AppSettings
            {
                PsuRatingCode = "Custom",
                PsuEfficiencyPercent = 80.0,
                IncludeExternalMonitors = true,
                ExternalMonitorCount = 1,
                MonitorSizeInches = 27,
                MonitorRefreshRateHz = 60 // exact +21.0W AC
            }
        };
        var hwDesktop = new AdvHwStub { CpuW = 40.0, GpuW = 20.0 }; // + 20W default peripherals = 80W DC / 0.8 = 100W PC AC + 21W Monitor = 121.0W!
        using var svcDesktop = new PowerService(
            NullLogger<PowerService>.Instance,
            hwDesktop, new DesktopBatteryStub(), new AdvDbStub(), settingsStub, new CpuStub(), new GpuStub());

        var desktopSnap = svcDesktop.GetCurrentPower();
        Assert.Equal(121.0, desktopSnap.TotalSystemWatts, precision: 1);

        // Online laptop battery learning converges LearnedLaptopBaseOtherWatts over 15 ticks
        var batStub = new LaptopBatteryStub { HasBattery = true, IsCharging = false, DischargeMw = 28_000.0 };
        var laptopSettings = new AdvSettingsStub
        {
            CurrentSettings = new AppSettings { EnableVrmLossModeling = true, EnableDynamicFanPhysics = true, PsuEfficiencyPercent = 85.0 }
        };
        var laptopHw = new AdvHwStub { CpuW = 12.0, GpuW = 0.0, BrightnessPct = 100.0 }; // 12W CPU + ~1.0W VRM + 7.0W panel -> observed base = ~8.0W
        bool wasCapture = SettingsService.IsCaptureAutomationActive;
        SettingsService.IsCaptureAutomationActive = false;
        try
        {
            using var laptopSvc = new PowerService(
                NullLogger<PowerService>.Instance,
                laptopHw, batStub, new AdvDbStub(), laptopSettings,
                new CpuStub { IsMobile = true }, new GpuStub { IsIntegrated = true });

            for (int i = 0; i < 16; i++)
            {
                laptopSvc.EvaluateAndAccumulate(
                    new CpuSnapshot { ProcessorName = "Intel Core Ultra 7 155H", CoreCount = 16, EmiPackagePowerWatts = 12.0 },
                    new GpuSnapshot { Name = "Intel Arc Graphics", IsIntegrated = true, UtilizationPercent = 10.0 },
                    new DiskSnapshot(),
                    batStub.GetSnapshot(),
                    TimeSpan.FromSeconds(1.0));
            }
        }
        finally
        {
            SettingsService.IsCaptureAutomationActive = wasCapture;
        }

        // Wait briefly for Task.Run save
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (laptopSettings.CurrentSettings.LearnedLaptopBaseOtherWatts <= 0 && sw.ElapsedMilliseconds < 2000)
        {
            Thread.Sleep(25);
        }

        Assert.InRange(laptopSettings.CurrentSettings.LearnedLaptopBaseOtherWatts, 6.0, 10.0);
    }

    [Fact]
    public void SettingsService_MigratesAccuracyV2Flags_AndClampsAdvancedFields()
    {
        string path = Path.Combine(_tempDir, "settings_v2.json");
        // Simulate pre-existing user settings.json without HasInitializedAccuracyV2
        File.WriteAllText(path, """{ "Theme": "Dark", "DailyUsageHours": 12 }""");

        var svc = new SettingsService(NullLogger<SettingsService>.Instance, path);
        Assert.True(svc.CurrentSettings.HasInitializedAccuracyV2);
        Assert.True(svc.CurrentSettings.EnableVrmLossModeling);
        Assert.True(svc.CurrentSettings.EnableDynamicFanPhysics);
        Assert.Equal(12.0, svc.CurrentSettings.DailyUsageHours);

        svc.SaveSettings(new AppSettings
        {
            ExternalMonitorCount = 99,
            MonitorSizeInches = 200,
            MonitorRefreshRateHz = 1000,
            PeakStartHour = -5,
            PeakEndHour = 99,
            SlabThresholdMonthlyKWh = double.NaN,
            UtilityTaxAndSurchargePercent = 999.0,
            LearnedLaptopBaseOtherWatts = 99.0
        });

        var clamped = svc.CurrentSettings;
        Assert.Equal(8, clamped.ExternalMonitorCount);
        Assert.Equal(65, clamped.MonitorSizeInches);
        Assert.Equal(540, clamped.MonitorRefreshRateHz);
        Assert.Equal(0, clamped.PeakStartHour);
        Assert.Equal(23, clamped.PeakEndHour);
        Assert.Equal(200.0, clamped.SlabThresholdMonthlyKWh);
        Assert.Equal(200.0, clamped.UtilityTaxAndSurchargePercent);
        Assert.Equal(20.0, clamped.LearnedLaptopBaseOtherWatts);
    }

    private sealed class AdvHwStub : IHardwareMonitorBridge
    {
        public double? CpuW { get; set; }
        public double? GpuW { get; set; }
        public double? DigitalPsuAcIn { get; set; }
        public double? DigitalPsuDcOut { get; set; }
        public double? DigitalPsuEff { get; set; }
        public string? DigitalPsuName { get; set; }
        public double? BrightnessPct { get; set; }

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
        public double? GetMotherboardPowerWatts() => null;
        public double? GetMemoryPowerWatts() => null;
        public (double? acInputWatts, double? dcOutputWatts, double? efficiencyPercent, string? psuName) GetDigitalPsuTelemetry() =>
            (DigitalPsuAcIn, DigitalPsuDcOut, DigitalPsuEff, DigitalPsuName);
        public double? GetLaptopBrightnessPercent() => BrightnessPct;
        public void Dispose() { }
    }

    private sealed class DesktopBatteryStub : IBatteryService
    {
        public BatterySnapshot GetSnapshot() => new() { HasBattery = false, IsCharging = true };
        public void Dispose() { }
    }

    private sealed class LaptopBatteryStub : IBatteryService
    {
        public bool HasBattery { get; set; }
        public bool IsCharging { get; set; }
        public double? DischargeMw { get; set; }
        public BatterySnapshot GetSnapshot() => new() { HasBattery = HasBattery, IsCharging = IsCharging, DischargeRateMilliwatts = DischargeMw };
        public void Dispose() { }
    }

    private sealed class AdvDbStub : IDatabaseService
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<long> StartSessionAsync(long? tariffId = null) => Task.FromResult(1L);
        public Task EndSessionAsync(long sessionId) => Task.CompletedTask;
        public Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds) => Task.CompletedTask;
        public Task LogHistoryAsync(EnergyHistory history) => Task.CompletedTask;
        public Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution) => Task.FromResult(Enumerable.Empty<EnergyHistory>());
        public Task<IEnumerable<Tariff>> GetTariffsAsync() => Task.FromResult<IEnumerable<Tariff>>(new[] { new Tariff { Id = 1, RatePerKWh = 0.20, IsActive = true } });
        public Task AddTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task UpdateTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task<Calibration?> GetCalibrationAsync(string component) => Task.FromResult<Calibration?>(null);
        public Task SaveCalibrationAsync(Calibration calibration) => Task.CompletedTask;
        public Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh) => Task.FromResult(new EnergyTotals());
    }

    private sealed class AdvSettingsStub : ISettingsService
    {
        public AppSettings CurrentSettings { get; set; } = new();
        public event EventHandler<AppSettings>? SettingsChanged;
        public void SaveSettings(AppSettings settings) { CurrentSettings = settings; SettingsChanged?.Invoke(this, settings); }
    }

    private sealed class CpuStub : ICpuService
    {
        public bool IsMobile { get; set; }
        public CpuSnapshot GetSnapshot() => new() { ProcessorName = IsMobile ? "Intel Core Ultra 7 155H" : "AMD Ryzen 7 7800X3D", CoreCount = 8, TotalUsagePercent = 20.0 };
        public void Dispose() { }
    }

    private sealed class GpuStub : IGpuService
    {
        public bool IsIntegrated { get; set; }
        public GpuSnapshot GetSnapshot() => new() { Name = IsIntegrated ? "Intel Arc Graphics" : "RTX 4070", IsIntegrated = IsIntegrated, UtilizationPercent = 15.0 };
        public void Dispose() { }
    }
}
