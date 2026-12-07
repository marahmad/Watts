using System.Text;
using Microsoft.Extensions.Logging;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services.Interfaces;

namespace WrenoneWatts.Services;

public class PowerService : IPowerService
{
    private const int MaxSessionSamples = 50_000;

    private readonly ILogger<PowerService> _logger;
    private readonly IHardwareMonitorBridge _hardwareMonitor;
    private readonly IBatteryService _batteryService;
    private readonly IDatabaseService _databaseService;
    private readonly ISettingsService _settingsService;
    private readonly ICpuService _cpuService;
    private readonly IGpuService _gpuService;
    private readonly ISmartPlugService? _smartPlugService;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly Task _initTask;
    private bool _isDisposed;
    private bool _hasUserTariffOverride;
    private bool _hasUserCalibrationOverride;

    private PowerSnapshot _lastSnapshot = new();
    private bool _hasIntegrationAnchor;
    private double _prevTotalWatts;
    private double _prevCpuScaledWatts;
    private double _prevGpuScaledWatts;
    private double _prevOtherScaledWatts;

    private long _currentDbSessionId;
    private double _unpersistedTotalWs;
    private double _unpersistedCpuWs;
    private double _unpersistedGpuWs;
    private double _unpersistedOtherWs;

    // Rolling 300-sample statistical window (~5 minutes @ 1Hz) + EWMA cost forecaster
    private readonly List<double> _rollingPowerWindow = new(300);
    private double _forecastWattsEwma;
    private bool _hasForecastEwma;

    private Tariff _activeTariff = new() { Name = "Default", RatePerKWh = 0.15, CurrencyCode = "USD", CurrencySymbol = "$", IsActive = true };
    private Calibration _systemCalibration = new() { Component = "System", ScaleMultiplier = 1.0, OffsetW = 0 };

    // Session Tracker State
    private readonly object _sessionLock = new();
    private bool _isSessionActive;
    private DateTime? _sessionStartTime;
    private TimeSpan _sessionElapsed = TimeSpan.Zero;
    private double _sessionWattSeconds;
    private double _sessionAccumulatedCost;
    private double _sessionPeakWatts;
    private readonly Queue<SessionSample> _sessionSamples = new();
    private double _learnedLaptopBaseEwma;
    private int _batteryLearningSamples;
    private double _cachedMonthKWh;
    private (double AppW, double PlugW)? _spLowAnchor;
    private (double AppW, double PlugW)? _spHighAnchor;

    public bool IsSessionActive
    {
        get
        {
            lock (_sessionLock)
            {
                return _isSessionActive;
            }
        }
    }

    public PowerService(
        ILogger<PowerService> logger,
        IHardwareMonitorBridge hardwareMonitor,
        IBatteryService batteryService,
        IDatabaseService databaseService,
        ISettingsService settingsService,
        ICpuService cpuService,
        IGpuService gpuService,
        ISmartPlugService? smartPlugService = null)
    {
        _logger = logger;
        _hardwareMonitor = hardwareMonitor;
        _batteryService = batteryService;
        _databaseService = databaseService;
        _settingsService = settingsService;
        _cpuService = cpuService;
        _gpuService = gpuService;
        _smartPlugService = smartPlugService;

        var s = _settingsService.CurrentSettings;
        _activeTariff.RatePerKWh = FiniteNonNegative(s.ElectricityTariffRate, 0.15);
        _activeTariff.CurrencyCode = s.CurrencyCode ?? "USD";
        _activeTariff.CurrencySymbol = s.CurrencySymbol ?? "$";

        _settingsService.SettingsChanged += OnSettingsChanged;

        _initTask = InitializeAsync();
    }

    private static double FiniteOrZero(double value) => double.IsFinite(value) ? value : 0.0;

    private static double FiniteNonNegative(double value, double fallback = 0.0) =>
        double.IsFinite(value) && value >= 0.0 ? value : fallback;

    private static double? FiniteOrNull(double? value) =>
        value.HasValue && double.IsFinite(value.Value) ? value.Value : null;

    private void OnSettingsChanged(object? sender, AppSettings newSettings)
    {
        Tariff snapshot;
        lock (_stateLock)
        {
            _activeTariff.RatePerKWh = FiniteNonNegative(newSettings.ElectricityTariffRate, _activeTariff.RatePerKWh);
            _activeTariff.CurrencyCode = newSettings.CurrencyCode ?? "USD";
            _activeTariff.CurrencySymbol = newSettings.CurrencySymbol ?? "$";
            snapshot = _activeTariff;
        }
        _logger.LogInformation("PowerService updated tariff from settings: {Symbol}{Rate}/kWh ({Code})",
            snapshot.CurrencySymbol, snapshot.RatePerKWh, snapshot.CurrencyCode);
    }

