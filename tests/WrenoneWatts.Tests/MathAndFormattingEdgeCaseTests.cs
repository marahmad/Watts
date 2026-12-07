using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using Xunit;

namespace WrenoneWatts.Tests;

public class MathAndFormattingEdgeCaseTests
{
    [Theory]
    [InlineData(double.NaN, 85.0, 1.0, 0.0)]
    [InlineData(double.PositiveInfinity, 85.0, 1.0, 0.0)]
    [InlineData(double.NegativeInfinity, 85.0, 1.0, 0.0)]
    [InlineData(100.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity)]
    [InlineData(-50.0, 10.0, 1.0, -500.0)]
    public void CalculateWallWatts_HandlesNonFiniteAndNegativeInputsSafely(
        double dcWatts, double psuEff, double scale, double offset)
    {
        double result = PowerMathHelper.CalculateWallWatts(dcWatts, psuEff, scale, offset);
        Assert.True(double.IsFinite(result));
        Assert.True(result >= 0.0);
    }

    [Theory]
    [InlineData(double.NaN, double.NaN, "Gold", double.NaN)]
    [InlineData(double.PositiveInfinity, double.PositiveInfinity, "Titanium", 90.0)]
    [InlineData(double.NegativeInfinity, -100.0, "Bronze", -20.0)]
    [InlineData(0.0, 50.0, "White", 80.0)]
    [InlineData(5000.0, 99999.0, "Platinum", 92.0)]
    [InlineData(100.0, 650.0, "Custom", 120.0)]
    [InlineData(100.0, 650.0, null, 40.0)]
    public void EvaluatePsuEfficiencyCurvePercent_HandlesExtremeAndNonFiniteInputs(
        double dcWatts, double ratedWatts, string? tier, double manualEff)
    {
        double eff = PowerMathHelper.EvaluatePsuEfficiencyCurvePercent(dcWatts, ratedWatts, tier, manualEff);
        Assert.True(double.IsFinite(eff));
        Assert.InRange(eff, 50.0, 99.0);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void UnitConversionAndCostMethods_ReturnZeroOnNonFiniteInputs(double badValue)
    {
        Assert.Equal(0.0, PowerMathHelper.WattSecondsToWh(badValue));
        Assert.Equal(0.0, PowerMathHelper.PicowattHoursToWh(badValue));
        Assert.Equal(0.0, PowerMathHelper.WhToKWh(badValue));
        Assert.Equal(0.0, PowerMathHelper.CalculateCost(badValue, 0.20));
        Assert.Equal(0.0, PowerMathHelper.CalculateCost(1000.0, badValue));
        Assert.Equal(0.0, PowerMathHelper.IntegrateWh(badValue, 1.0));
        Assert.Equal(0.0, PowerMathHelper.IntegrateWh(100.0, badValue));
        Assert.Equal(0.0, PowerMathHelper.CalculateCarbonGramsPerHour(badValue, 400.0));
        Assert.Equal(0.0, PowerMathHelper.CalculateCarbonGramsPerHour(100.0, badValue));
    }

    [Theory]
    [InlineData(double.NaN, 100.0, 1.0, 50.0)]
    [InlineData(100.0, double.PositiveInfinity, 1.0, 50.0)]
    [InlineData(100.0, 100.0, double.NaN, 0.0)]
    [InlineData(100.0, 100.0, double.PositiveInfinity, 0.0)]
    [InlineData(100.0, 100.0, -5.0, 0.0)]
    [InlineData(-50.0, -10.0, 2.0, 0.0)]
    public void IntegrateTrapezoidalWattSeconds_GuardsNonFiniteAndNegativeIntervals(
        double w1, double w2, double dt, double expected)
    {
        double result = PowerMathHelper.IntegrateTrapezoidalWattSeconds(w1, w2, dt);
        Assert.True(double.IsFinite(result));
        Assert.Equal(expected, result, precision: 6);
    }

    [Fact]
    public void PowerModelMethods_ReturnFiniteNonNegativeOnNonFiniteInputs()
    {
        double cpuDerived = PowerMathHelper.CalculateDerivedCpuWatts(double.NaN, double.PositiveInfinity);
        Assert.True(double.IsFinite(cpuDerived) && cpuDerived >= 0.0);

        double cpuPhysics = PowerMathHelper.CalculatePhysicsCpuWatts(
            double.NaN, double.NegativeInfinity, double.PositiveInfinity,
            double.NaN, double.NaN, double.PositiveInfinity, isMobile: false);
        Assert.True(double.IsFinite(cpuPhysics) && cpuPhysics >= 0.0);

        double gpuDerived = PowerMathHelper.CalculateDerivedGpuWatts(double.PositiveInfinity, double.NaN);
        Assert.True(double.IsFinite(gpuDerived) && gpuDerived >= 0.0);

        double gpuPhysicsDiscrete = PowerMathHelper.CalculatePhysicsGpuWatts(
            double.NaN, double.NaN, isIntegrated: false, double.PositiveInfinity);
        Assert.True(double.IsFinite(gpuPhysicsDiscrete) && gpuPhysicsDiscrete >= 0.0);

        double gpuPhysicsIntegrated = PowerMathHelper.CalculatePhysicsGpuWatts(
            double.NegativeInfinity, double.PositiveInfinity, isIntegrated: true, double.NaN);
        Assert.True(double.IsFinite(gpuPhysicsIntegrated) && gpuPhysicsIntegrated >= 0.0);

        double procWatts = PowerMathHelper.AttributeProcessWatts(
            double.NaN, double.PositiveInfinity, double.NaN, double.PositiveInfinity, double.NaN);
        Assert.True(double.IsFinite(procWatts) && procWatts >= 0.0);
    }

    [Theory]
    [InlineData(double.NaN, 60.0, 200.0, 220.0, 1.0, 0.0)]
    [InlineData(50.0, double.PositiveInfinity, 200.0, 220.0, 1.0, 0.0)]
    [InlineData(50.0, 60.0, double.NegativeInfinity, 220.0, 1.0, 0.0)]
    [InlineData(50.0, 60.0, 200.0, double.NaN, 1.0, 0.0)]
    // <3W delta clamping to [-150, 250]
    [InlineData(50.0, 500.0, 51.0, 505.0, 1.0, 250.0)]
    [InlineData(500.0, 50.0, 501.0, 55.0, 1.0, -150.0)]
    [InlineData(100.0, 112.5, 102.0, 115.0, 1.0, 12.5)]
    // Scale clamped to [0.5, 2.0] and offset clamped to [-150, 250]
    [InlineData(10.0, 20.0, 20.0, 100.0, 2.0, 0.0)]
    [InlineData(100.0, 101.0, 200.0, 110.0, 0.5, 51.0)]
    public void SolveTwoPointCalibration_GuardsNonFiniteAndClampsDeltaFallback(
        double appIdle, double meterIdle, double appLoad, double meterLoad,
        double expectedScale, double expectedOffset)
    {
        var (scale, offset) = PowerMathHelper.SolveTwoPointCalibration(appIdle, meterIdle, appLoad, meterLoad);
        Assert.Equal(expectedScale, scale, precision: 4);
        Assert.Equal(expectedOffset, offset, precision: 2);
    }

    [Fact]
    public void StatisticsHelpers_HandleEmptyNullAndNonFiniteElements()
    {
        Assert.Equal(0.0, PowerMathHelper.CalculatePercentile(Array.Empty<double>(), 95.0));
        Assert.Equal(0.0, PowerMathHelper.CalculatePercentile(null!, 95.0));
        Assert.Equal(0.0, PowerMathHelper.CalculateStandardDeviation(Array.Empty<double>()));
        Assert.Equal(0.0, PowerMathHelper.CalculateStandardDeviation(new[] { 42.0 }));

        var mixed = new[] { double.NaN, 10.0, double.PositiveInfinity, 30.0, double.NegativeInfinity, 20.0 };
        Assert.Equal(20.0, PowerMathHelper.CalculatePercentile(mixed, 50.0), precision: 4);
        Assert.Equal(10.0, PowerMathHelper.CalculatePercentile(mixed, double.NaN), precision: 4);
        Assert.Equal(30.0, PowerMathHelper.CalculatePercentile(mixed, 200.0), precision: 4);

        double std = PowerMathHelper.CalculateStandardDeviation(mixed);
        Assert.True(double.IsFinite(std) && std > 0.0);

        Assert.Equal(0.0, PowerMathHelper.CalculateStandardDeviation(new[] { double.NaN, double.PositiveInfinity }));
    }

    [Fact]
    public void GuardSleepInterval_ClampsNegativeAndGuardsNonFiniteThreshold()
    {
        Assert.Equal(TimeSpan.Zero, PowerMathHelper.GuardSleepInterval(TimeSpan.FromSeconds(-12.0)));
        Assert.Equal(TimeSpan.FromSeconds(1.0), PowerMathHelper.GuardSleepInterval(TimeSpan.FromSeconds(10.0), double.NaN));
        Assert.Equal(TimeSpan.FromSeconds(1.0), PowerMathHelper.GuardSleepInterval(TimeSpan.FromSeconds(10.0), -1.0));
        Assert.Equal(TimeSpan.FromSeconds(2.5), PowerMathHelper.GuardSleepInterval(TimeSpan.FromSeconds(2.5), 5.0));
    }

    [Theory]
    [InlineData(double.NaN, "0 B/s")]
    [InlineData(double.PositiveInfinity, "0 B/s")]
    [InlineData(double.NegativeInfinity, "0 B/s")]
    [InlineData(-1024.0, "0 B/s")]
    public void FormatBytesPerSec_HandlesNonFiniteAndNegative(double val, string expected)
    {
        Assert.Equal(expected, FormatHelper.FormatBytesPerSec(val));
    }

    [Theory]
    [InlineData(double.NaN, "0.0%")]
    [InlineData(double.PositiveInfinity, "0.0%")]
    [InlineData(double.NegativeInfinity, "0.0%")]
    [InlineData(-25.0, "0.0%")]
    [InlineData(250.0, "100.0%")]
    public void FormatPercent_HandlesNonFiniteAndOutOfRange(double val, string expected)
    {
        Assert.Equal(expected, FormatHelper.FormatPercent(val));
    }

    [Theory]
    [InlineData(double.NaN, "-- GHz")]
    [InlineData(double.PositiveInfinity, "-- GHz")]
    [InlineData(double.NegativeInfinity, "-- GHz")]
    [InlineData(0.0, "-- GHz")]
    [InlineData(-3.5, "-- GHz")]
    [InlineData(4.25, "4.25 GHz")]
    public void FormatGhz_HandlesNonFiniteAndNonPositive(double val, string expected)
    {
        Assert.Equal(expected, FormatHelper.FormatGhz(val));
    }

    [Theory]
    [InlineData(null, "--°C")]
    [InlineData(double.NaN, "--°C")]
    [InlineData(double.PositiveInfinity, "--°C")]
    [InlineData(double.NegativeInfinity, "--°C")]
    [InlineData(-5.0, "-5°C")]
    public void FormatCelsius_HandlesNullAndNonFinite(double? temp, string expected)
    {
        Assert.Equal(expected, FormatHelper.FormatCelsius(temp));
    }

    [Fact]
    public void FormatBytes_And_FormatUptime_HandleBoundaries()
    {
        Assert.Equal("0 B", FormatHelper.FormatBytes(-500L));
        Assert.Equal("0 B", FormatHelper.FormatBytes(0UL, -2));
        Assert.Contains("PB", FormatHelper.FormatBytes(ulong.MaxValue, 20));
        Assert.Equal("5m 12s", FormatHelper.FormatUptime(new TimeSpan(0, 5, 12)));
    }

    [Fact]
    public void CurrencyHelper_HandlesNonFiniteAndEmptySymbols()
    {
        Assert.Equal("$0.00", CurrencyHelper.FormatCost(double.NaN, "$"));
        Assert.Equal("Rs 0.00", CurrencyHelper.FormatCost(double.PositiveInfinity, "Rs"));
        Assert.Equal("$0.00", CurrencyHelper.FormatCost(double.NegativeInfinity, "   "));
        Assert.Equal("CA$12.50", CurrencyHelper.FormatCost(12.5, "CA$"));
        Assert.Equal("$0.00/kWh", CurrencyHelper.FormatTariffRate(double.NaN, "$"));
    }

    [Fact]
    public void HardwareTdpHelper_HandlesNullEmptyAndNonFiniteInputs()
    {
        Assert.False(HardwareTdpHelper.IsMobileCpu(null));
        Assert.False(HardwareTdpHelper.IsMobileCpu("   "));
        Assert.True(HardwareTdpHelper.InferCpuTdpWatts(null, 0) > 0);
        Assert.True(HardwareTdpHelper.InferCpuMaxPowerWatts("", 0) > 0);
        Assert.True(HardwareTdpHelper.InferGpuTdpWatts(null, 0) > 0);
        Assert.False(HardwareTdpHelper.IsIntegratedGpu(null, 0));
        Assert.True(HardwareTdpHelper.IsIntegratedGpu(null, 512UL * 1024 * 1024));

        var badRig = new AppSettings
        {
            CaseFanCount = -4,
            MechanicalHddCount = -1,
            SataSsdCount = -2,
            NvmeDriveCount = -3,
            RamStickCount = -8
        };
        double periph = HardwareTdpHelper.InferPeripheralsPowerWatts(
            false, double.NaN, double.NegativeInfinity, badRig, double.PositiveInfinity);
        Assert.True(double.IsFinite(periph) && periph >= 0.0);
    }

    [Fact]
    public void SmoothingHelpers_RejectInvalidAlpha_AndGuardNonFiniteSamples()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SmoothingHelper(double.NegativeInfinity));

