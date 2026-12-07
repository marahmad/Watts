using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using Xunit;

namespace WrenoneWatts.Tests;

public class PowerAccuracyTests
{
    [Theory]
    [InlineData(100.0, 1.0, 100.0)]     // 100W for 1 hour = 100 Wh
    [InlineData(65.0, 2.0, 130.0)]      // 65W for 2 hours = 130 Wh
    [InlineData(250.0, 0.5, 125.0)]     // 250W for 30 minutes (0.5h) = 125 Wh
    [InlineData(15.5, 24.0, 372.0)]     // 15.5W idle for 24h = 372 Wh
    public void IntegrateWh_CalculatesExactEnergy(double averageWatts, double hours, double expectedWh)
    {
        double wh = PowerMathHelper.IntegrateWh(averageWatts, hours);
        Assert.Equal(expectedWh, wh, precision: 4);

        // Also test WattSecondsToWh: 1 hour = 3600 seconds
        double wattSeconds = averageWatts * (hours * 3600.0);
        double convertedWh = PowerMathHelper.WattSecondsToWh(wattSeconds);
        Assert.Equal(expectedWh, convertedWh, precision: 4);

        // Verify within 2% margin (here within 0.001%)
        double errorPct = Math.Abs(convertedWh - expectedWh) / expectedWh * 100.0;
        Assert.True(errorPct < 0.05, $"Energy error was {errorPct}%, expected < 2%");
    }

    [Theory]
    [InlineData(100.0, 0.10, 0.01)]     // 100 Wh = 0.10 kWh @ $0.10/kWh = $0.01
    [InlineData(500.0, 0.15, 0.075)]    // 500 Wh = 0.50 kWh @ $0.15/kWh = $0.075
    [InlineData(2000.0, 0.20, 0.40)]    // 2000 Wh = 2.0 kWh @ $0.20/kWh = $0.40
    [InlineData(10000.0, 0.30, 3.00)]   // 10000 Wh = 10.0 kWh @ $0.30/kWh = $3.00
    public void CalculateCost_MatchesTariffFormula(double energyWh, double ratePerKWh, double expectedCost)
    {
        double cost = PowerMathHelper.CalculateCost(energyWh, ratePerKWh);
        Assert.Equal(expectedCost, cost, precision: 5);
    }

    [Fact]
    public void CalculateWallWatts_AppliesPsuEfficiencyAndCalibration()
    {
        double dcWatts = 85.0; // 65W CPU + 15W Motherboard + 5W RAM
        double psuEfficiency = 85.0; // 85% Bronze/Gold efficiency

        // Base uncalibrated: 85 / 0.85 = 100.0W
        double baseWall = PowerMathHelper.CalculateWallWatts(dcWatts, psuEfficiency, 1.0, 0.0);
        Assert.Equal(100.0, baseWall);

        // With +15W wall meter offset (e.g. measured baseline idle draw)
        double calibratedWall = PowerMathHelper.CalculateWallWatts(dcWatts, psuEfficiency, 1.0, 15.0);
        Assert.Equal(115.0, calibratedWall);

        // With 1.05 scale multiplier (5% higher)
        double scaledWall = PowerMathHelper.CalculateWallWatts(dcWatts, psuEfficiency, 1.05, 0.0);
        Assert.Equal(105.0, scaledWall);

        // Calibration is fully reversible by setting scale = 1.0 and offset = 0.0
        double revertedWall = PowerMathHelper.CalculateWallWatts(dcWatts, psuEfficiency, 1.0, 0.0);
        Assert.Equal(baseWall, revertedWall);
    }

    [Fact]
    public void GuardSleepInterval_PreventsPhantomEnergyAccumulation()
    {
        // Under normal 1-second polling:
        var normalTick = TimeSpan.FromSeconds(1.0);
        var guardedNormal = PowerMathHelper.GuardSleepInterval(normalTick, 5.0);
        Assert.Equal(normalTick, guardedNormal);

        // After a 120-second (2 minute) sleep/suspend:
        var sleepInterval = TimeSpan.FromSeconds(120.0);
        var guardedSleep = PowerMathHelper.GuardSleepInterval(sleepInterval, 5.0);

        // Guard must truncate to 1.0s to avoid accumulating 120 seconds of wattage
        Assert.Equal(TimeSpan.FromSeconds(1.0), guardedSleep);
    }

    [Theory]
    [InlineData(0.0, 65.0, 14.3)]      // 0% load on 65W TDP: 65 * 0.22 = 14.3W
    [InlineData(50.0, 65.0, 39.7)]     // 50% load: 14.3 + 65 * 0.78 * 0.5 = 14.3 + 25.35 = 39.65 -> 39.7W
    [InlineData(100.0, 65.0, 65.0)]    // 100% load: 14.3 + 50.7 = 65.0W
    public void CalculateDerivedCpuWatts_NonAdminFallback_ScalesWithUtilization(double usage, double tdp, double expectedW)
    {
        double derivedW = PowerMathHelper.CalculateDerivedCpuWatts(usage, tdp);
        Assert.Equal(expectedW, derivedW, precision: 1);
    }

