using Microsoft.Extensions.Logging.Abstractions;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using Xunit;

namespace WrenoneWatts.Tests;

public class NextGenUpgradesTests : IDisposable
{
    private readonly string _tempDir;

    public NextGenUpgradesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PulseNextGenTests_{Guid.NewGuid():N}");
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

    [Fact]
    public void Upgrade1_LaptopActiveCharging_AndBrickCurve_ComputeAccurateAcWallPower()
    {
        // Laptop AC brick outperforms 650W ATX low-load efficiency at 25W DC
        double brickEff = PowerMathHelper.EvaluateLaptopBrickEfficiencyPercent(25.0, 90);
        double atxLowLoadEff = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(25.0, 650, "Gold", 90.0);
        Assert.InRange(brickEff, 88.0, 93.0);
        Assert.True(brickEff > atxLowLoadEff + 10.0, $"Expected laptop brick eff ({brickEff}) > ATX idle curve ({atxLowLoadEff})");

        int inferredBrick = PowerMathHelper.InferLaptopBrickRatedWatts(45.0, 60.0, isIntegratedGpu: false);
        Assert.Equal(140, inferredBrick);

        // Laptop plugged in & charging battery at 45,000 mW (45W * 1.05 BMS = 47.3W)
        var hw = new StubHw { CpuW = 15.0, GpuW = 0.0, BrightnessPct = 50.0 };
        var bat = new StubBat
        {
            HasBattery = true,
            IsCharging = true,
            ChargeMw = 45_000.0
        };
        var settings = new StubSettings
        {
            CurrentSettings = new AppSettings
            {
                PsuRatingCode = "Gold",
                EnableLaptopBrickModeling = true,
                LaptopBrickRatedWatts = 90
            }
        };

        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, bat, new StubDb(), settings,
            new StubCpu { IsMobile = true },
            new StubGpu { IsIntegrated = true });

        var snap = svc.EvaluateAndAccumulate(
            new CpuSnapshot { ProcessorName = "Intel Core Ultra 7 155H", CoreCount = 14, EmiPackagePowerWatts = 15.0 },
            new GpuSnapshot { Name = "Intel Arc Graphics", IsIntegrated = true, UtilizationPercent = 10.0 },
            new DiskSnapshot(),
            bat.GetSnapshot(),
            TimeSpan.FromSeconds(1.0));

