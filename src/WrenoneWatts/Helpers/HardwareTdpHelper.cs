using WrenoneWatts.Models;

namespace WrenoneWatts.Helpers;

/// <summary>
/// Dynamically detects manufacturer TDP, Socket PPT / PL2 boost envelopes, PSU certification tiers,
/// and baseline peripheral specifications from hardware models and system configurations.
/// </summary>
public static class HardwareTdpHelper
{
    public static readonly IReadOnlyList<PsuRatingOption> PredefinedPsuRatings = new List<PsuRatingOption>
    {
        new() { Code = "Titanium", Name = "80 PLUS Titanium", EfficiencyPercent = 94.0, EfficiencyBadge = "94% Peak", BadgeColorHex = "#00E5FF", Description = "90% @ 10% load · 94% @ 50% load · 91% @ 100%", Subtitle = "Flagship GaN / Server Grade" },
        new() { Code = "Platinum", Name = "80 PLUS Platinum", EfficiencyPercent = 92.0, EfficiencyBadge = "92% Peak", BadgeColorHex = "#E0E7FF", Description = "90% @ 20% load · 92% @ 50% load · 89% @ 100%", Subtitle = "Enthusiast High-Efficiency" },
        new() { Code = "Gold", Name = "80 PLUS Gold", EfficiencyPercent = 90.0, EfficiencyBadge = "90% Peak", BadgeColorHex = "#FFB300", Description = "87% @ 20% load · 90% @ 50% load · 87% @ 100%", Subtitle = "Modern Gaming Standard", IsPopular = true },
        new() { Code = "Silver", Name = "80 PLUS Silver", EfficiencyPercent = 88.0, EfficiencyBadge = "88% Peak", BadgeColorHex = "#94A3B8", Description = "85% @ 20% load · 88% @ 50% load · 85% @ 100%", Subtitle = "Mid-Tier Regulated" },
        new() { Code = "Bronze", Name = "80 PLUS Bronze", EfficiencyPercent = 85.0, EfficiencyBadge = "85% Peak", BadgeColorHex = "#CD7F32", Description = "82% @ 20% load · 85% @ 50% load · 82% @ 100%", Subtitle = "Mainstream Desktop", IsPopular = true },
        new() { Code = "White", Name = "80 PLUS Standard", EfficiencyPercent = 80.0, EfficiencyBadge = "80% Flat", BadgeColorHex = "#CBD5E1", Description = "80% across 20%–100% rated load", Subtitle = "OEM / Entry ATX" },
        new() { Code = "Custom", Name = "Manual / Flat Efficiency", EfficiencyPercent = 85.0, EfficiencyBadge = "Custom %", BadgeColorHex = "#00D4AA", Description = "Uses exact manual efficiency slider value", Subtitle = "User Defined Constant" }
    };