    [Theory]
    [InlineData(0.0, 120.0, 12.0)]     // 0% GPU load: 12.0W baseline
    [InlineData(50.0, 120.0, 72.0)]    // 50% GPU load: 12.0 + 60.0 = 72.0W
    [InlineData(100.0, 120.0, 132.0)]  // 100% GPU load: 12.0 + 120.0 = 132.0W
    public void CalculateDerivedGpuWatts_NonAdminFallback_ScalesWithUtilization(double usage, double tdp, double expectedW)
    {
        double derivedW = PowerMathHelper.CalculateDerivedGpuWatts(usage, tdp);
        Assert.Equal(expectedW, derivedW, precision: 1);
    }

    [Fact]
    public void TrapezoidalIntegration_AccurateForLinearPowerRamp()
    {
        // Power ramps linearly from 50W to 150W over 10 seconds.
        // True integral = Average(50, 150) * 10 = 100 * 10 = 1000 Watt-seconds.
        double wattSeconds = PowerMathHelper.IntegrateTrapezoidalWattSeconds(50.0, 150.0, 10.0);
        Assert.Equal(1000.0, wattSeconds);

        double wh = PowerMathHelper.WattSecondsToWh(wattSeconds);
        Assert.Equal(1000.0 / 3600.0, wh, precision: 6);
    }

    [Theory]
    [InlineData("AMD Ryzen 5 5600 6-Core Processor", 6, 65.0)]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", 8, 120.0)]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", 16, 170.0)]
    [InlineData("Intel(R) Core(TM) i9-14900K", 24, 125.0)]
    [InlineData("Intel(R) Core(TM) i7-13700H", 14, 45.0)]
    [InlineData("Intel(R) Core(TM) i5-1335U", 10, 15.0)]
    [InlineData("Intel N100", 4, 15.0)]
    public void InferCpuTdpWatts_AccuratelyProfilesModels(string cpuName, int cores, double expectedTdp)
    {
        double tdp = HardwareTdpHelper.InferCpuTdpWatts(cpuName, cores);
        Assert.Equal(expectedTdp, tdp);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4090", 25769803776, 450.0)]
    [InlineData("NVIDIA GeForce RTX 3080", 10737418240, 320.0)]
    [InlineData("NVIDIA GeForce GTX 1660 SUPER", 6442450944, 125.0)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", 134217728, 20.0)]
    [InlineData("AMD Radeon(TM) Graphics", 536870912, 20.0)]
    public void InferGpuTdpWatts_AccuratelyProfilesGpus(string gpuName, ulong vram, double expectedTdp)
    {
        double tdp = HardwareTdpHelper.InferGpuTdpWatts(gpuName, vram);
        Assert.Equal(expectedTdp, tdp);
    }

    [Fact]
    public void InferPeripheralsPowerWatts_DistinguishesLaptopsAndDesktops()
    {
        // Laptop baseline (tightly integrated mobile board)
        double laptopOther = HardwareTdpHelper.InferPeripheralsPowerWatts(true, null, null);
        Assert.Equal(4.0, laptopOther);

        // Desktop baseline (chipset, fans, dual-channel RAM)
        double desktopOther = HardwareTdpHelper.InferPeripheralsPowerWatts(false, null, null);
        Assert.Equal(15.0, desktopOther);

        // If real motherboard sensor exists, uses it
        double measuredOther = HardwareTdpHelper.InferPeripheralsPowerWatts(false, 18.5, 4.0);
        Assert.Equal(22.5, measuredOther);
    }

    [Fact]
    public void InferPeripheralsPowerWatts_CustomRigConfiguration()
    {
        // Custom gaming rig: 6 fans with ARGB, AIO cooler pump, 2 HDDs, 1 SATA SSD, 2 NVMe, 4 RAM sticks
        var customRig = new AppSettings
        {
            CaseFanCount = 6,
            HasRgbLighting = true, // 4.5W per fan + 3W strips
            HasAioWaterPump = true, // 6W
            MechanicalHddCount = 2, // 2 * 5W = 10W
            SataSsdCount = 1, // 1.5W
            NvmeDriveCount = 2, // 2 * 3W = 6W
            RamStickCount = 4 // 4 * 1.5W = 6W
        };
        // 8 (chipset) + 27 (fans) + 6 (pump) + 10 (hdds) + 1.5 (ssd) + 6 (nvmes) + 6 (ram) + 3 (strips) = 67.5W
        double customWatts = HardwareTdpHelper.InferPeripheralsPowerWatts(false, null, null, customRig);
        Assert.Equal(67.5, customWatts);
    }
}