    private async Task InitializeAsync()
    {
        try
        {
            await _databaseService.InitializeAsync().ConfigureAwait(false);

            var s = _settingsService.CurrentSettings;
            var tariffs = (await _databaseService.GetTariffsAsync().ConfigureAwait(false)).ToList();
            var active = tariffs.FirstOrDefault(t => t.IsActive) ?? tariffs.FirstOrDefault();

            Tariff resolvedTariff;
            if (active != null)
            {
                resolvedTariff = active;
                // Settings file is authoritative for user's configured rate & currency
                if (double.IsFinite(s.ElectricityTariffRate) && s.ElectricityTariffRate > 0)
                {
                    resolvedTariff.RatePerKWh = s.ElectricityTariffRate;
                }
                if (!string.IsNullOrEmpty(s.CurrencySymbol))
                {
                    resolvedTariff.CurrencySymbol = s.CurrencySymbol;
                    resolvedTariff.CurrencyCode = s.CurrencyCode ?? "USD";
                }
            }
            else
            {
                resolvedTariff = new Tariff
                {
                    Name = "Default",
                    RatePerKWh = FiniteNonNegative(s.ElectricityTariffRate, 0.15),
                    CurrencyCode = s.CurrencyCode ?? "USD",
                    CurrencySymbol = s.CurrencySymbol ?? "$",
                    IsActive = true
                };
                await _databaseService.AddTariffAsync(resolvedTariff).ConfigureAwait(false);
            }

            long tariffIdForSession;
            lock (_stateLock)
            {
                if (!_hasUserTariffOverride)
                {
                    _activeTariff = resolvedTariff;
                }
                tariffIdForSession = _activeTariff.Id;
            }

            var cal = await _databaseService.GetCalibrationAsync("System").ConfigureAwait(false);
            if (cal != null)
            {
                lock (_stateLock)
                {
                    if (!_hasUserCalibrationOverride)
                    {
                        _systemCalibration = cal;
                    }
                }
            }

            long sessionId = await _databaseService.StartSessionAsync(tariffIdForSession > 0 ? tariffIdForSession : null).ConfigureAwait(false);
            lock (_stateLock)
            {
                _currentDbSessionId = sessionId;
                _logger.LogInformation("PowerService initialized with tariff {Symbol}{Rate}/kWh ({Code}) and calibration scale {Scale}, offset {Offset}W",
                    _activeTariff.CurrencySymbol, _activeTariff.RatePerKWh, _activeTariff.CurrencyCode, _systemCalibration.ScaleMultiplier, _systemCalibration.OffsetW);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fully initialize PowerService.");
        }
    }

    /// <summary>
    /// Computes instantaneous power telemetry from pre-collected snapshots without double-polling PDH counters.
    /// Returns both the PowerSnapshot and the non-overlapping GPU DC contribution used for AC energy attribution.
    /// </summary>
    private (PowerSnapshot Snapshot, double NonOverlappingGpuDcW) ComputeSnapshotCore(
        CpuSnapshot cpuSnap,
        GpuSnapshot gpuSnap,
        double diskActivePercent,
        BatterySnapshot battery)
    {
        var settings = _settingsService.CurrentSettings;
        double safeDiskPct = double.IsFinite(diskActivePercent) ? Math.Clamp(diskActivePercent, 0.0, 100.0) : 0.0;
        double cpuUsage = double.IsFinite(cpuSnap.TotalUsagePercent) ? Math.Clamp(cpuSnap.TotalUsagePercent, 0.0, 100.0) : 0.0;
        double gpuUsage = double.IsFinite(gpuSnap.UtilizationPercent) ? Math.Clamp(gpuSnap.UtilizationPercent, 0.0, 100.0) : 0.0;

        // 1. CPU Power: Priority 1 = Ring-0 MSR/SMU, Priority 2 = Windows Kernel EMI Silicon RAPL, Priority 3 = CMOS DVFS Model
        var rawMsrCpuW = FiniteOrNull(_hardwareMonitor.GetCpuPowerWatts());
        var emiPkgW = FiniteOrNull(cpuSnap.EmiPackagePowerWatts);
        double cpuW;
        string cpuTag;
        bool isCpuMeasured = false;

        if (rawMsrCpuW.HasValue && rawMsrCpuW.Value > 0)
        {
            cpuW = Math.Round(rawMsrCpuW.Value, 1);
            cpuTag = "[Measured]";
            isCpuMeasured = true;
        }
        else if (emiPkgW.HasValue && emiPkgW.Value > 0)
        {
            cpuW = Math.Round(emiPkgW.Value, 1);
            cpuTag = "[Measured: RAPL]";
            isCpuMeasured = true;
        }
        else
        {
            double cpuTdp = double.IsFinite(cpuSnap.NominalTdpWatts) && cpuSnap.NominalTdpWatts > 0
                ? cpuSnap.NominalTdpWatts
                : HardwareTdpHelper.InferCpuTdpWatts(cpuSnap.ProcessorName, cpuSnap.CoreCount);

            double curClock = FiniteOrZero(cpuSnap.CurrentClockGhz);
            double baseClock = FiniteOrZero(cpuSnap.BaseClockGhz);
            if (!string.IsNullOrWhiteSpace(cpuSnap.ProcessorName) && curClock > 0)
            {
                bool isMobile = battery.HasBattery || HardwareTdpHelper.IsMobileCpu(cpuSnap.ProcessorName);
                double maxBoost = HardwareTdpHelper.InferCpuMaxPowerWatts(cpuSnap.ProcessorName, cpuSnap.CoreCount);
                cpuW = PowerMathHelper.CalculatePhysicsCpuWatts(
                    cpuUsage,
                    cpuTdp,
                    maxBoost,
                    curClock,
                    baseClock,
                    FiniteOrNull(cpuSnap.TemperatureCelsius),
                    isMobile);
            }
            else
            {
                cpuW = PowerMathHelper.CalculateDerivedCpuWatts(cpuUsage, cpuTdp);
            }
            cpuTag = $"[Derived: {cpuTdp:F0}W TDP]";
        }

        // 2. GPU Power: Priority 1 = Vendor Shunt Sensor (NVML/ADL/IGCL), Priority 2 = Physics Board Model
        var rawGpuW = FiniteOrNull(gpuSnap.PowerWatts) ?? FiniteOrNull(_hardwareMonitor.GetGpuPowerWatts());
        double gpuW;
        string gpuTag;
        bool isGpuMeasured = false;

        if (rawGpuW.HasValue && rawGpuW.Value > 0)
        {
            gpuW = Math.Round(rawGpuW.Value, 1);
            gpuTag = "[Measured]";
            isGpuMeasured = true;
        }
        else
        {
            double gpuTdp = double.IsFinite(gpuSnap.NominalTdpWatts) && gpuSnap.NominalTdpWatts > 0 && !string.IsNullOrWhiteSpace(gpuSnap.Name)
                ? gpuSnap.NominalTdpWatts
                : HardwareTdpHelper.InferGpuTdpWatts(gpuSnap.Name, gpuSnap.VramTotalBytes);

            if (!string.IsNullOrWhiteSpace(gpuSnap.Name))
            {
                gpuW = PowerMathHelper.CalculatePhysicsGpuWatts(
                    gpuUsage,
                    gpuTdp,
                    gpuSnap.IsIntegrated,
                    FiniteOrNull(gpuSnap.TemperatureCelsius));
            }
            else
            {
                gpuW = PowerMathHelper.CalculateDerivedGpuWatts(gpuUsage, gpuTdp);
            }
            gpuTag = $"[Derived: {gpuTdp:F0}W TDP]";
        }

        // 2b. Secondary GPU Power Aggregation (e.g. dual-GPU desktops or hybrid adapters not in CPU RAPL)
        double secGpuAddedW = 0.0;
        var (secGpuW, _, secIsInt) = _hardwareMonitor.GetSecondaryGpuTelemetry();
        if (secGpuW.HasValue && double.IsFinite(secGpuW.Value) && secGpuW.Value > 0.5 &&
            !(secIsInt && isCpuMeasured))
        {
            secGpuAddedW = Math.Round(secGpuW.Value, 1);
            gpuW = Math.Round(gpuW + secGpuAddedW, 1);
            isGpuMeasured = true;
            gpuTag = "[Measured]";
        }

        // 3. Peripherals & Motherboard Power: Hardware VRM/SuperIO/EMI DRAM sensors -> Dynamic Rig Model (VRM + Cubic Fan + Laptop Brightness)
        var mbPower = FiniteOrNull(_hardwareMonitor.GetMotherboardPowerWatts());
        var dramPower = FiniteOrNull(_hardwareMonitor.GetMemoryPowerWatts()) ?? FiniteOrNull(cpuSnap.EmiDramPowerWatts);

        double? fanSpeedPct = null;
        if (!battery.HasBattery && settings.EnableDynamicFanPhysics)
        {
            fanSpeedPct = FiniteOrNull(_hardwareMonitor.GetChassisFanSpeedPercent());
            if (!fanSpeedPct.HasValue)
            {
                double maxTemp = Math.Max(FiniteOrNull(cpuSnap.TemperatureCelsius) ?? 0.0, FiniteOrNull(gpuSnap.TemperatureCelsius) ?? 0.0);
                fanSpeedPct = maxTemp > 25.0
                    ? Math.Clamp(25.0 + ((maxTemp - 35.0) * 1.45), 28.0, 95.0)
                    : Math.Clamp(30.0 + (Math.Max(cpuUsage, gpuUsage) * 0.55), 30.0, 90.0);
            }
        }

        double? brightnessPct = battery.HasBattery ? FiniteOrNull(_hardwareMonitor.GetLaptopBrightnessPercent()) : null;
        double cpuWattsForVrm = settings.EnableVrmLossModeling ? cpuW : 0.0;

        double estimatedOtherW = FiniteNonNegative(HardwareTdpHelper.InferPeripheralsPowerWatts(
            battery.HasBattery,
            mbPower,
            dramPower,
            settings,
            safeDiskPct,
            fanSpeedPct,
            cpuWattsForVrm,
            brightnessPct));

        string otherTag = (mbPower.HasValue && mbPower.Value > 0) ? "[Measured]" : "[Dynamic Model]";

        // Avoid double-counting integrated SoC GPU power if CPU Package RAPL is already measured on an iGPU-only system
        double nonOverlappingPrimaryGpuW = (gpuSnap.IsIntegrated && isCpuMeasured && !(isGpuMeasured && secGpuAddedW <= 0.0 && !gpuSnap.IsIntegrated))
            ? 0.0
            : Math.Max(0.0, gpuW - secGpuAddedW);
        if (!gpuSnap.IsIntegrated && (isGpuMeasured || rawGpuW.HasValue || !isCpuMeasured))
        {
            nonOverlappingPrimaryGpuW = Math.Max(0.0, gpuW - secGpuAddedW);
        }
        else if (gpuSnap.IsIntegrated && isCpuMeasured)
        {
            nonOverlappingPrimaryGpuW = 0.0;
        }
        double nonOverlappingGpuDcW = nonOverlappingPrimaryGpuW + secGpuAddedW;
        double dcWatts = Math.Round(cpuW + nonOverlappingGpuDcW + estimatedOtherW, 1);

        // Dynamic hardware-aware gauge ceilings (computed before brick inference)
        double cpuMax = Math.Max(35.0, double.IsFinite(cpuSnap.MaxPowerWatts) && cpuSnap.MaxPowerWatts > 0
            ? cpuSnap.MaxPowerWatts
            : HardwareTdpHelper.InferCpuMaxPowerWatts(cpuSnap.ProcessorName, cpuSnap.CoreCount));
        double gpuMax = Math.Max(25.0, double.IsFinite(gpuSnap.NominalTdpWatts) && gpuSnap.NominalTdpWatts > 0 && !string.IsNullOrWhiteSpace(gpuSnap.Name)
            ? Math.Round(gpuSnap.NominalTdpWatts * 1.1, 0)
            : HardwareTdpHelper.InferGpuTdpWatts(gpuSnap.Name, gpuSnap.VramTotalBytes));

        double wallWatts;
        double effectivePsuEff = 100.0;
        double psuLossWatts = 0.0;
        double psuLoadPct = 0.0;
        double batteryChargeDcW = 0.0;
        bool isVerified = false;
        var confidence = DataConfidence.Estimated;
        string totalTag = "[Estimated]";
        string noticeText;

        Calibration calSnapshot;
        lock (_stateLock)
        {
            calSnapshot = _systemCalibration;
        }
        double calScale = double.IsFinite(calSnapshot.ScaleMultiplier) ? calSnapshot.ScaleMultiplier : 1.0;
        double calOffset = double.IsFinite(calSnapshot.OffsetW) ? calSnapshot.OffsetW : 0.0;

        double? dischargeMw = FiniteOrNull(battery.DischargeRateMilliwatts);

        // 4. Total Wall / System Power: Ground-Truth Battery Shunt vs Digital PSU Telemetry vs Non-Linear 80 PLUS AC Conversion
        if (battery.HasBattery && !battery.IsCharging && dischargeMw.HasValue && dischargeMw.Value > 0)
        {
            double dischargeW = dischargeMw.Value / 1000.0;
            wallWatts = Math.Round(dischargeW, 1);
            dcWatts = wallWatts;
            estimatedOtherW = Math.Max(0, Math.Round(wallWatts - cpuW - nonOverlappingGpuDcW, 1));
            isVerified = true;
            confidence = DataConfidence.High;
            totalTag = "[Measured: Battery Gas-Gauge]";
            noticeText = "Physically metered via hardware battery Coulomb-counter shunt IC (±1–2% ground truth)";

            // Online self-learning: separate unmonitored laptop board baseline from dynamic panel/disk/VRM draw for when AC is plugged back in
            double panelW = brightnessPct.HasValue ? PowerMathHelper.CalculateLaptopPanelWatts(brightnessPct.Value) : 2.5;
            double driveW = Math.Clamp(safeDiskPct / 100.0, 0.0, 1.0) * 2.0;
            double mobileVrmW = settings.EnableVrmLossModeling ? PowerMathHelper.CalculateCpuVrmLossWatts(cpuW, isMobile: true) : 0.0;
            double observedBase = dischargeW - cpuW - nonOverlappingGpuDcW - panelW - driveW - mobileVrmW;
            if (double.IsFinite(observedBase) && observedBase >= 1.5 && observedBase <= 18.0)
            {
                double? learnedToPersist = null;
                lock (_stateLock)
                {
                    _learnedLaptopBaseEwma = _batteryLearningSamples == 0
                        ? observedBase
                        : (0.15 * observedBase) + (0.85 * _learnedLaptopBaseEwma);
                    _batteryLearningSamples++;
                    if (_batteryLearningSamples % 15 == 0 && !SettingsService.IsCaptureAutomationActive)
                    {
                        double rounded = Math.Round(_learnedLaptopBaseEwma, 1);
                        if (Math.Abs(settings.LearnedLaptopBaseOtherWatts - rounded) >= 0.4)
                        {
                            learnedToPersist = rounded;
                        }
                    }
                }
                if (learnedToPersist.HasValue)
                {
                    double valToSave = learnedToPersist.Value;
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            var cur = _settingsService.CurrentSettings;
                            if (Math.Abs(cur.LearnedLaptopBaseOtherWatts - valToSave) >= 0.4)
                            {
                                var clone = cur.Clone();
                                clone.LearnedLaptopBaseOtherWatts = valToSave;
                                _settingsService.SaveSettings(clone);
                            }
                        }
                        catch { }
                    });
                }
            }
        }
        else
        {
            // Active Battery Charging Power when laptop is plugged into AC (+5% BMS/NVDC charger stage loss)
            if (battery.HasBattery && battery.IsCharging &&
                battery.ChargeRateMilliwatts.HasValue &&
                double.IsFinite(battery.ChargeRateMilliwatts.Value) &&
                battery.ChargeRateMilliwatts.Value > 100.0)
            {
                batteryChargeDcW = Math.Round((battery.ChargeRateMilliwatts.Value / 1000.0) * 1.05, 1);
                estimatedOtherW = Math.Round(estimatedOtherW + batteryChargeDcW, 1);
                dcWatts = Math.Round(dcWatts + batteryChargeDcW, 1);
            }

            var (psuAcIn, psuDcOut, psuEff, psuName) = _hardwareMonitor.GetDigitalPsuTelemetry();
            bool isAllSiliconMeasured = isCpuMeasured && (isGpuMeasured || gpuSnap.IsIntegrated);
            bool isCalibrated = Math.Abs(calScale - 1.0) > 0.001 || Math.Abs(calOffset) > 0.05;
            double pcWallWatts;
            string psuDesc;
            double? uncalibratedModelWall = null;

            if (psuAcIn.HasValue && double.IsFinite(psuAcIn.Value) && psuAcIn.Value > 5.0)
            {
                pcWallWatts = Math.Max(0.0, Math.Round((psuAcIn.Value * calScale) + calOffset, 1));
                double resolvedEff = psuEff.HasValue && double.IsFinite(psuEff.Value)
                    ? psuEff.Value
                    : (psuDcOut.HasValue && double.IsFinite(psuDcOut.Value) && psuDcOut.Value > 1.0
                        ? (psuDcOut.Value / psuAcIn.Value) * 100.0
                        : (dcWatts > 0.5 ? (dcWatts / psuAcIn.Value) * 100.0 : 85.0));
                effectivePsuEff = Math.Round(Math.Clamp(resolvedEff, 50.0, 99.0), 1);
                isVerified = true;
                confidence = DataConfidence.High;
                totalTag = isCalibrated ? "[Calibrated Wall]" : "[Measured: Digital PSU]";
                psuDesc = !string.IsNullOrWhiteSpace(psuName)
                    ? $"{psuName} USB-HID ({effectivePsuEff:F1}% eff.)"
                    : $"Digital PSU USB-HID ({effectivePsuEff:F1}% eff.)";
            }
            else if (battery.HasBattery &&
                     settings.EnableLaptopBrickModeling &&
                     !string.Equals(settings.PsuRatingCode, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                int brickW = settings.LaptopBrickRatedWatts >= 45
                    ? settings.LaptopBrickRatedWatts
                    : PowerMathHelper.InferLaptopBrickRatedWatts(cpuMax, gpuMax, gpuSnap.IsIntegrated);

                effectivePsuEff = PowerMathHelper.EvaluateLaptopBrickEfficiencyPercent(dcWatts, brickW);
                uncalibratedModelWall = dcWatts / Math.Clamp(effectivePsuEff / 100.0, 0.50, 0.99);

                pcWallWatts = PowerMathHelper.CalculateWallWatts(
                    dcWatts,
                    effectivePsuEff,
                    calScale,
                    calOffset);

                psuLoadPct = Math.Round(Math.Clamp((dcWatts / brickW) * 100.0, 0.0, 120.0), 1);
                confidence = isCalibrated ? DataConfidence.High : (isAllSiliconMeasured ? DataConfidence.Medium : DataConfidence.Estimated);
                totalTag = isCalibrated
                    ? "[Calibrated Wall]"
                    : (isAllSiliconMeasured ? "[Derived: Measured Rails]" : "[Modeled]");

                string chargeNote = batteryChargeDcW > 0.0 ? $" · +{batteryChargeDcW:F1}W charging" : string.Empty;
                psuDesc = $"{brickW}W Laptop AC Brick ({effectivePsuEff:F1}% eff. @ {psuLoadPct:F0}% load{chargeNote})";
            }
            else
            {
                effectivePsuEff = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(
                    dcWatts,
                    settings.PsuRatedWatts,
                    settings.PsuRatingCode,
                    settings.PsuEfficiencyPercent);

                uncalibratedModelWall = dcWatts / Math.Clamp(effectivePsuEff / 100.0, 0.50, 0.99);

                pcWallWatts = PowerMathHelper.CalculateWallWatts(
                    dcWatts,
                    effectivePsuEff,
                    calScale,
                    calOffset);

                psuLoadPct = settings.PsuRatedWatts > 0
                    ? Math.Round(Math.Clamp((dcWatts / settings.PsuRatedWatts) * 100.0, 0.0, 120.0), 1)
                    : 0.0;

                confidence = isCalibrated ? DataConfidence.High : (isAllSiliconMeasured ? DataConfidence.Medium : DataConfidence.Estimated);
                totalTag = isCalibrated
                    ? "[Calibrated Wall]"
                    : (isAllSiliconMeasured ? "[Derived: Measured Rails]" : "[Modeled]");

                psuDesc = string.IsNullOrWhiteSpace(settings.PsuRatingCode) || settings.PsuRatingCode.Equals("Custom", StringComparison.OrdinalIgnoreCase)
                    ? $"{effectivePsuEff:F0}% PSU"
                    : $"80+ {settings.PsuRatingCode} curve ({effectivePsuEff:F1}% @ {psuLoadPct:F0}% load, +{Math.Max(0.0, pcWallWatts - dcWatts):F1}W AC loss)";
            }

            psuLossWatts = Math.Max(0.0, Math.Round(pcWallWatts - dcWatts, 1));
            if (psuLoadPct <= 0.0 && settings.PsuRatedWatts > 0)
            {
                psuLoadPct = Math.Round(Math.Clamp((dcWatts / settings.PsuRatedWatts) * 100.0, 0.0, 120.0), 1);
            }

            double monitorAcWatts = (!battery.HasBattery && settings.IncludeExternalMonitors)
                ? PowerMathHelper.CalculateExternalMonitorWatts(settings.ExternalMonitorCount, settings.MonitorSizeInches, settings.MonitorRefreshRateHz)
                : 0.0;

            wallWatts = Math.Round(pcWallWatts + monitorAcWatts, 1);
            if (monitorAcWatts > 0.0)
            {
                estimatedOtherW = Math.Round(estimatedOtherW + monitorAcWatts, 1);
            }

            string displayNote = monitorAcWatts > 0.0
                ? $" + {monitorAcWatts:F0}W Display ({settings.ExternalMonitorCount}×)"
                : string.Empty;

            if (isVerified && !isCalibrated)
            {
                noticeText = $"Hardware-metered AC wall draw via {psuDesc}{displayNote}";
            }
            else if (isAllSiliconMeasured)
            {
                noticeText = $"Silicon rails physically metered (CPU + GPU = {cpuW + gpuW:F1}W DC) · Wall AC via {psuDesc}{displayNote}";
            }
            else if (isCpuMeasured)
            {
                noticeText = $"CPU silicon RAPL metered ({cpuW:F1}W) · GPU & AC wall via {psuDesc}{displayNote}";
            }
            else
            {
                noticeText = $"Hardware rails & AC wall modeled via {psuDesc}{displayNote} · Use Calibrate Power to match a wall meter";
            }

            // Priority Override: Fresh LAN Wi-Fi Smart Plug Ground Truth (+ optional 2-point auto-calibration)
            if (settings.EnableSmartPlug && _smartPlugService != null)
            {
                var sp = _smartPlugService.GetLatestReading();
                if (sp.Watts.HasValue && double.IsFinite(sp.Watts.Value) && sp.Watts.Value > 2.0 &&
                    (DateTime.UtcNow - sp.TimestampUtc).TotalSeconds <= 12.0)
                {
                    wallWatts = Math.Round(sp.Watts.Value, 1);
                    psuLossWatts = Math.Max(0.0, Math.Round(wallWatts - dcWatts, 1));
                    isVerified = true;
                    confidence = DataConfidence.High;
                    totalTag = "[Measured: Smart Plug]";
                    string plugLabel = string.IsNullOrWhiteSpace(sp.DeviceLabel) ? "LAN Smart Plug" : sp.DeviceLabel;
                    noticeText = $"Hardware-metered AC wall draw via {plugLabel} ({wallWatts:F1}W @ outlet)";

                    if (settings.SmartPlugAutoCalibrate && !SettingsService.IsCaptureAutomationActive &&
                        uncalibratedModelWall.HasValue && uncalibratedModelWall.Value > 5.0)
                    {
                        double appUnCal = uncalibratedModelWall.Value;
                        double plugW = wallWatts;
                        Calibration? solvedCal = null;
                        lock (_stateLock)
                        {
                            if (_spLowAnchor == null || appUnCal < _spLowAnchor.Value.AppW)
                                _spLowAnchor = (appUnCal, plugW);
                            if (_spHighAnchor == null || appUnCal > _spHighAnchor.Value.AppW)
                                _spHighAnchor = (appUnCal, plugW);

                            if (_spLowAnchor.HasValue && _spHighAnchor.HasValue &&
                                _spHighAnchor.Value.AppW - _spLowAnchor.Value.AppW >= 25.0)
                            {
                                var (sMult, sOff) = PowerMathHelper.SolveTwoPointCalibration(
                                    _spLowAnchor.Value.AppW, _spLowAnchor.Value.PlugW,
                                    _spHighAnchor.Value.AppW, _spHighAnchor.Value.PlugW);
                                if (Math.Abs(sMult - _systemCalibration.ScaleMultiplier) >= 0.02 ||
                                    Math.Abs(sOff - _systemCalibration.OffsetW) >= 1.5)
                                {
                                    solvedCal = new Calibration
                                    {
                                        Component = "System",
                                        ScaleMultiplier = sMult,
                                        OffsetW = sOff
                                    };
                                }
                            }
                        }
                        if (solvedCal != null)
                        {
                            ApplyCalibration(solvedCal);
                        }
                    }
                }
            }
        }

        double otherMax = battery.HasBattery ? 60.0 : Math.Max(50.0, Math.Ceiling((estimatedOtherW * 2.0) / 10.0) * 10.0);
        double totalMax = battery.HasBattery
            ? Math.Max(65.0, cpuMax + (gpuSnap.IsIntegrated ? 15.0 : gpuMax))
            : Math.Max(250.0, Math.Round((cpuMax + gpuMax + otherMax) / 0.82 / 50.0) * 50.0);

        // Statistical telemetry snapshot from rolling window + EWMA forecaster
        double avgW, p95W, p99W, peakW, minW, stdW, rollingAvg;
        lock (_stateLock)
        {
            if (_rollingPowerWindow.Count > 0)
            {
                avgW = Math.Round(_rollingPowerWindow.Average(), 1);
                p95W = Math.Round(PowerMathHelper.CalculatePercentile(_rollingPowerWindow, 95.0), 1);
                p99W = Math.Round(PowerMathHelper.CalculatePercentile(_rollingPowerWindow, 99.0), 1);
                peakW = Math.Round(_rollingPowerWindow.Max(), 1);
                minW = Math.Round(_rollingPowerWindow.Min(), 1);
                stdW = Math.Round(PowerMathHelper.CalculateStandardDeviation(_rollingPowerWindow), 1);
            }
            else
            {
                avgW = p95W = p99W = peakW = minW = wallWatts;
                stdW = 0.0;
            }

            rollingAvg = _hasForecastEwma ? Math.Round(_forecastWattsEwma, 1) : avgW;
        }

        double carbonGPerHr = PowerMathHelper.CalculateCarbonGramsPerHour(wallWatts, settings.CarbonIntensityGramsPerKWh);

        var snapshot = new PowerSnapshot
        {
            CpuWatts = cpuW,
            GpuWatts = gpuW,
            EstimatedOtherWatts = estimatedOtherW,
            DcSystemWatts = dcWatts,
            TotalSystemWatts = wallWatts,
            PsuConversionLossWatts = psuLossWatts,
            BatteryChargingWatts = batteryChargeDcW,
            SecondaryGpuWatts = secGpuAddedW,
            EffectivePsuEfficiencyPercent = effectivePsuEff,
            PsuLoadPercent = psuLoadPct,
            TotalMaxWatts = totalMax,
            CpuMaxWatts = cpuMax,
            GpuMaxWatts = gpuMax,
            OtherMaxWatts = otherMax,
            RollingAverageWatts = rollingAvg,
            P95Watts = Math.Max(wallWatts, p95W),
            P99Watts = Math.Max(wallWatts, p99W),
            PeakWatts = Math.Max(wallWatts, peakW),
            MinWatts = Math.Min(wallWatts, minW),
            VolatilityWatts = stdW,
            CarbonGramsPerHour = carbonGPerHr,
            IsBatteryDischargeVerified = isVerified,
            Confidence = confidence,
            CpuConfidenceTag = cpuTag,
            GpuConfidenceTag = gpuTag,
            OtherConfidenceTag = otherTag,
            TotalConfidenceTag = totalTag,
            NoticeText = noticeText
        };

        return (snapshot, nonOverlappingGpuDcW);
    }

    public PowerSnapshot GetCurrentPower()
    {
        var battery = _batteryService.GetSnapshot();
        var cpuSnap = _cpuService.GetSnapshot();
        var gpuSnap = _gpuService.GetSnapshot();

        var (snap, _) = ComputeSnapshotCore(cpuSnap, gpuSnap, 0.0, battery);
        lock (_stateLock)
        {
            _lastSnapshot = snap;
        }
        return snap;
    }

    public void AccumulateEnergy(TimeSpan elapsedSinceLastTick)
    {
        var battery = _batteryService.GetSnapshot();
        var cpuSnap = _cpuService.GetSnapshot();
        var gpuSnap = _gpuService.GetSnapshot();
        var diskSnap = new DiskSnapshot();
        EvaluateAndAccumulate(cpuSnap, gpuSnap, diskSnap, battery, elapsedSinceLastTick);
    }

    public PowerSnapshot EvaluateAndAccumulate(
        CpuSnapshot cpuSnap,
        GpuSnapshot gpuSnap,
        DiskSnapshot diskSnap,
        BatterySnapshot batterySnap,
        TimeSpan elapsedSinceLastTick)
    {
        if (elapsedSinceLastTick < TimeSpan.Zero)
        {
            elapsedSinceLastTick = TimeSpan.Zero;
        }

        if (elapsedSinceLastTick.TotalSeconds > 5.0)
        {
            _logger.LogInformation("Sleep/wake transition detected: elapsed {Elapsed:F1}s. Guarding sleep interval.",
                elapsedSinceLastTick.TotalSeconds);
            elapsedSinceLastTick = PowerMathHelper.GuardSleepInterval(elapsedSinceLastTick);
            if (elapsedSinceLastTick < TimeSpan.Zero)
            {
                elapsedSinceLastTick = TimeSpan.Zero;
            }
        }

        double dtSec = Math.Max(0.0, elapsedSinceLastTick.TotalSeconds);

        // Update rolling window & EWMA forecaster first so ComputeSnapshotCore includes current tick
        var (prelimSnap, nonOverlappingGpuDcW) = ComputeSnapshotCore(cpuSnap, gpuSnap, diskSnap.ActiveTimePercent, batterySnap);

        double totalWs;
        double cpuWs;
        double gpuWs;
        double otherWs;
        double activeRate;
        bool shouldFlush;

        lock (_stateLock)
        {
            double sampleWatts = FiniteNonNegative(prelimSnap.TotalSystemWatts);
            _rollingPowerWindow.Add(sampleWatts);
            if (_rollingPowerWindow.Count > 300)
            {
                _rollingPowerWindow.RemoveAt(0);
            }

            if (!_hasForecastEwma)
            {
                _forecastWattsEwma = sampleWatts;
                _hasForecastEwma = true;
            }
            else
            {
                // Long-horizon EWMA (~25s time constant) prevents 1s bursts from distorting daily/monthly cost forecasts
                _forecastWattsEwma = (0.04 * sampleWatts) + (0.96 * _forecastWattsEwma);
            }

            prelimSnap.RollingAverageWatts = Math.Round(_forecastWattsEwma, 1);
            prelimSnap.P95Watts = Math.Round(PowerMathHelper.CalculatePercentile(_rollingPowerWindow, 95.0), 1);
            prelimSnap.P99Watts = Math.Round(PowerMathHelper.CalculatePercentile(_rollingPowerWindow, 99.0), 1);
            prelimSnap.PeakWatts = Math.Round(_rollingPowerWindow.Max(), 1);
            prelimSnap.MinWatts = Math.Round(_rollingPowerWindow.Min(), 1);
            prelimSnap.VolatilityWatts = Math.Round(PowerMathHelper.CalculateStandardDeviation(_rollingPowerWindow), 1);

            // Compute AC-attributed rail watts so CpuWh + GpuWh + OtherWh === TotalConsumedWh (exact energy conservation).
            // Use nonOverlappingGpuDcW so an integrated GPU already inside CPU package RAPL is not double-attributed.
            double rawRailSum = Math.Max(0.1, prelimSnap.CpuWatts + nonOverlappingGpuDcW + prelimSnap.EstimatedOtherWatts);
            double acScale = prelimSnap.TotalSystemWatts / rawRailSum;
            double curCpuScaledW = prelimSnap.CpuWatts * acScale;
            double curGpuScaledW = nonOverlappingGpuDcW * acScale;
            double curOtherScaledW = prelimSnap.EstimatedOtherWatts * acScale;

            if (!_hasIntegrationAnchor)
            {
                _prevTotalWatts = prelimSnap.TotalSystemWatts;
                _prevCpuScaledWatts = curCpuScaledW;
                _prevGpuScaledWatts = curGpuScaledW;
                _prevOtherScaledWatts = curOtherScaledW;
                _hasIntegrationAnchor = true;
            }

            // True Trapezoidal Numerical Integration between P(t_{i-1}) and P(t_i)
            totalWs = FiniteNonNegative(PowerMathHelper.IntegrateTrapezoidalWattSeconds(_prevTotalWatts, prelimSnap.TotalSystemWatts, dtSec));
            cpuWs = FiniteNonNegative(PowerMathHelper.IntegrateTrapezoidalWattSeconds(_prevCpuScaledWatts, curCpuScaledW, dtSec));
            gpuWs = FiniteNonNegative(PowerMathHelper.IntegrateTrapezoidalWattSeconds(_prevGpuScaledWatts, curGpuScaledW, dtSec));
            otherWs = Math.Max(0.0, totalWs - cpuWs - gpuWs);

            // If hardware silicon RAPL accumulator delta (EmiIntervalEnergyWh) captured inter-tick micro-bursts,
            // incorporate exact silicon delta adjustment!
            var emiIntervalWh = FiniteOrNull(cpuSnap.EmiIntervalEnergyWh);
            if (emiIntervalWh.HasValue && emiIntervalWh.Value > 0 && dtSec is > 0.05 and <= 5.0)
            {
                double exactCpuDcWs = emiIntervalWh.Value * 3600.0;
                double trapCpuDcWs = PowerMathHelper.IntegrateTrapezoidalWattSeconds(_prevCpuScaledWatts / Math.Max(0.5, acScale), prelimSnap.CpuWatts, dtSec);
                double microBurstDeltaWs = (exactCpuDcWs - trapCpuDcWs) * acScale;
                if (double.IsFinite(microBurstDeltaWs) && Math.Abs(microBurstDeltaWs) < totalWs * 0.5)
                {
                    totalWs = Math.Max(0.0, totalWs + microBurstDeltaWs);
                    cpuWs = Math.Max(0.0, cpuWs + microBurstDeltaWs);
                }
            }

            _prevTotalWatts = prelimSnap.TotalSystemWatts;
            _prevCpuScaledWatts = curCpuScaledW;
            _prevGpuScaledWatts = curGpuScaledW;
            _prevOtherScaledWatts = curOtherScaledW;

            _unpersistedTotalWs += totalWs;
            _unpersistedCpuWs += cpuWs;
            _unpersistedGpuWs += gpuWs;
            _unpersistedOtherWs += otherWs;

            _lastSnapshot = prelimSnap;
            activeRate = GetEffectiveRateLocked();
            shouldFlush = _unpersistedTotalWs >= 30.0 && _currentDbSessionId > 0 && !_isDisposed;
        }

        // Session Tracker accumulation
        lock (_sessionLock)
        {
            if (_isSessionActive)
            {
                _sessionElapsed += elapsedSinceLastTick;
                _sessionWattSeconds += totalWs;
                if (prelimSnap.TotalSystemWatts > _sessionPeakWatts)
                {
                    _sessionPeakWatts = prelimSnap.TotalSystemWatts;
                }

                double cumWh = PowerMathHelper.WattSecondsToWh(_sessionWattSeconds);
                double tickWh = PowerMathHelper.WattSecondsToWh(totalWs);
                _sessionAccumulatedCost += PowerMathHelper.CalculateCost(tickWh, activeRate);

                while (_sessionSamples.Count >= MaxSessionSamples)
                {
                    _sessionSamples.Dequeue();
                }

                _sessionSamples.Enqueue(new SessionSample
                {
                    Timestamp = DateTime.UtcNow,
                    CpuWatts = prelimSnap.CpuWatts,
                    GpuWatts = prelimSnap.GpuWatts,
                    OtherWatts = prelimSnap.EstimatedOtherWatts,
                    TotalWatts = prelimSnap.TotalSystemWatts,
                    CumulativeWh = Math.Round(cumWh, 4),
                    Cost = Math.Round(_sessionAccumulatedCost, 6),
                    Confidence = prelimSnap.TotalConfidenceTag
                });
            }
        }

        // Persist to SQLite periodically (~every 30 Watt-seconds)
        if (shouldFlush)
        {
            _ = FlushAsync();
        }

        return prelimSnap;
    }

    public async Task FlushAsync()
    {
        await _initTask.ConfigureAwait(false);
        await FlushCoreAsync().ConfigureAwait(false);
    }

    private async Task FlushCoreAsync()
    {
        await _flushLock.WaitAsync().ConfigureAwait(false);
        try
        {
            double totalWs, cpuWs, gpuWs, otherWs;
            long sessionId;

            lock (_stateLock)
            {
                if (_unpersistedTotalWs <= 0.001) return;
                totalWs = _unpersistedTotalWs;
                cpuWs = _unpersistedCpuWs;
                gpuWs = _unpersistedGpuWs;
                otherWs = _unpersistedOtherWs;
                sessionId = _currentDbSessionId;

                _unpersistedTotalWs = 0;
                _unpersistedCpuWs = 0;
                _unpersistedGpuWs = 0;
                _unpersistedOtherWs = 0;
            }

            try
            {
                if (sessionId > 0)
                {
                    await _databaseService.AccumulateSessionEnergyAsync(sessionId, totalWs).ConfigureAwait(false);
                }

                var now = DateTime.UtcNow;
                var hourBucket = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);

                var history = new EnergyHistory
                {
                    Timestamp = hourBucket,
                    Resolution = "Hour",
                    EnergyConsumedWh = totalWs / 3600.0,
                    CpuEnergyWh = cpuWs / 3600.0,
                    GpuEnergyWh = gpuWs / 3600.0,
                    OtherEnergyWh = otherWs / 3600.0
                };

                await _databaseService.LogHistoryAsync(history).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    _unpersistedTotalWs += totalWs;
                    _unpersistedCpuWs += cpuWs;
                    _unpersistedGpuWs += gpuWs;
                    _unpersistedOtherWs += otherWs;
                }
                _logger.LogError(ex, "Failed to persist energy accumulation.");
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    public async Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution)
    {
        await _initTask.ConfigureAwait(false);
        return await _databaseService.GetHistoryAsync(period, resolution).ConfigureAwait(false);
    }

    private double GetEffectiveRateLocked()
    {
        var settings = _settingsService.CurrentSettings;
        if (settings.EnableTimeOfUsePricing || settings.EnableTieredSlabPricing || settings.UtilityTaxAndSurchargePercent > 0.001)
        {
            return PowerMathHelper.GetEffectiveInstantRate(settings, DateTime.Now, _cachedMonthKWh);
        }
        return FiniteNonNegative(_activeTariff.RatePerKWh);
    }

    public double CalculateCost(double energyWh)
    {
        double rate;
        lock (_stateLock)
        {
            rate = GetEffectiveRateLocked();
        }
        return PowerMathHelper.CalculateCost(FiniteNonNegative(energyWh), rate);
    }

    public async Task SetActiveTariffAsync(Tariff tariff)
    {
        ArgumentNullException.ThrowIfNull(tariff);
        tariff.RatePerKWh = FiniteNonNegative(tariff.RatePerKWh);

        Tariff previous;
        lock (_stateLock)
        {
            previous = _activeTariff;
            if (tariff.Id == 0 && previous.Id > 0 &&
                string.Equals(previous.Name, tariff.Name, StringComparison.OrdinalIgnoreCase))
            {
                tariff.Id = previous.Id;
            }
            _activeTariff = tariff;
            _hasUserTariffOverride = true;
        }

        await _initTask.ConfigureAwait(false);

        if (tariff.Id == 0)
        {
            await _databaseService.AddTariffAsync(tariff).ConfigureAwait(false);
        }
        else
        {
            await _databaseService.UpdateTariffAsync(tariff).ConfigureAwait(false);
        }
    }

    public Tariff GetActiveTariff()
    {
        lock (_stateLock)
        {
            return _activeTariff;
        }
    }

    public async Task<EnergyTotals> GetEnergyTotalsAsync()
    {
        await _initTask.ConfigureAwait(false);

        double rate;
        lock (_stateLock)
        {
            rate = FiniteNonNegative(_activeTariff.RatePerKWh);
        }

        var settings = _settingsService.CurrentSettings;
        var dbTotals = await _databaseService.GetTotalsAsync(rate, settings).ConfigureAwait(false);

        double effectiveRate;
        double unpersistedKWh;
        lock (_stateLock)
        {
            _cachedMonthKWh = dbTotals.MonthKWh;
            effectiveRate = GetEffectiveRateLocked();
            unpersistedKWh = (_unpersistedTotalWs / 3600.0) / 1000.0;
        }

        if (unpersistedKWh > 0)
        {
            double extraCost = unpersistedKWh * effectiveRate;
            dbTotals.TodayKWh = Math.Round(dbTotals.TodayKWh + unpersistedKWh, 4);
            dbTotals.TodayCost = Math.Round(dbTotals.TodayCost + extraCost, 4);
            dbTotals.MonthKWh = Math.Round(dbTotals.MonthKWh + unpersistedKWh, 3);
            dbTotals.MonthCost = Math.Round(dbTotals.MonthCost + extraCost, 2);
            dbTotals.LifetimeKWh = Math.Round(dbTotals.LifetimeKWh + unpersistedKWh, 3);
            dbTotals.LifetimeCost = Math.Round(dbTotals.LifetimeCost + extraCost, 2);
        }

        return dbTotals;
    }

    private static Calibration SanitizeCalibration(Calibration calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return new Calibration
        {
            Id = calibration.Id,
            Component = string.IsNullOrWhiteSpace(calibration.Component) ? "System" : calibration.Component,
            ScaleMultiplier = double.IsFinite(calibration.ScaleMultiplier) ? calibration.ScaleMultiplier : 1.0,
            OffsetW = double.IsFinite(calibration.OffsetW) ? calibration.OffsetW : 0.0
        };
    }

    public void ApplyCalibration(Calibration calibration)
    {
        var safeCal = SanitizeCalibration(calibration);
        lock (_stateLock)
        {
            _systemCalibration = safeCal;
            _hasUserCalibrationOverride = true;
        }

        _ = PersistCalibrationSafeAsync(safeCal);
        _logger.LogInformation("Applied new calibration: ScaleMultiplier={Scale}, OffsetW={Offset}",
            safeCal.ScaleMultiplier, safeCal.OffsetW);
    }

    public async Task ApplyCalibrationAsync(Calibration calibration)
    {
        var safeCal = SanitizeCalibration(calibration);
        lock (_stateLock)
        {
            _systemCalibration = safeCal;
            _hasUserCalibrationOverride = true;
        }

        await _initTask.ConfigureAwait(false);
        await _databaseService.SaveCalibrationAsync(safeCal).ConfigureAwait(false);
        _logger.LogInformation("Applied and saved calibration: ScaleMultiplier={Scale}, OffsetW={Offset}",
            safeCal.ScaleMultiplier, safeCal.OffsetW);
    }

    private async Task PersistCalibrationSafeAsync(Calibration calibration)
    {
        try
        {
            await _initTask.ConfigureAwait(false);
            await _databaseService.SaveCalibrationAsync(calibration).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist calibration.");
        }
    }

    public Calibration GetCurrentCalibration()
    {
        lock (_stateLock)
        {
            return _systemCalibration;
        }
    }

    // Session Tracker
    public void StartSession()
    {
        lock (_sessionLock)
        {
            if (!_isSessionActive)
            {
                _isSessionActive = true;
                _sessionStartTime ??= DateTime.UtcNow;
                _logger.LogInformation("Energy tracking session started.");
            }
        }
    }

    public void PauseSession()
    {
        lock (_sessionLock)
        {
            _isSessionActive = false;
            _logger.LogInformation("Energy tracking session paused.");
        }
    }

    public void ResetSession()
    {
        lock (_sessionLock)
        {
            _isSessionActive = false;
            _sessionStartTime = null;
            _sessionElapsed = TimeSpan.Zero;
            _sessionWattSeconds = 0;
            _sessionAccumulatedCost = 0;
            _sessionPeakWatts = 0;
            _sessionSamples.Clear();
            _logger.LogInformation("Energy tracking session reset.");
        }
    }

    public SessionSnapshot GetSessionSnapshot()
    {
        double activeRate;
        string currencySymbol;
        lock (_stateLock)
        {
            activeRate = GetEffectiveRateLocked();
            currencySymbol = _activeTariff.CurrencySymbol ?? "$";
        }

        double carbonIntensity = FiniteNonNegative(_settingsService.CurrentSettings.CarbonIntensityGramsPerKWh, 400.0);

        lock (_sessionLock)
        {
            double totalWh = PowerMathHelper.WattSecondsToWh(_sessionWattSeconds);
            double avgWatts = _sessionElapsed.TotalSeconds > 0 ? (_sessionWattSeconds / _sessionElapsed.TotalSeconds) : 0;
            double cost = _sessionAccumulatedCost;
            double p95 = _sessionSamples.Count > 0
                ? PowerMathHelper.CalculatePercentile(_sessionSamples.Select(s => s.TotalWatts).ToList(), 95.0)
                : 0.0;
            double carbonG = (totalWh / 1000.0) * carbonIntensity;

            return new SessionSnapshot
            {
                IsTracking = _isSessionActive,
                StartTime = _sessionStartTime,
                Elapsed = _sessionElapsed,
                AverageWatts = Math.Round(avgWatts, 1),
                PeakWatts = Math.Round(_sessionPeakWatts, 1),
                P95Watts = Math.Round(p95, 1),
                TotalEnergyWh = Math.Round(totalWh, 4),
                EstimatedCost = Math.Round(cost, 5),
                CarbonGrams = Math.Round(carbonG, 2),
                CurrencySymbol = currencySymbol,
                SampleCount = _sessionSamples.Count
            };
        }
    }

    public async Task<string> ExportSessionCsvAsync(string targetFilePath)
    {
        string? currencyCode;
        lock (_stateLock)
        {
            currencyCode = _activeTariff.CurrencyCode;
        }

        List<SessionSample> samplesCopy;
        lock (_sessionLock)
        {
            samplesCopy = new List<SessionSample>(_sessionSamples);
        }

        string? dir = Path.GetDirectoryName(targetFilePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var sb = new StringBuilder();
        string costHeader = string.IsNullOrEmpty(currencyCode) || currencyCode.Equals("USD", StringComparison.OrdinalIgnoreCase)
            ? "CostUSD"
            : $"Cost{currencyCode}";
        sb.AppendLine($"TimestampUTC,CpuWatts,GpuWatts,OtherWatts,TotalWatts,CumulativeWh,{costHeader},Confidence");
        foreach (var s in samplesCopy)
        {
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                $"{s.Timestamp:yyyy-MM-ddTHH:mm:ssZ},{s.CpuWatts:F1},{s.GpuWatts:F1},{s.OtherWatts:F1},{s.TotalWatts:F1},{s.CumulativeWh:F4},{s.Cost:F6},{s.Confidence}");
        }

        await File.WriteAllTextAsync(targetFilePath, sb.ToString()).ConfigureAwait(false);
        _logger.LogInformation("Exported {Count} session samples to CSV: {Path}", samplesCopy.Count, targetFilePath);
        return targetFilePath;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
        }

        _settingsService.SettingsChanged -= OnSettingsChanged;
        try
        {
            _initTask.GetAwaiter().GetResult();
            FlushCoreAsync().GetAwaiter().GetResult();
            long sessionId;
            lock (_stateLock)
            {
                sessionId = _currentDbSessionId;
            }
            if (sessionId > 0)
            {
                _databaseService.EndSessionAsync(sessionId).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error during PowerService disposal.");
        }
        GC.SuppressFinalize(this);
    }
}