    /// <summary>
    /// Determines whether a CPU name corresponds to a mobile/laptop SoC SKU.
    /// </summary>
    public static bool IsMobileCpu(string? processorName)
    {
        if (string.IsNullOrWhiteSpace(processorName)) return false;
        string name = processorName.ToUpperInvariant();

        if (name.Contains("SNAPDRAGON") || name.Contains("APPLE M")) return true;
        if (name.Contains("RYZEN AI")) return true;

        // Check trailing SKU suffixes like -13700H, -1335U, 7840HS, 258V, 155H
        var tokens = name.Split(new[] { ' ', '-', '(', ')', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var t in tokens)
        {
            if (t.Length >= 4 && char.IsDigit(t[0]))
            {
                if (t.EndsWith("HX") || t.EndsWith("HS") || t.EndsWith("H") ||
                    t.EndsWith("U") || t.EndsWith("P") || t.EndsWith("V") || t.EndsWith("G7"))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Dynamically infers the CPU package nominal TDP (PL1) in Watts from processor name and core count.
    /// </summary>
    public static double InferCpuTdpWatts(string? processorName, int coreCount)
    {
        if (string.IsNullOrWhiteSpace(processorName))
        {
            return coreCount >= 16 ? 125.0 : (coreCount >= 8 ? 65.0 : 45.0);
        }

        string name = processorName.ToUpperInvariant();

        // High-end Desktop / Workstation / Server HEDT
        if (name.Contains("THREADRIPPER") || name.Contains("EPYC") || name.Contains("XEON"))
        {
            return coreCount >= 32 ? 280.0 : 180.0;
        }

        // Qualcomm Snapdragon / ARM Laptop SoCs
        if (name.Contains("SNAPDRAGON") || name.Contains("X1E") || name.Contains("X1P"))
        {
            return 23.0;
        }

        // AMD Ryzen AI 300 / Mobile HX / HS / U (check mobile before generic Ryzen 9/7 desktop!)
        if (name.Contains("RYZEN AI"))
        {
            return 28.0;
        }
        if (name.Contains("RYZEN") && IsMobileCpu(name))
        {
            if (name.Contains("HX")) return 55.0;
            if (name.Contains("U ") || name.EndsWith("U")) return 15.0;
            return 45.0; // HS / H series
        }

        // AMD Ryzen 9000 / 7000 / 5000 / 3000 Desktop
        if (name.Contains("9950X") || name.Contains("7950X") || name.Contains("7900X"))
        {
            return name.Contains("X3D") ? 120.0 : 170.0;
        }
        if (name.Contains("9900X") || name.Contains("9800X3D") || name.Contains("7800X3D"))
        {
            return 120.0;
        }
        if (name.Contains("RYZEN 9"))
        {
            return name.Contains("7900 ") || name.EndsWith("7900") ? 65.0 : 170.0;
        }
        if (name.Contains("5950X") || name.Contains("5900X") || name.Contains("3900X") || name.Contains("3950X") ||
            name.Contains("5800X") || name.Contains("7700X"))
        {
            return 105.0;
        }
        if (name.Contains("9700X") || name.Contains("9600X") || name.Contains("8700G") || name.Contains("8600G") ||
            name.Contains("5700X") || name.Contains("7700") || name.Contains("7600") ||
            name.Contains("5600X") || name.Contains("5600") || name.Contains("3600") || name.Contains("5500"))
        {
            return name.Contains("7600X") ? 105.0 : 65.0;
        }
        if (name.Contains("RYZEN 7"))
        {
            return 105.0;
        }

        // Intel Core Ultra Series 1 & 2 (Arrow Lake / Lunar Lake / Meteor Lake)
        if (name.Contains("CORE ULTRA") || name.Contains("ULTRA 9") || name.Contains("ULTRA 7") || name.Contains("ULTRA 5"))
        {
            if (name.Contains("285K") || name.Contains("265K") || name.Contains("245K")) return 125.0;
            if (name.EndsWith("V") || name.Contains("258V") || name.Contains("256V") || name.Contains("288V")) return 17.0; // Lunar Lake
            if (name.EndsWith("U") || name.Contains("155U") || name.Contains("125U")) return 15.0;
            if (name.Contains("HX")) return 55.0;
            if (name.EndsWith("H") || name.Contains("185H") || name.Contains("155H") || name.Contains("125H")) return 28.0;
            return 65.0;
        }

        // Intel Core Desktop K/KF/KS Series (125W PL1 base, up to 253W PL2 boost)
        if (name.Contains("14900K") || name.Contains("13900K") || name.Contains("12900K") ||
            name.Contains("14700K") || name.Contains("13700K") || name.Contains("12700K") ||
            name.Contains("14600K") || name.Contains("13600K") || name.Contains("12600K") ||
            name.Contains("11900K") || name.Contains("10900K"))
        {
            return 125.0;
        }

        // Intel Core i9/i7/i5/i3 Desktop & Mobile
        if (name.Contains("I9-") || name.Contains("I7-") || name.Contains("I5-") || name.Contains("I3-"))
        {
            if (name.Contains("HX") || name.Contains("H ") || name.EndsWith("H")) return 45.0;
            if (name.Contains("P ") || name.EndsWith("P") || name.Contains("U ") || name.EndsWith("U")) return 15.0;
            if (name.Contains("T ") || name.EndsWith("T")) return 35.0;
            return 65.0;
        }

        // Ultra low power / Entry level (Intel N-series / Celeron / Pentium)
        if (name.Contains("N100") || name.Contains("N200") || name.Contains("N300") || name.Contains("CELERON") || name.Contains("PENTIUM"))
        {
            return 15.0;
        }

        // Fallback inferred strictly by core count
        if (coreCount >= 16) return 125.0;
        if (coreCount >= 6) return 65.0;
        if (coreCount >= 4) return 45.0;
        return 25.0;
    }

    /// <summary>
    /// Infers true silicon maximum package power envelope (AMD Socket PPT = 1.35x TDP; Intel PL2 Turbo Power)
    /// for accurate gauge scaling and turbo boost power estimation.
    /// </summary>
    public static double InferCpuMaxPowerWatts(string? processorName, int coreCount)
    {
        double pl1 = InferCpuTdpWatts(processorName, coreCount);
        if (string.IsNullOrWhiteSpace(processorName)) return Math.Round(pl1 * 1.35, 0);

        string name = processorName.ToUpperInvariant();

        // Intel K-series unlocked turbo envelopes (PL2)
        if (name.Contains("14900K") || name.Contains("13900K") || name.Contains("285K")) return 253.0;
        if (name.Contains("12900K") || name.Contains("14700K") || name.Contains("13700K") || name.Contains("265K")) return 250.0;
        if (name.Contains("14600K") || name.Contains("13600K") || name.Contains("245K")) return 181.0;
        if (name.Contains("12700K")) return 190.0;
        if (name.Contains("12600K")) return 150.0;

        // AMD AM4/AM5 official PPT limits: 65W->88W, 105W->142W, 120W->162W, 170W->230W
        if (name.Contains("RYZEN") && !IsMobileCpu(name))
        {
            return Math.Round(pl1 * 1.35, 0);
        }

        // Mobile boost PL2 is typically ~1.6x sustained TDP (e.g. 15W U -> 28W, 45W H -> 80W)
        if (IsMobileCpu(name))
        {
            return Math.Round(pl1 * 1.65, 0);
        }

        return Math.Round(pl1 * 1.4, 0);
    }

    /// <summary>
    /// Determines whether a GPU model represents an integrated SoC graphics engine vs discrete PCIe board.
    /// </summary>
    public static bool IsIntegratedGpu(string? gpuName, ulong vramBytes = 0)
    {
        if (string.IsNullOrWhiteSpace(gpuName))
        {
            return vramBytes > 0 && vramBytes <= 1024UL * 1024 * 1024;
        }

        string name = gpuName.ToUpperInvariant();
        if (name.Contains("INTEL") && (name.Contains("UHD") || name.Contains("IRIS") || name.Contains("HD GRAPHICS") || (name.Contains("ARC") && name.Contains("GRAPHICS") && !name.Contains("A7") && !name.Contains("A5") && !name.Contains("A3") && !name.Contains("B5"))))
            return true;

        if (name.Equals("AMD RADEON(TM) GRAPHICS") || name.Contains("RADEON(TM) GRAPHICS") ||
            name.Contains("RADEON 780M") || name.Contains("RADEON 760M") || name.Contains("RADEON 740M") ||
            name.Contains("RADEON 890M") || name.Contains("RADEON 880M") || name.Contains("RADEON 680M") ||
            name.Contains("VEGA") || name.Contains("BASIC DISPLAY") || name.Contains("BASIC RENDER") ||
            name.Contains("ADRENO"))
            return true;

        return false;
    }

    /// <summary>
    /// Dynamically infers the GPU board TDP (TGP) in Watts from GPU model name and VRAM capacity.
    /// </summary>
    public static double InferGpuTdpWatts(string? gpuName, ulong vramBytes)
    {
        if (string.IsNullOrWhiteSpace(gpuName))
        {
            return vramBytes <= 2UL * 1024 * 1024 * 1024 ? 25.0 : 120.0;
        }

        string name = gpuName.ToUpperInvariant();

        if (IsIntegratedGpu(name, vramBytes))
        {
            return 20.0;
        }

        bool isLaptopGpu = name.Contains("LAPTOP") || name.Contains("MOBILE") || name.Contains("MAX-Q");

        // NVIDIA RTX 50-series & 40-series & 30-series
        if (name.Contains("5090")) return isLaptopGpu ? 175.0 : 575.0;
        if (name.Contains("5080")) return isLaptopGpu ? 150.0 : 360.0;
        if (name.Contains("5070 TI")) return isLaptopGpu ? 140.0 : 300.0;
        if (name.Contains("5070")) return isLaptopGpu ? 115.0 : 250.0;
        if (name.Contains("5060 TI")) return 180.0;
        if (name.Contains("5060")) return isLaptopGpu ? 100.0 : 145.0;

        if (name.Contains("4090")) return isLaptopGpu ? 150.0 : 450.0;
        if (name.Contains("4080")) return isLaptopGpu ? 150.0 : 320.0;
        if (name.Contains("3090 TI")) return 450.0;
        if (name.Contains("3090") || name.Contains("3080 TI")) return isLaptopGpu ? 150.0 : 350.0;
        if (name.Contains("3080")) return isLaptopGpu ? 135.0 : 320.0;

        if (name.Contains("4070 TI")) return 285.0;
        if (name.Contains("4070 SUPER")) return 220.0;
        if (name.Contains("4070")) return isLaptopGpu ? 105.0 : 200.0;
        if (name.Contains("3070 TI")) return isLaptopGpu ? 125.0 : 290.0;
        if (name.Contains("3070")) return isLaptopGpu ? 115.0 : 220.0;
        if (name.Contains("4060 TI")) return 160.0;
        if (name.Contains("4060")) return isLaptopGpu ? 95.0 : 115.0;
        if (name.Contains("4050")) return 85.0;
        if (name.Contains("3060 TI")) return 200.0;
        if (name.Contains("3060")) return isLaptopGpu ? 105.0 : 170.0;
        if (name.Contains("3050")) return isLaptopGpu ? 75.0 : 130.0;
        if (name.Contains("2080 TI")) return 250.0;
        if (name.Contains("2080")) return 215.0;
        if (name.Contains("2070")) return 175.0;
        if (name.Contains("2060")) return 160.0;

        // NVIDIA GTX series
        if (name.Contains("1660 TI") || name.Contains("1660 SUPER")) return 125.0;
        if (name.Contains("1660")) return 120.0;
        if (name.Contains("1650 SUPER")) return 100.0;
        if (name.Contains("1650")) return 75.0;
        if (name.Contains("1080 TI")) return 250.0;
        if (name.Contains("1080")) return 180.0;
        if (name.Contains("1070")) return 150.0;
        if (name.Contains("1060")) return 120.0;
        if (name.Contains("1050")) return 75.0;

        // AMD Radeon Discrete (RX 9000 / 7000 / 6000 / 500)
        if (name.Contains("9070 XT")) return 304.0;
        if (name.Contains("9070")) return 220.0;
        if (name.Contains("7900 XTX")) return 355.0;
        if (name.Contains("7900 XT")) return 315.0;
        if (name.Contains("7900 GRE")) return 260.0;
        if (name.Contains("7800 XT")) return 263.0;
        if (name.Contains("7700 XT")) return 245.0;
        if (name.Contains("7600 XT")) return 190.0;
        if (name.Contains("7600")) return 165.0;
        if (name.Contains("6950 XT")) return 335.0;
        if (name.Contains("6900 XT") || name.Contains("6800 XT")) return 300.0;
        if (name.Contains("6800")) return 250.0;
        if (name.Contains("6700 XT")) return 230.0;
        if (name.Contains("6600 XT") || name.Contains("6600")) return 160.0;
        if (name.Contains("RX 580") || name.Contains("RX 590")) return 185.0;

        // Intel Arc Battlemage & Alchemist
        if (name.Contains("B580")) return 190.0;
        if (name.Contains("B570")) return 150.0;
        if (name.Contains("A770") || name.Contains("A750")) return 225.0;
        if (name.Contains("A580")) return 185.0;
        if (name.Contains("A380")) return 75.0;

        // Memory-based inference if unknown discrete model
        double vramGb = vramBytes / (1024.0 * 1024.0 * 1024.0);
        if (vramGb >= 16.0) return 250.0;
        if (vramGb >= 8.0) return 175.0;
        if (vramGb >= 6.0) return 120.0;
        if (vramGb >= 4.0) return 75.0;
        return 35.0;
    }

    /// <summary>
    /// Dynamically models peripheral/motherboard power draw based on form factor and installed RAM.
    /// </summary>
    public static double InferPeripheralsPowerWatts(bool hasBattery, double? mbPower, double? dramPower)
    {
        return InferPeripheralsPowerWatts(hasBattery, mbPower, dramPower, null, 0.0);
    }

    /// <summary>
    /// Dynamically models peripheral/motherboard power draw based on physical hardware rig configuration,
    /// motherboard VRM conversion loss, cubic fan physics, laptop display brightness, and live storage I/O.
    /// </summary>
    public static double InferPeripheralsPowerWatts(
        bool hasBattery,
        double? mbPower,
        double? dramPower,
        AppSettings? settings,
        double diskActivePercent = 0.0,
        double? fanSpeedPercent = null,
        double cpuWattsForVrm = 0.0,
        double? laptopBrightnessPercent = null)
    {
        double safeDiskPercent = double.IsFinite(diskActivePercent) ? diskActivePercent : 0.0;
        double? safeDram = (dramPower.HasValue && double.IsFinite(dramPower.Value))
            ? Math.Max(0.0, dramPower.Value)
            : null;

        if (mbPower.HasValue && double.IsFinite(mbPower.Value) && mbPower.Value > 0)
        {
            return Math.Round(mbPower.Value + (safeDram ?? 0.0), 1);
        }

        if (hasBattery)
        {
            // Laptop SoC board + panel/Wi-Fi baseline when plugged in
            double activeDriveBoost = Math.Clamp(safeDiskPercent / 100.0, 0.0, 1.0) * 2.0;
            if (settings == null && !laptopBrightnessPercent.HasValue)
            {
                return Math.Round(4.0 + activeDriveBoost, 1);
            }

            double baseBoard = (settings != null && double.IsFinite(settings.LearnedLaptopBaseOtherWatts) && settings.LearnedLaptopBaseOtherWatts >= 1.5)
                ? settings.LearnedLaptopBaseOtherWatts
                : 3.2;
            double panelWatts = laptopBrightnessPercent.HasValue
                ? PowerMathHelper.CalculateLaptopPanelWatts(laptopBrightnessPercent.Value)
                : 0.8;
            double mobileVrmLoss = (settings?.EnableVrmLossModeling == true)
                ? PowerMathHelper.CalculateCpuVrmLossWatts(cpuWattsForVrm, isMobile: true)
                : 0.0;
            return Math.Round(baseBoard + panelWatts + mobileVrmLoss + activeDriveBoost, 1);
        }

        if (settings != null)
        {
            double diskLoadRatio = Math.Clamp(safeDiskPercent / 100.0, 0.0, 1.0);
            int fanCount = Math.Max(0, settings.CaseFanCount);
            int hddCount = Math.Max(0, settings.MechanicalHddCount);
            int sataCount = Math.Max(0, settings.SataSsdCount);
            int nvmeCount = Math.Max(0, settings.NvmeDriveCount);
            int ramCount = Math.Max(0, settings.RamStickCount);

            double coolingWatts;
            if (settings.EnableDynamicFanPhysics)
            {
                double effectiveFanPct = fanSpeedPercent.HasValue && double.IsFinite(fanSpeedPercent.Value)
                    ? Math.Clamp(fanSpeedPercent.Value, 20.0, 100.0)
                    : 45.0;
                coolingWatts = PowerMathHelper.CalculateCubicCoolingWatts(fanCount, settings.HasRgbLighting, settings.HasAioWaterPump, effectiveFanPct);
            }
            else
            {
                double fanWatts = fanCount * (settings.HasRgbLighting ? 4.5 : 2.5);
                double pumpWatts = settings.HasAioWaterPump ? 6.0 : 0.0;
                double rgbStrips = settings.HasRgbLighting ? 3.0 : 0.0;
                coolingWatts = fanWatts + pumpWatts + rgbStrips;
            }

            // When diskActivePercent == 0 (static preview / idle baseline), preserve deterministic rig nominal ratings;
            // under heavy storage I/O, add active NVMe/HDD actuator burst draw.
            double hddWatts = hddCount * (5.0 + (diskLoadRatio * 2.2));
            double sataWatts = sataCount * (1.5 + (diskLoadRatio * 1.0));
            double nvmeWatts = nvmeCount * (3.0 + (diskLoadRatio * 2.8));
            double ramWatts = safeDram ?? (ramCount * 1.5);
            double baseChipset = settings.EnableVrmLossModeling ? 6.0 : 8.0; // Motherboard PCH, quiescent, USB/LAN PHYs
            double vrmLoss = settings.EnableVrmLossModeling
                ? PowerMathHelper.CalculateCpuVrmLossWatts(cpuWattsForVrm, isMobile: false)
                : 0.0;

            return Math.Round(baseChipset + vrmLoss + coolingWatts + hddWatts + sataWatts + nvmeWatts + ramWatts, 1);
        }

        double baseChipsetDef = 8.0;
        double fansAndPeripherals = 4.0;
        double ramEstimated = safeDram ?? 3.0;

        return Math.Round(baseChipsetDef + fansAndPeripherals + ramEstimated, 1);
    }
}