        var ema = new SmoothingHelper(0.4);
        Assert.Equal(0.0, ema.Smooth(double.NaN));
        Assert.Equal(50.0, ema.Smooth(50.0));
        Assert.Equal(50.0, ema.Smooth(double.PositiveInfinity));

        Assert.Equal(0.0, SmoothingHelper.CalculateEma(double.NaN, double.NaN, double.NaN));
        Assert.Equal(40.0, SmoothingHelper.CalculateEma(double.PositiveInfinity, 40.0, 0.5));
        Assert.Equal(80.0, SmoothingHelper.CalculateEma(80.0, double.NaN, 0.5));

        var kalman = new AdaptiveKalmanSmoother(double.NaN);
        Assert.InRange(kalman.Responsiveness, 0.05, 1.0);
        Assert.Equal(0.0, kalman.Filter(double.NaN));
        Assert.Equal(42.0, kalman.Filter(42.0));
        Assert.Equal(42.0, kalman.Filter(double.PositiveInfinity));
        kalman.Reset();
        Assert.Equal(0.0, kalman.CurrentEstimate);
    }

    [Theory]
    [InlineData(100.0, 100.0, 8.0, 50.0, 5.0, 0.8, 40.0)]       // 100W * 8h = 0.8 kWh * Rs50 = Rs40
    [InlineData(100.0, 100.0, 12.0, 50.0, 5.0, 1.2, 60.0)]      // 100W * 12h = 1.2 kWh * Rs50 = Rs60
    [InlineData(100.0, 100.0, 24.0, 50.0, 5.0, 2.4, 120.0)]     // 100W * 24h = 2.4 kWh * Rs50 = Rs120
    [InlineData(200.0, 200.0, 0.5, 0.20, 0.04, 0.1, 0.02)]      // 200W * 0.5h = 0.1 kWh * $0.20 = $0.02
    public void CalculateProjectedUsage_ScalesLinearlyWithDailyUsageHours(
        double instantW, double forecastW, double hours, double rate,
        double expectedHourlyCost, double expectedDailyKWh, double expectedDailyCost)
    {
        var proj = PowerMathHelper.CalculateProjectedUsage(instantW, forecastW, hours, rate);
        Assert.Equal(expectedHourlyCost, proj.HourlyCost, precision: 6);
        Assert.Equal(expectedDailyKWh, proj.DailyKWh, precision: 6);
        Assert.Equal(expectedDailyCost, proj.DailyCost, precision: 6);
        Assert.Equal(expectedDailyKWh * 30.4375, proj.MonthlyKWh, precision: 5);
        Assert.Equal(expectedDailyCost * 30.4375, proj.MonthlyCost, precision: 5);
    }

    [Fact]
    public void CalculateProjectedUsage_And_FormatHoursCompact_HandleBoundaryAndNonFiniteInputs()
    {
        var nanProj = PowerMathHelper.CalculateProjectedUsage(double.NaN, double.PositiveInfinity, double.NaN, double.NegativeInfinity);
        Assert.Equal(0.0, nanProj.HourlyCost);
        Assert.Equal(0.0, nanProj.DailyKWh);
        Assert.Equal(0.0, nanProj.DailyCost);

        // Hours clamped to [0.5, 24.0] and rounded to 0.5h step
        var lowClamp = PowerMathHelper.CalculateProjectedUsage(100.0, 100.0, 0.01, 1.0);
        Assert.Equal(0.05, lowClamp.DailyKWh, precision: 6); // 0.5h * 100W = 0.05 kWh

        var highClamp = PowerMathHelper.CalculateProjectedUsage(100.0, 100.0, 48.0, 1.0);
        Assert.Equal(2.4, highClamp.DailyKWh, precision: 6); // 24h * 100W = 2.4 kWh

        Assert.Equal("8h", PowerMathHelper.FormatHoursCompact(8.0));
        Assert.Equal("8.5h", PowerMathHelper.FormatHoursCompact(8.48));
        Assert.Equal("0.5h", PowerMathHelper.FormatHoursCompact(0.1));
        Assert.Equal("24h", PowerMathHelper.FormatHoursCompact(30.0));
        Assert.Equal("24h", PowerMathHelper.FormatHoursCompact(double.NaN));
    }
}