        Assert.Equal(47.2, snap.BatteryChargingWatts, precision: 1);
        Assert.Contains("Laptop AC Brick", snap.NoticeText);
        Assert.Contains("charging", snap.NoticeText);
        Assert.InRange(snap.EffectivePsuEfficiencyPercent, 88.0, 93.0);
        Assert.True(snap.TotalSystemWatts > 60.0, $"Wall draw ({snap.TotalSystemWatts}W) should include active charging watts");
    }

    [Theory]
    [InlineData("""{"apower":142.6,"name":"Desk Plug"}""", true, 142.6, "Desk Plug")]
    [InlineData("""{"switch:0":{"id":0,"apower":88.4}}""", true, 88.4, "Shelly Gen2")]
    [InlineData("""{"meters":[{"power":75.2,"is_valid":true}]}""", true, 75.2, "Shelly Gen1")]
    [InlineData("""{"StatusSNS":{"ENERGY":{"Power":195}}}""", true, 195.0, "Tasmota")]
    [InlineData("""{"emeter":{"get_realtime":{"power_mw":112400}}}""", true, 112.4, "TP-Link Kasa")]
    [InlineData("""{"watts":"64.5"}""", true, 64.5, "HTTP JSON")]
    [InlineData("""{"invalid":true}""", false, 0.0, null)]
    public void Upgrade2_SmartPlugJsonParsers_ExtractAccurateWatts(string json, bool expectedOk, double expectedW, string? expectedLabel)
    {
        bool ok = SmartPlugService.TryExtractWattsFromJson(json, out double watts, out string? label);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedW, watts, precision: 2);
            Assert.Equal(expectedLabel, label);
        }
    }

    [Fact]
    public void Upgrade2_KasaXorFraming_AndSmartPlugOverridePlusAutoCalibration()
    {
        const string cmd = """{"emeter":{"get_realtime":{}}}""";
        byte[] frame = SmartPlugService.EncryptKasaTcpFrame(cmd);
        Assert.Equal(4 + cmd.Length, frame.Length);
        string decoded = SmartPlugService.DecryptKasaPayload(frame.AsSpan(4));
        Assert.Equal(cmd, decoded);

        // Simulate live smart plug overriding modeled power and auto-calibrating across >=25W span
        var plugStub = new StubSmartPlug { Watts = 72.0, Label = "Shelly Desk", TimestampUtc = DateTime.UtcNow };
        var hw = new StubHw { CpuW = 20.0, GpuW = 20.0 };
        var db = new StubDb();
        var settings = new StubSettings
        {
            CurrentSettings = new AppSettings
            {
                EnableSmartPlug = true,
                SmartPlugAutoCalibrate = true,
                PsuRatingCode = "Custom",
                PsuEfficiencyPercent = 80.0
            }
        };

        bool wasCapture = SettingsService.IsCaptureAutomationActive;
        SettingsService.IsCaptureAutomationActive = false;
        try
        {
            using var svc = new PowerService(
                NullLogger<PowerService>.Instance,
                hw, new StubBat(), db, settings, new StubCpu(), new StubGpu(), plugStub);

            var idleSnap = svc.EvaluateAndAccumulate(
                new CpuSnapshot { EmiPackagePowerWatts = 20.0 },
                new GpuSnapshot { Name = "RTX 4070", PowerWatts = 20.0 },
                new DiskSnapshot(),
                new StubBat().GetSnapshot(),
                TimeSpan.FromSeconds(1.0));

            Assert.True(idleSnap.IsBatteryDischargeVerified);
            Assert.Equal("[Measured: Smart Plug]", idleSnap.TotalConfidenceTag);
            Assert.Equal(72.0, idleSnap.TotalSystemWatts);

            // Step to higher load (+200W GPU load -> >=25W model span)
            plugStub.Watts = 282.0;
            plugStub.TimestampUtc = DateTime.UtcNow;
            var loadSnap = svc.EvaluateAndAccumulate(
                new CpuSnapshot { EmiPackagePowerWatts = 40.0 },
                new GpuSnapshot { Name = "RTX 4070", PowerWatts = 180.0 },
                new DiskSnapshot(),
                new StubBat().GetSnapshot(),
                TimeSpan.FromSeconds(1.0));

            Assert.Equal(282.0, loadSnap.TotalSystemWatts);
            var cal = svc.GetCurrentCalibration();
            Assert.NotNull(db.SavedCalibration);
            Assert.True(Math.Abs(cal.ScaleMultiplier - 1.0) >= 0.02 || Math.Abs(cal.OffsetW) >= 1.5,
                $"Expected auto-calibration to solve non-trivial calibration, got Scale={cal.ScaleMultiplier}, Offset={cal.OffsetW}");
        }
        finally
        {
            SettingsService.IsCaptureAutomationActive = wasCapture;
        }
    }

    [Fact]
    public void Upgrade3_UsageWindowPeakOverlap_ReflectsRealSchedule()
    {
        // Peak 18:00-22:00 (4h/day)
        // Evening gamer: 8h/day starting 16:00 -> covers 16..00 -> all 4 peak hours inside 8h = 50% peak!
        double gamerPeakFraction = PowerMathHelper.CalculateUsageWindowPeakFraction(8.0, activeStartHour: 16, peakStartHour: 18, peakEndHour: 22);
        Assert.Equal(0.50, gamerPeakFraction, precision: 4);

        // Daytime worker: 8h/day starting 09:00 -> covers 09..17 -> 0% peak!
        double workerPeakFraction = PowerMathHelper.CalculateUsageWindowPeakFraction(8.0, activeStartHour: 9, peakStartHour: 18, peakEndHour: 22);
        Assert.Equal(0.0, workerPeakFraction, precision: 4);

        // Auto (-1) with learned SQLite peak ratio 0.75
        double autoLearnedFraction = PowerMathHelper.CalculateUsageWindowPeakFraction(8.0, activeStartHour: -1, peakStartHour: 18, peakEndHour: 22, learnedHistoricalPeakRatio: 0.75);
        Assert.Equal(0.75, autoLearnedFraction, precision: 4);

        // Verify CalculateProjectedUsage daily cost gap between evening gamer vs daytime worker at 1000W
        var billing = new AppSettings
        {
            ElectricityTariffRate = 20.0,
            EnableTimeOfUsePricing = true,
            PeakTariffRate = 50.0,
            PeakStartHour = 18,
            PeakEndHour = 22
        };

        billing.ActiveUsageStartHour = 16; // Gamer: 4h * 20 + 4h * 50 = 280/day
        var gamerProj = PowerMathHelper.CalculateProjectedUsage(1000.0, 1000.0, 8.0, 20.0, billing, new DateTime(2026, 12, 4, 12, 0, 0));
        Assert.Equal(280.0, gamerProj.DailyCost, precision: 2);

        billing.ActiveUsageStartHour = 9; // Worker: 8h * 20 = 160/day
        var workerProj = PowerMathHelper.CalculateProjectedUsage(1000.0, 1000.0, 8.0, 20.0, billing, new DateTime(2026, 12, 4, 12, 0, 0));
        Assert.Equal(160.0, workerProj.DailyCost, precision: 2);
    }

    [Fact]
    public async Task Upgrade4_DatabaseAppEnergyAndEmpiricalPeakRatio_PersistAndQueryAccurately()
    {
        string dbPath = Path.Combine(_tempDir, "analytics_test.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db.InitializeAsync();

        var nowUtc = DateTime.UtcNow;
        await db.LogAppEnergyBatchAsync(nowUtc, new[]
        {
            new AppEnergyRecord("Cyberpunk2077", 120.5, 240.0),
            new AppEnergyRecord("Discord", 14.2, 22.0)
        });
        await db.LogAppEnergyBatchAsync(nowUtc, new[]
        {
            new AppEnergyRecord("Cyberpunk2077", 80.0, 295.0)
        });

        var topApps = await db.GetTopAppEnergyAsync(TimeSpan.FromDays(1), 5);
        Assert.Equal(2, topApps.Count);
        Assert.Equal("Cyberpunk2077", topApps[0].AppName);
        Assert.Equal(200.5, topApps[0].TotalEnergyWh, precision: 2);
        Assert.Equal(295.0, topApps[0].PeakWatts, precision: 1);

        // Test empirical peak ratio: 300 Wh during Peak (19:00) + 100 Wh off-peak (10:00) = 0.75
        var localPeak = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, 19, 0, 0, DateTimeKind.Local);
        var localOffPeak = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, 10, 0, 0, DateTimeKind.Local);
        await db.LogHistoryAsync(new EnergyHistory { Timestamp = localPeak.ToUniversalTime(), Resolution = "Hour", EnergyConsumedWh = 300.0 });
        await db.LogHistoryAsync(new EnergyHistory { Timestamp = localOffPeak.ToUniversalTime(), Resolution = "Hour", EnergyConsumedWh = 100.0 });

        double? ratio = await db.GetEmpiricalPeakUsageRatioAsync(18, 22, 30);
        Assert.NotNull(ratio);
        Assert.Equal(0.75, ratio!.Value, precision: 3);
    }

    [Fact]
    public void Upgrade5_SecondaryGpuAggregation_AndD3ColdBatterySleepHint()
    {
        // Case A: Secondary discrete GPU adds watts cleanly alongside primary GPU
        var hwDiscreteSec = new StubHw
        {
            CpuW = 45.0,
            GpuW = 120.0,
            SecondaryGpuW = 85.0,
            SecondaryGpuIsIntegrated = false
        };
        using var svcA = new PowerService(
            NullLogger<PowerService>.Instance,
            hwDiscreteSec, new StubBat(), new StubDb(), new StubSettings(), new StubCpu(), new StubGpu());

        var snapA = svcA.GetCurrentPower();
        Assert.Equal(205.0, snapA.GpuWatts, precision: 1);
        Assert.Equal(85.0, snapA.SecondaryGpuWatts, precision: 1);

        // Case B: Secondary GPU is iGPU while CPU RAPL is active -> do NOT double count
        var hwIgpuSec = new StubHw
        {
            CpuW = 45.0,
            GpuW = 120.0,
            SecondaryGpuW = 12.0,
            SecondaryGpuIsIntegrated = true
        };
        using var svcB = new PowerService(
            NullLogger<PowerService>.Instance,
            hwIgpuSec, new StubBat(), new StubDb(), new StubSettings(), new StubCpu(), new StubGpu());

        var snapB = svcB.GetCurrentPower();
        Assert.Equal(120.0, snapB.GpuWatts, precision: 1);
        Assert.Equal(0.0, snapB.SecondaryGpuWatts, precision: 1);

        // Case C: MetricAggregator activates D3cold throttle hint after 5 idle battery ticks
        var sleepSignal = new ManualResetEventSlim(false);
        var d3Hw = new StubHw
        {
            CpuW = 10.0,
            OnSleepHintChanged = allow => { if (allow) sleepSignal.Set(); }
        };
        var d3Settings = new StubSettings
        {
            CurrentSettings = new AppSettings { PollingIntervalMs = 250 }
        };
        var d3Bat = new StubBat { HasBattery = true, IsCharging = false, DischargeMw = 15_000.0 };
        var d3Gpu = new StubGpu { Utilization = 0.0, IsIntegrated = false };
        var d3Power = new PowerService(NullLogger<PowerService>.Instance, d3Hw, d3Bat, new StubDb(), d3Settings, new StubCpu(), d3Gpu);

        using var aggregator = new MetricAggregator(
            NullLogger<MetricAggregator>.Instance,
            new StubCpu(),
            new StubMem(),
            d3Gpu,
            new StubDisk(),
            new StubNet(),
            new StubProc(),
            d3Bat,
            d3Hw,
            d3Settings,
            d3Power);

        Assert.True(sleepSignal.Wait(TimeSpan.FromSeconds(5)), "Expected D3cold throttle hint after 5 zero-GPU battery ticks.");
    }

    [Fact]
    public void Upgrade6_TickByTickSessionCost_PreservesHistoricalRateAcrossTariffSwitch_AndSettingsV3Migrates()
    {
        var db = new StubDb();
        var settings = new StubSettings { CurrentSettings = new AppSettings { ElectricityTariffRate = 20.0, PsuEfficiencyPercent = 80.0, PsuRatingCode = "Custom" } };
        var hw = new StubHw { CpuW = 160.0, GpuW = 20.0 };

        using var svc = new PowerService(
            NullLogger<PowerService>.Instance,
            hw, new StubBat(), db, settings, new StubCpu(), new StubGpu());

        svc.StartSession();

        // 1 hour total via 1800 x 2s ticks @ Rs 20/kWh -> DC = 160 + 20 GPU + 20 peripherals = 200W / 0.80 = 250W AC = 0.25 kWh = Rs 5.00
        var cpu160 = new CpuSnapshot { EmiPackagePowerWatts = 160.0 };
        var gpu20 = new GpuSnapshot { Name = "Test GPU", PowerWatts = 20.0 };
        var disk0 = new DiskSnapshot();
        var batAc = new StubBat().GetSnapshot();

        for (int i = 0; i < 1800; i++)
        {
            svc.EvaluateAndAccumulate(cpu160, gpu20, disk0, batAc, TimeSpan.FromSeconds(2.0));
        }

        // Now switch tariff to Peak Rs 50/kWh mid-session and run another 1 hour (0.25 kWh @ 50 = Rs 12.50)
        settings.SaveSettings(new AppSettings { ElectricityTariffRate = 50.0, PsuEfficiencyPercent = 80.0, PsuRatingCode = "Custom" });
        for (int i = 0; i < 1800; i++)
        {
            svc.EvaluateAndAccumulate(cpu160, gpu20, disk0, batAc, TimeSpan.FromSeconds(2.0));
        }

        var session = svc.GetSessionSnapshot();
        // Total = 500 Wh (0.5 kWh); tick-by-tick cost MUST be 5.00 + 12.50 = 17.50 (NOT 0.5 * 50 = 25.00!)
        Assert.Equal(500.0, session.TotalEnergyWh, precision: 1);
        Assert.Equal(17.50, session.EstimatedCost, precision: 2);

        // Settings V3 migration & clamping test
        string path = Path.Combine(_tempDir, "settings_v3.json");
        File.WriteAllText(path, """{ "Theme": "Dark", "HasInitializedAccuracyV2": true }""");
        var realSettings = new SettingsService(NullLogger<SettingsService>.Instance, path);
        Assert.True(realSettings.CurrentSettings.HasInitializedAccuracyV3);
        Assert.True(realSettings.CurrentSettings.EnableLaptopBrickModeling);
        Assert.True(realSettings.CurrentSettings.EnableIdleWasteAlert);

        realSettings.SaveSettings(new AppSettings
        {
            LaptopBrickRatedWatts = 999,
            ActiveUsageStartHour = 99,
            SmartPlugProvider = "UnknownPlug",
            IdleWasteThresholdWatts = 5.0
        });
        Assert.Equal(330, realSettings.CurrentSettings.LaptopBrickRatedWatts);
        Assert.Equal(23, realSettings.CurrentSettings.ActiveUsageStartHour);
        Assert.Equal("ShellyGen2", realSettings.CurrentSettings.SmartPlugProvider);
        Assert.Equal(25.0, realSettings.CurrentSettings.IdleWasteThresholdWatts);
    }

    private sealed class StubSmartPlug : ISmartPlugService
    {
        public double? Watts { get; set; }
        public string? Label { get; set; }
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
        public (double? Watts, string? DeviceLabel, DateTime TimestampUtc) GetLatestReading() => (Watts, Label, TimestampUtc);
        public Task<(bool Success, double? Watts, string Message)> ProbeEndpointAsync(string provider, string endpoint, CancellationToken ct = default) =>
            Task.FromResult((Watts.HasValue, Watts, "Stub"));
        public void Dispose() { }
    }

    private sealed class StubHw : IHardwareMonitorBridge
    {
        public double? CpuW { get; set; }
        public double? GpuW { get; set; }
        public double? SecondaryGpuW { get; set; }
        public bool SecondaryGpuIsIntegrated { get; set; }
        public double? BrightnessPct { get; set; }
        public Action<bool>? OnSleepHintChanged { get; set; }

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
        public double? GetLaptopBrightnessPercent() => BrightnessPct;
        public (double? powerWatts, string? gpuName, bool isIntegrated) GetSecondaryGpuTelemetry() =>
            (SecondaryGpuW, SecondaryGpuW.HasValue ? "Secondary GPU" : null, SecondaryGpuIsIntegrated);
        public void SetDiscreteGpuIdleSleepHint(bool allowLowPowerThrottle) => OnSleepHintChanged?.Invoke(allowLowPowerThrottle);
        public void Dispose() { }
    }

    private sealed class StubBat : IBatteryService
    {
        public bool HasBattery { get; set; }
        public bool IsCharging { get; set; } = true;
        public double? DischargeMw { get; set; }
        public double? ChargeMw { get; set; }
        public BatterySnapshot GetSnapshot() => new()
        {
            HasBattery = HasBattery,
            IsCharging = IsCharging,
            DischargeRateMilliwatts = DischargeMw,
            ChargeRateMilliwatts = ChargeMw
        };
        public void Dispose() { }
    }

    private sealed class StubDb : IDatabaseService
    {
        public Calibration? SavedCalibration { get; set; }
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<long> StartSessionAsync(long? tariffId = null) => Task.FromResult(1L);
        public Task EndSessionAsync(long sessionId) => Task.CompletedTask;
        public Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds) => Task.CompletedTask;
        public Task LogHistoryAsync(EnergyHistory history) => Task.CompletedTask;
        public Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution) => Task.FromResult(Enumerable.Empty<EnergyHistory>());
        public Task<IEnumerable<Tariff>> GetTariffsAsync() => Task.FromResult<IEnumerable<Tariff>>(new[] { new Tariff { Id = 1, RatePerKWh = 0.20, IsActive = true } });
        public Task AddTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task UpdateTariffAsync(Tariff tariff) => Task.CompletedTask;
        public Task<Calibration?> GetCalibrationAsync(string component) => Task.FromResult(SavedCalibration);
        public Task SaveCalibrationAsync(Calibration calibration) { SavedCalibration = calibration; return Task.CompletedTask; }
        public Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh) => Task.FromResult(new EnergyTotals());
    }

    private sealed class StubSettings : ISettingsService
    {
        public AppSettings CurrentSettings { get; set; } = new();
        public event EventHandler<AppSettings>? SettingsChanged;
        public void SaveSettings(AppSettings settings) { CurrentSettings = settings; SettingsChanged?.Invoke(this, settings); }
    }

    private sealed class StubCpu : ICpuService
    {
        public bool IsMobile { get; set; }
        public CpuSnapshot GetSnapshot() => new() { ProcessorName = IsMobile ? "Intel Core Ultra 7 155H" : "AMD Ryzen 7 7800X3D", CoreCount = 8, TotalUsagePercent = 10.0 };
        public void Dispose() { }
    }

    private sealed class StubGpu : IGpuService
    {
        public bool IsIntegrated { get; set; }
        public double Utilization { get; set; }
        public GpuSnapshot GetSnapshot() => new() { Name = IsIntegrated ? "Intel Arc Graphics" : "RTX 4070", IsIntegrated = IsIntegrated, UtilizationPercent = Utilization };
        public void Dispose() { }
    }

    private sealed class StubMem : IMemoryService
    {
        public MemorySnapshot GetSnapshot() => new();
        public void Dispose() { }
    }

    private sealed class StubDisk : IDiskService
    {
        public DiskSnapshot GetSnapshot() => new();
        public void Dispose() { }
    }

    private sealed class StubNet : INetworkService
    {
        public NetworkSnapshot GetSnapshot() => new();
        public void Dispose() { }
    }

    private sealed class StubProc : IProcessService
    {
        public ProcessSnapshot GetSnapshot() => new();
        public bool KillProcess(int processId, out string errorMessage) { errorMessage = string.Empty; return false; }
        public void Dispose() { }
    }
}
