using WrenoneWatts.Models;

namespace WrenoneWatts.Helpers;

/// <summary>
/// Pure mathematical &amp; electrical engineering helper functions for power draw, non-linear PSU
/// efficiency curves, CMOS DVFS silicon power modeling, energy integration, statistical percentiles,
/// carbon intensity, and wall-meter calibration solvers.
/// </summary>
public static class PowerMathHelper
{
    private static double SanitizeFinite(double value, double fallback = 0.0) =>
        double.IsFinite(value) ? value : fallback;

    /// <summary>
    /// Calculates modeled wall power using a flat efficiency percentage:
    /// Wall Watts = (DC Hardware Watts / (PSU Efficiency % / 100)) * ScaleMultiplier + OffsetW
    /// </summary>
    public static double CalculateWallWatts(double dcWatts, double psuEfficiencyPercent, double scaleMultiplier = 1.0, double offsetW = 0.0)
    {
        dcWatts = SanitizeFinite(dcWatts, 0.0);
        psuEfficiencyPercent = SanitizeFinite(psuEfficiencyPercent, 85.0);
        scaleMultiplier = SanitizeFinite(scaleMultiplier, 1.0);
        offsetW = SanitizeFinite(offsetW, 0.0);

        double eff = Math.Clamp(psuEfficiencyPercent, 50.0, 99.0) / 100.0;
        double uncalibrated = Math.Max(0.0, dcWatts) / eff;
        return Math.Max(0.0, Math.Round((uncalibrated * scaleMultiplier) + offsetW, 1));
    }

    /// <summary>
    /// Evaluates the continuous non-linear PSU conversion efficiency (%) as a function of instantaneous
    /// DC load ratio (L = dcWatts / psuRatedWatts), calibrated to official 80 PLUS &amp; Cybenetics ETA
    /// 2%, 10%, 20%, 50%, and 100% load specification points.
    /// Captures vampire switching/PFC losses at low idle load (&lt;10%) and I^2*R conduction droop at high load.
    /// </summary>
    public static double EvaluatePsuEfficiencyCurvePercent(
        double dcWatts,
        double psuRatedWatts,
        string? psuRatingCode,
        double manualEfficiencyPercent = 85.0)
    {
        dcWatts = SanitizeFinite(dcWatts, 0.0);
        psuRatedWatts = SanitizeFinite(psuRatedWatts, 650.0);
        manualEfficiencyPercent = SanitizeFinite(manualEfficiencyPercent, 85.0);

        if (string.IsNullOrWhiteSpace(psuRatingCode) ||
            psuRatingCode.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            return Math.Clamp(manualEfficiencyPercent, 50.0, 99.0);
        }

        double rated = Math.Clamp(psuRatedWatts, 200.0, 2500.0);
        double loadRatio = Math.Clamp(Math.Max(1.0, dcWatts) / rated, 0.01, 1.15);

        // Anchor points: (e02 @ 2% ultra-idle, e10 @ 10%, e20 @ 20%, e50 @ 50% sweet-spot, e100 @ 100% full load)
        (double e02, double e10, double e20, double e50, double e100) = psuRatingCode.Trim().ToUpperInvariant() switch
        {
            "TITANIUM" => (80.5, 90.0, 92.5, 94.2, 91.0),
            "PLATINUM" => (76.0, 86.5, 90.2, 92.3, 89.2),
            "GOLD"     => (72.0, 83.5, 87.5, 90.5, 87.3),
            "SILVER"   => (68.5, 80.5, 85.2, 88.2, 85.0),
            "BRONZE"   => (65.0, 77.5, 82.3, 85.4, 82.0),
            "WHITE" or "STANDARD" => (61.0, 73.5, 80.0, 82.0, 80.0),
            _ => (manualEfficiencyPercent - 15.0, manualEfficiencyPercent - 5.0, manualEfficiencyPercent - 2.0, manualEfficiencyPercent, manualEfficiencyPercent - 2.5)
        };

        double eff;
        if (loadRatio <= 0.02)
        {
            eff = e02 * (0.85 + (0.15 * (loadRatio / 0.02)));
        }
        else if (loadRatio <= 0.10)
        {
            double t = (loadRatio - 0.02) / 0.08;
            // Smooth concave rise out of switching loss region
            eff = e02 + ((e10 - e02) * Math.Pow(t, 0.55));
        }
        else if (loadRatio <= 0.20)
        {
            double t = (loadRatio - 0.10) / 0.10;
            eff = e10 + ((e20 - e10) * Math.Pow(t, 0.80));
        }
        else if (loadRatio <= 0.50)
        {
            double t = (loadRatio - 0.20) / 0.30;
            // Smooth parabolic approach to peak at 50% load
            eff = e20 + ((e50 - e20) * (1.0 - Math.Pow(1.0 - t, 1.8)));
        }
        else
        {
            double t = Math.Min(1.3, (loadRatio - 0.50) / 0.50);
            // Quadratic I^2*R conduction droop above 50% load
            eff = e50 - ((e50 - e100) * t * t);
        }

        return Math.Round(Math.Clamp(eff, 50.0, 98.0), 1);
    }

    /// <summary>
    /// Evaluates external laptop GaN/SMPS AC power brick efficiency (%) as a function of load ratio
    /// across typical 45W–330W notebook chargers (high efficiency at low wattage compared to ATX PSUs).
    /// </summary>
    public static double EvaluateLaptopBrickEfficiencyPercent(double dcWatts, int brickRatedWatts = 90)
    {
        dcWatts = SanitizeFinite(dcWatts, 0.0);
        double rated = Math.Clamp(brickRatedWatts > 0 ? brickRatedWatts : 90, 45.0, 330.0);
        double loadRatio = Math.Clamp(Math.Max(1.0, dcWatts) / rated, 0.02, 1.15);

        // Anchor points: 2%=80.0%, 10%=86.5%, 25%=89.8%, 55%=91.5%, 100%=89.2%
        double eff;
        if (loadRatio <= 0.10)
        {
            double t = (loadRatio - 0.02) / 0.08;
            eff = 80.0 + (6.5 * Math.Pow(Math.Clamp(t, 0.0, 1.0), 0.65));
        }
        else if (loadRatio <= 0.25)
        {
            double t = (loadRatio - 0.10) / 0.15;
            eff = 86.5 + (3.3 * Math.Pow(t, 0.85));
        }
        else if (loadRatio <= 0.55)
        {
            double t = (loadRatio - 0.25) / 0.30;
            eff = 89.8 + (1.7 * (1.0 - Math.Pow(1.0 - t, 1.6)));
        }
        else
        {
            double t = Math.Min(1.3, (loadRatio - 0.55) / 0.45);
            eff = 91.5 - (2.3 * t * t);
        }

        return Math.Round(Math.Clamp(eff, 50.0, 96.0), 1);
    }

    /// <summary>
    /// Infers standard notebook AC power brick capacity (65W–300W) from peak CPU/GPU draw.
    /// </summary>
    public static int InferLaptopBrickRatedWatts(double cpuMaxWatts, double gpuMaxWatts, bool isIntegratedGpu)
    {
        double safeCpu = Math.Max(15.0, SanitizeFinite(cpuMaxWatts, 45.0));
        double safeGpu = isIntegratedGpu ? 10.0 : Math.Max(15.0, SanitizeFinite(gpuMaxWatts, 65.0));
        double peakDc = safeCpu + safeGpu + 12.0;

        if (peakDc <= 52.0) return 65;
        if (peakDc <= 82.0) return 90;
        if (peakDc <= 125.0) return 140;
        if (peakDc <= 165.0) return 180;
        if (peakDc <= 220.0) return 240;
        return 300;
    }

    /// <summary>
    /// Computes motherboard CPU voltage regulator module (VRM) buck conversion heat loss in Watts
    /// before PSU AC efficiency scaling. Silicon RAPL/SMU counters measure post-VRM core/uncore rails (~1.1V),
    /// omitting heat dissipated in 12V-to-Vcore MOSFET stages.
    /// </summary>
    public static double CalculateCpuVrmLossWatts(double cpuSiliconWatts, bool isMobile)
    {
        cpuSiliconWatts = SanitizeFinite(cpuSiliconWatts, 0.0);
        if (cpuSiliconWatts <= 0.01) return 0.0;

        double effPct;
        if (isMobile)
        {
            // Laptop PMIC / compact synchronous buck: ~91% ultra-idle, ~93.5% sweet spot, ~90.5% turbo
            if (cpuSiliconWatts < 8.0)
                effPct = 90.5 + (cpuSiliconWatts / 8.0) * 2.0;
            else if (cpuSiliconWatts <= 35.0)
                effPct = 92.5 + ((cpuSiliconWatts - 8.0) / 27.0) * 1.0;
            else
            {
                double t = Math.Clamp((cpuSiliconWatts - 35.0) / 55.0, 0.0, 1.0);
                effPct = 93.5 - (3.0 * t);
            }
        }
        else
        {
            // Desktop ATX 12V EPS multiphase VRM: ~84% light switching loss -> ~91.2% sweet spot (45-95W) -> ~88% heavy I^2R droop
            if (cpuSiliconWatts <= 12.0)
                effPct = 82.0 + (cpuSiliconWatts / 12.0) * 3.5;
            else if (cpuSiliconWatts <= 65.0)
                effPct = 85.5 + ((cpuSiliconWatts - 12.0) / 53.0) * 5.7;
            else if (cpuSiliconWatts <= 95.0)
                effPct = 91.2;
            else
            {
                double t = Math.Clamp((cpuSiliconWatts - 95.0) / 160.0, 0.0, 1.2);
                effPct = 91.2 - (3.2 * t);
            }
        }

        double lossW = cpuSiliconWatts * ((100.0 / Math.Clamp(effPct, 75.0, 97.0)) - 1.0);
        return Math.Round(Math.Max(0.0, lossW), 1);
    }

    /// <summary>
    /// Computes dynamic fan &amp; AIO pump motor wattage via the cubic fan affinity law (P ~ RPM^3)
    /// while holding addressable RGB LED strip/hub power constant.
    /// </summary>
    public static double CalculateCubicCoolingWatts(int fanCount, bool hasRgbLighting, bool hasAioPump, double fanSpeedPercent)
    {
        int safeFans = Math.Max(0, fanCount);
        double speedRatio = Math.Clamp(SanitizeFinite(fanSpeedPercent, 45.0) / 100.0, 0.20, 1.0);
        double motorWattsPerFan = 0.25 + (2.25 * speedRatio * speedRatio * speedRatio);
        double fanMotorTotal = safeFans * motorWattsPerFan;
        double rgbTotal = hasRgbLighting ? (safeFans * 2.0) + 3.0 : 0.0;
        double pumpWatts = hasAioPump
            ? 2.8 + (3.2 * Math.Pow(Math.Max(0.55, speedRatio), 2.0))
            : 0.0;
        return Math.Round(fanMotorTotal + rgbTotal + pumpWatts, 2);
    }

    /// <summary>
    /// Computes laptop display panel draw in Watts from WMI brightness percentage (0..100%).
    /// </summary>
    public static double CalculateLaptopPanelWatts(double brightnessPercent)
    {
        double ratio = Math.Clamp(SanitizeFinite(brightnessPercent, 50.0), 0.0, 100.0) / 100.0;
        return Math.Round(0.8 + (6.2 * Math.Pow(ratio, 1.35)), 1);
    }

    /// <summary>
    /// Estimates AC wall power for external desktop monitor(s) from display count, diagonal size, and refresh rate.
    /// Added after ATX PSU conversion because displays plug directly into the wall outlet.
    /// </summary>
    public static double CalculateExternalMonitorWatts(int count, int sizeInches, int refreshRateHz)
    {
        int safeCount = Math.Clamp(count, 0, 8);
        if (safeCount == 0) return 0.0;

        double safeInches = Math.Clamp(sizeInches, 13, 65);
        double safeHz = Math.Clamp(refreshRateHz, 30, 540);
        double perMonitorW = (Math.Pow(safeInches / 27.0, 1.55) * 21.0) + (Math.Max(0.0, safeHz - 60.0) * 0.045);
        return Math.Round(safeCount * perMonitorW, 1);
    }

    /// <summary>
    /// Converts Watt-seconds to Watt-hours (Wh = Ws / 3600).
    /// </summary>
    public static double WattSecondsToWh(double wattSeconds)
    {
        if (!double.IsFinite(wattSeconds)) return 0.0;
        return wattSeconds / 3600.0;
    }

    /// <summary>
    /// Converts picowatt-hours (Windows EMI RAPL hardware accumulator unit) to Watt-hours.
    /// </summary>
    public static double PicowattHoursToWh(double picowattHours)
    {
        if (!double.IsFinite(picowattHours)) return 0.0;
        return picowattHours * 1e-12;
    }

    /// <summary>
    /// Converts Watt-hours to Kilowatt-hours (kWh = Wh / 1000).
    /// </summary>
    public static double WhToKWh(double wh)
    {
        if (!double.IsFinite(wh)) return 0.0;
        return wh / 1000.0;
    }

    /// <summary>
    /// Calculates electricity cost: Cost = (Wh / 1000) * RatePerKWh.
    /// </summary>
    public static double CalculateCost(double energyWh, double ratePerKWh)
    {
        if (!double.IsFinite(energyWh) || !double.IsFinite(ratePerKWh)) return 0.0;
        return (energyWh / 1000.0) * ratePerKWh;
    }

    /// <summary>
    /// Computes realistic hourly burn rate plus daily and monthly projected energy (kWh) and cost
    /// scaled to the user's actual daily active usage hours (clamped to [0.5, 24.0]).
    /// </summary>
    public static (double HourlyCost, double DailyKWh, double DailyCost, double MonthlyKWh, double MonthlyCost) CalculateProjectedUsage(
        double instantWatts,
        double forecastWatts,
        double dailyUsageHours,
        double ratePerKWh)
    {
        double safeInstantW = Math.Max(0.0, SanitizeFinite(instantWatts, 0.0));
        double safeForecastW = Math.Max(0.0, SanitizeFinite(forecastWatts, safeInstantW));
        double safeRate = Math.Max(0.0, SanitizeFinite(ratePerKWh, 0.0));
        double safeHours = double.IsFinite(dailyUsageHours) && dailyUsageHours > 0.0
            ? Math.Clamp(Math.Round(dailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        double hourlyCost = (safeInstantW / 1000.0) * safeRate;
        double dailyKWh = (safeForecastW * safeHours) / 1000.0;
        double dailyCost = dailyKWh * safeRate;
        const double AvgDaysPerMonth = 30.4375;
        double monthlyKWh = dailyKWh * AvgDaysPerMonth;
        double monthlyCost = dailyCost * AvgDaysPerMonth;

        return (hourlyCost, dailyKWh, dailyCost, monthlyKWh, monthlyCost);
    }

    /// <summary>
    /// Formats daily usage hours compactly (e.g., "8h" or "8.5h").
    /// </summary>
    public static string FormatHoursCompact(double hours)
    {
        double clamped = double.IsFinite(hours) && hours > 0.0
            ? Math.Clamp(Math.Round(hours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;
        return Math.Abs(clamped % 1.0) < 0.01
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F0}h", clamped)
            : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1}h", clamped);
    }

    /// <summary>
    /// Determines whether the specified local hour (0..23) falls inside a Peak Time-of-Use tariff window,
    /// supporting both daytime windows (e.g., 18..22) and overnight windows (e.g., 22..6).
    /// </summary>
    public static bool IsPeakHour(int localHour, int peakStartHour, int peakEndHour)
    {
        int hour = Math.Clamp(localHour, 0, 23);
        int start = Math.Clamp(peakStartHour, 0, 23);
        int end = Math.Clamp(peakEndHour, 0, 23);

        if (start == end) return false;
        return start < end
            ? (hour >= start && hour < end)
            : (hour >= start || hour < end);
    }

    /// <summary>
    /// Counts how many hours per 24-hour day fall inside the configured Peak Time-of-Use window.
    /// </summary>
    public static int CountPeakHoursPerDay(int peakStartHour, int peakEndHour)
    {
        int start = Math.Clamp(peakStartHour, 0, 23);
        int end = Math.Clamp(peakEndHour, 0, 23);
        if (start == end) return 0;
        return start < end ? (end - start) : ((24 - start) + end);
    }

    /// <summary>
    /// Resolves the effective marginal electricity rate per kWh (including Time-of-Use peak pricing,
    /// monthly Tier 2 slab threshold, and utility taxes/surcharges) at a given local timestamp.
    /// </summary>
    public static double GetEffectiveInstantRate(AppSettings? settings, DateTime localTime, double monthToDateKWh = 0.0)
    {
        if (settings == null) return 0.0;

        double baseRate = Math.Max(0.0, SanitizeFinite(settings.ElectricityTariffRate, 0.0));
        double slabThreshold = Math.Clamp(SanitizeFinite(settings.SlabThresholdMonthlyKWh, 200.0), 10.0, 50000.0);
        double slabTier2Rate = Math.Max(0.0, SanitizeFinite(settings.SlabTier2TariffRate, baseRate));
        double mtdKWh = Math.Max(0.0, SanitizeFinite(monthToDateKWh, 0.0));

        bool inTier2 = settings.EnableTieredSlabPricing && mtdKWh >= slabThreshold;
        double activeRate = inTier2 ? slabTier2Rate : baseRate;

        if (settings.EnableTimeOfUsePricing && IsPeakHour(localTime.Hour, settings.PeakStartHour, settings.PeakEndHour))
        {
            double peakRate = Math.Max(0.0, SanitizeFinite(settings.PeakTariffRate, activeRate));
            activeRate = inTier2 ? Math.Max(slabTier2Rate, peakRate) : peakRate;
        }

        double taxPct = Math.Clamp(SanitizeFinite(settings.UtilityTaxAndSurchargePercent, 0.0), 0.0, 200.0);
        return Math.Max(0.0, activeRate * (1.0 + (taxPct / 100.0)));
    }

    /// <summary>
    /// Computes the exact fraction [0..1] of a user's active schedule that overlaps configured Peak hours.
    /// Supports an explicit ActiveStartHour (0..23) walked in 30-minute steps, an empirical SQLite historical
    /// peak share when ActiveStartHour is Auto (-1), or uniform 24h peak coverage as fallback.
    /// </summary>
    public static double CalculateUsageWindowPeakFraction(
        double dailyUsageHours,
        int activeStartHour,
        int peakStartHour,
        int peakEndHour,
        double? learnedHistoricalPeakRatio = null)
    {
        int peakHours = CountPeakHoursPerDay(peakStartHour, peakEndHour);
        if (peakHours == 0) return 0.0;

        double safeHours = double.IsFinite(dailyUsageHours) && dailyUsageHours > 0.0
            ? Math.Clamp(Math.Round(dailyUsageHours * 2.0) / 2.0, 0.5, 24.0)
            : 24.0;

        if (safeHours >= 23.99)
        {
            return peakHours / 24.0;
        }

        if (activeStartHour is >= 0 and <= 23)
        {
            int totalHalfHours = Math.Max(1, (int)Math.Round(safeHours * 2.0));
            int peakHalfHours = 0;
            for (int i = 0; i < totalHalfHours; i++)
            {
                int localHour = ((int)Math.Floor(activeStartHour + (i * 0.5))) % 24;
                if (IsPeakHour(localHour, peakStartHour, peakEndHour))
                {
                    peakHalfHours++;
                }
            }
            return (double)peakHalfHours / totalHalfHours;
        }

        if (learnedHistoricalPeakRatio.HasValue &&
            double.IsFinite(learnedHistoricalPeakRatio.Value) &&
            learnedHistoricalPeakRatio.Value >= 0.0 &&
            learnedHistoricalPeakRatio.Value <= 1.0)
        {
            return Math.Clamp(learnedHistoricalPeakRatio.Value, 0.0, 1.0);
        }

        return peakHours / 24.0;
    }

    /// <summary>
    /// Computes realistic hourly burn rate plus daily and monthly cost/kWh projections incorporating
    /// Time-of-Use Peak/Off-Peak usage-window overlap, progressive monthly kWh slabs, and utility tax multipliers.
    /// </summary>
    public static (double HourlyCost, double DailyKWh, double DailyCost, double MonthlyKWh, double MonthlyCost) CalculateProjectedUsage(
        double instantWatts,
        double forecastWatts,
        double dailyUsageHours,
        double ratePerKWh,
        AppSettings? advancedBilling,
        DateTime? localNow = null,
        double monthToDateKWh = 0.0,
        double? learnedHistoricalPeakRatio = null)
    {
        var baseProj = CalculateProjectedUsage(instantWatts, forecastWatts, dailyUsageHours, ratePerKWh);
        if (advancedBilling == null)
        {
            return baseProj;
        }

        DateTime effectiveLocal = localNow ?? DateTime.Now;
        double baseRate = Math.Max(0.0, SanitizeFinite(advancedBilling.ElectricityTariffRate, SanitizeFinite(ratePerKWh, 0.0)));
        double peakRate = Math.Max(0.0, SanitizeFinite(advancedBilling.PeakTariffRate, baseRate));
        double slabThreshold = Math.Clamp(SanitizeFinite(advancedBilling.SlabThresholdMonthlyKWh, 200.0), 10.0, 50000.0);
        double slabTier2Rate = Math.Max(0.0, SanitizeFinite(advancedBilling.SlabTier2TariffRate, baseRate));
        double mtdKWh = Math.Max(0.0, SanitizeFinite(monthToDateKWh, 0.0));
        double taxFactor = 1.0 + (Math.Clamp(SanitizeFinite(advancedBilling.UtilityTaxAndSurchargePercent, 0.0), 0.0, 200.0) / 100.0);

        double effectiveHourlyRate = GetEffectiveInstantRate(advancedBilling, effectiveLocal, mtdKWh);
        double safeInstantW = Math.Max(0.0, SanitizeFinite(instantWatts, 0.0));
        double hourlyCost = (safeInstantW / 1000.0) * effectiveHourlyRate;

        double peakFraction = advancedBilling.EnableTimeOfUsePricing
            ? CalculateUsageWindowPeakFraction(
                dailyUsageHours,
                advancedBilling.ActiveUsageStartHour,
                advancedBilling.PeakStartHour,
                advancedBilling.PeakEndHour,
                learnedHistoricalPeakRatio)
            : 0.0;

        bool inTier2 = advancedBilling.EnableTieredSlabPricing && mtdKWh >= slabThreshold;
        double dailyBaseRate = inTier2 ? slabTier2Rate : baseRate;
        double dailyPreTaxRate = ((1.0 - peakFraction) * dailyBaseRate)
            + (peakFraction * (inTier2 ? Math.Max(slabTier2Rate, peakRate) : peakRate));
        double dailyCost = baseProj.DailyKWh * dailyPreTaxRate * taxFactor;

        double monthlyPreTaxCost;
        if (advancedBilling.EnableTieredSlabPricing)
        {
            double tier1KWh = Math.Min(baseProj.MonthlyKWh, slabThreshold);
            double tier2KWh = Math.Max(0.0, baseProj.MonthlyKWh - slabThreshold);
            double tier1AvgRate = ((1.0 - peakFraction) * baseRate) + (peakFraction * peakRate);
            double tier2AvgRate = ((1.0 - peakFraction) * slabTier2Rate) + (peakFraction * Math.Max(slabTier2Rate, peakRate));
            monthlyPreTaxCost = (tier1KWh * tier1AvgRate) + (tier2KWh * tier2AvgRate);
        }
        else
        {
            double monthlyAvgRate = ((1.0 - peakFraction) * baseRate) + (peakFraction * peakRate);
            monthlyPreTaxCost = baseProj.MonthlyKWh * monthlyAvgRate;
        }

        double monthlyCost = monthlyPreTaxCost * taxFactor;
        return (hourlyCost, baseProj.DailyKWh, dailyCost, baseProj.MonthlyKWh, monthlyCost);
    }

    /// <summary>
    /// Computes carbon emission rate in grams of CO2e per hour given wall watts and grid carbon intensity (gCO2e/kWh).
    /// </summary>
    public static double CalculateCarbonGramsPerHour(double wallWatts, double carbonIntensityGramsPerKWh = 400.0)
    {
        wallWatts = SanitizeFinite(wallWatts, 0.0);
        carbonIntensityGramsPerKWh = SanitizeFinite(carbonIntensityGramsPerKWh, 0.0);
        return Math.Round((Math.Max(0.0, wallWatts) / 1000.0) * Math.Max(0.0, carbonIntensityGramsPerKWh), 1);
    }

    /// <summary>
    /// Computes energy from constant or average wattage over a time span in hours: Wh = Watts * Hours.
    /// </summary>
    public static double IntegrateWh(double averageWatts, double hours)
    {
        if (!double.IsFinite(averageWatts) || !double.IsFinite(hours)) return 0.0;
        return averageWatts * hours;
    }

    /// <summary>
    /// Trapezoidal numerical integration for two adjacent power samples.
    /// Returns accumulated watt-seconds over the interval: Avg(w1, w2) * dt.
    /// </summary>
    public static double IntegrateTrapezoidalWattSeconds(double wattsStart, double wattsEnd, double intervalSeconds)
    {
        if (!double.IsFinite(intervalSeconds) || intervalSeconds <= 0) return 0.0;
        wattsStart = SanitizeFinite(wattsStart, 0.0);
        wattsEnd = SanitizeFinite(wattsEnd, 0.0);
        return ((Math.Max(0.0, wattsStart) + Math.Max(0.0, wattsEnd)) / 2.0) * intervalSeconds;
    }

    /// <summary>
    /// Non-admin linear baseline fallback estimation for CPU package power (kept deterministic for unit test compatibility).
    /// </summary>
    public static double CalculateDerivedCpuWatts(double cpuUsagePercent, double baseTdp = 65.0)
    {
        cpuUsagePercent = SanitizeFinite(cpuUsagePercent, 0.0);
        baseTdp = double.IsFinite(baseTdp) ? Math.Max(0.0, baseTdp) : 65.0;
        double usage = Math.Clamp(cpuUsagePercent, 0.0, 100.0);
        return Math.Round((baseTdp * 0.22) + (baseTdp * 0.78 * (usage / 100.0)), 1);
    }

    /// <summary>
    /// Physics-informed CMOS DVFS + sub-threshold thermal leakage CPU power model:
    /// Accounts for C-state idle package floor, super-linear voltage-frequency scaling (P ~ C * V^2 * f),
    /// Turbo Boost ratio (currentClock / baseClock) up to Socket PPT / PL2, and thermal leakage above 65°C.
    /// </summary>
    public static double CalculatePhysicsCpuWatts(
        double cpuUsagePercent,
        double nominalTdpWatts,
        double maxBoostPowerWatts = 0.0,
        double currentClockGhz = 0.0,
        double baseClockGhz = 0.0,
        double? temperatureCelsius = null,
        bool isMobile = false)
    {
        cpuUsagePercent = SanitizeFinite(cpuUsagePercent, 0.0);
        nominalTdpWatts = double.IsFinite(nominalTdpWatts) ? Math.Max(0.0, nominalTdpWatts) : 65.0;
        maxBoostPowerWatts = SanitizeFinite(maxBoostPowerWatts, 0.0);
        currentClockGhz = SanitizeFinite(currentClockGhz, 0.0);
        baseClockGhz = SanitizeFinite(baseClockGhz, 0.0);

        double u = Math.Clamp(cpuUsagePercent, 0.0, 100.0) / 100.0;
        double maxEnvelope = maxBoostPowerWatts > nominalTdpWatts ? maxBoostPowerWatts : nominalTdpWatts * 1.35;

        // C-state idle package power (SoC/IOD/Uncore quiescent draw)
        double idleRatio = isMobile ? 0.09 : 0.18;
        double idleWatts = Math.Clamp(nominalTdpWatts * idleRatio, isMobile ? 1.2 : 8.0, 28.0);

        // DVFS boost multiplier when clock exceeds nominal base clock under active load
        double boostFactor = 1.0;
        if (currentClockGhz > 0.1 && baseClockGhz > 0.1 && u > 0.05)
        {
            double clockRatio = Math.Clamp(currentClockGhz / baseClockGhz, 0.5, 1.65);
            // Dynamic CMOS power scales supra-linearly with boost frequency due to Vcore stepping
            boostFactor = clockRatio > 1.0
                ? 1.0 + ((clockRatio - 1.0) * 0.65 * Math.Pow(u, 0.5))
                : 0.75 + (0.25 * clockRatio);
        }

        // Super-linear utilization curve (exponent ~1.35 captures multi-core V/F curve)
        double activeSpan = Math.Max(5.0, nominalTdpWatts - idleWatts);
        double dynamicWatts = activeSpan * Math.Pow(u, 1.35) * boostFactor;

        // Sub-threshold silicon leakage rises ~0.25% per °C above 65°C
        double thermalFactor = 1.0;
        if (temperatureCelsius.HasValue && double.IsFinite(temperatureCelsius.Value) && temperatureCelsius.Value > 65.0)
        {
            thermalFactor = 1.0 + Math.Min(0.12, (temperatureCelsius.Value - 65.0) * 0.0025);
        }

        double total = (idleWatts + dynamicWatts) * thermalFactor;
        double minWatts = idleWatts * 0.75;
        double upperWatts = Math.Max(minWatts, maxEnvelope);
        return Math.Round(Math.Clamp(total, minWatts, upperWatts), 1);
    }

    /// <summary>
    /// Non-admin linear baseline fallback estimation for GPU board power (kept deterministic for unit test compatibility).
    /// </summary>
    public static double CalculateDerivedGpuWatts(double gpuUsagePercent, double baseTdp = 120.0)
    {
        gpuUsagePercent = SanitizeFinite(gpuUsagePercent, 0.0);
        baseTdp = double.IsFinite(baseTdp) ? Math.Max(0.0, baseTdp) : 120.0;
        double usage = Math.Clamp(gpuUsagePercent, 0.0, 100.0);
        return Math.Round(12.0 + (baseTdp * (usage / 100.0)), 1);
    }

    /// <summary>
    /// Physics-informed GPU board power model distinguishing integrated SoC GPUs (~0.8W idle) from
    /// discrete PCIe GPUs (~7% TGP PCIe/VRAM idle floor) and respecting true board TGP ceilings.
    /// </summary>
    public static double CalculatePhysicsGpuWatts(
        double gpuUsagePercent,
        double boardTdpWatts,
        bool isIntegrated = false,
        double? temperatureCelsius = null)
    {
        gpuUsagePercent = SanitizeFinite(gpuUsagePercent, 0.0);
        boardTdpWatts = double.IsFinite(boardTdpWatts) ? Math.Max(0.0, boardTdpWatts) : (isIntegrated ? 20.0 : 120.0);

        double u = Math.Clamp(gpuUsagePercent, 0.0, 100.0) / 100.0;

        if (isIntegrated)
        {
            double igpuIdle = 0.8;
            double igpuSpan = Math.Max(4.0, boardTdpWatts - igpuIdle);
            return Math.Round(igpuIdle + (igpuSpan * Math.Pow(u, 1.25)), 1);
        }

        double idleFloor = Math.Clamp(boardTdpWatts * 0.075, 6.5, 24.0);
        double activeSpan = Math.Max(10.0, boardTdpWatts - idleFloor);
        double thermalFactor = (temperatureCelsius.HasValue && double.IsFinite(temperatureCelsius.Value) && temperatureCelsius.Value > 70.0)
            ? 1.0 + Math.Min(0.06, (temperatureCelsius.Value - 70.0) * 0.002)
            : 1.0;

        double total = (idleFloor + (activeSpan * Math.Pow(u, 1.20))) * thermalFactor;
        double upperWatts = Math.Max(idleFloor, boardTdpWatts * 1.05);
        return Math.Round(Math.Clamp(total, idleFloor, upperWatts), 1);
    }

    /// <summary>
    /// Exact 2-Point Wall-Meter Calibration Solver:
    /// Given uncalibrated modeled wall watts at Idle &amp; Load (x1, x2) and true external wall-meter
    /// readings at Idle &amp; Load (y1, y2), solves y = Scale * x + Offset.
    /// </summary>
    public static (double ScaleMultiplier, double OffsetW) SolveTwoPointCalibration(
        double appIdleWatts,
        double meterIdleWatts,
        double appLoadWatts,
        double meterLoadWatts)
    {
        if (!double.IsFinite(appIdleWatts) || !double.IsFinite(meterIdleWatts) ||
            !double.IsFinite(appLoadWatts) || !double.IsFinite(meterLoadWatts))
        {
            return (1.0, 0.0);
        }

        double dx = appLoadWatts - appIdleWatts;
        if (Math.Abs(dx) < 3.0)
        {
            // Insufficient load separation: solve as pure offset at scale = 1.0
            return (1.0, Math.Round(Math.Clamp(meterIdleWatts - appIdleWatts, -150.0, 250.0), 2));
        }

        double rawScale = (meterLoadWatts - meterIdleWatts) / dx;
        double clampedScale = Math.Clamp(rawScale, 0.50, 2.00);
        double offset = meterIdleWatts - (clampedScale * appIdleWatts);
        return (Math.Round(clampedScale, 4), Math.Round(Math.Clamp(offset, -150.0, 250.0), 2));
    }

    /// <summary>
    /// Computes the exact P-th percentile (0..100) of a sample collection using linear interpolation.
    /// </summary>
    public static double CalculatePercentile(IReadOnlyList<double> values, double percentile)
    {
        if (values == null || values.Count == 0) return 0.0;
        var sorted = values.Where(double.IsFinite).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return 0.0;
        if (sorted.Length == 1) return sorted[0];

        percentile = SanitizeFinite(percentile, 0.0);
        double p = Math.Clamp(percentile, 0.0, 100.0) / 100.0;
        double pos = p * (sorted.Length - 1);
        int lower = (int)Math.Floor(pos);
        int upper = (int)Math.Ceiling(pos);
        if (lower == upper) return sorted[lower];
        double weight = pos - lower;
        return sorted[lower] + (weight * (sorted[upper] - sorted[lower]));
    }

    /// <summary>
    /// Computes population standard deviation (volatility in Watts) of power samples.
    /// </summary>
    public static double CalculateStandardDeviation(IReadOnlyList<double> values)
    {
        if (values == null || values.Count < 2) return 0.0;
        var finite = values.Where(double.IsFinite).ToArray();
        if (finite.Length < 2) return 0.0;

        double mean = finite.Average();
        double sumSq = 0.0;
        for (int i = 0; i < finite.Length; i++)
        {
            double diff = finite[i] - mean;
            sumSq += diff * diff;
        }
        return Math.Sqrt(sumSq / finite.Length);
    }

    /// <summary>
    /// Extracts the owning numeric Windows PID from a PDH GPU Engine / Adapter Memory instance name
    /// (e.g., "pid_12345_luid_0x..._engtype_3D").
    /// </summary>
    public static bool TryParsePidFromGpuCounterInstance(string? instanceName, out int pid)
    {
        pid = 0;
        if (string.IsNullOrEmpty(instanceName)) return false;

        int idx = instanceName.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;

        int start = idx + 4;
        int end = start;
        while (end < instanceName.Length && char.IsDigit(instanceName[end]))
        {
            end++;
        }

        if (end <= start) return false;
        return int.TryParse(instanceName.AsSpan(start, end - start), out pid) && pid > 0;
    }

    /// <summary>
    /// Attributes dynamic active system power (Watts) to an individual process based on its proportional
    /// share of CPU compute cycles, disk storage I/O bandwidth, and hardware GPU engine utilization.
    /// </summary>
    public static double AttributeProcessWatts(
        double processCpuPercent,
        double totalProcessCpuSum,
        double activeCpuPowerWatts,
        double processDiskBytesPerSec = 0.0,
        double totalDiskBytesPerSec = 0.0,
        double processGpuScore = 0.0,
        double totalProcessGpuScore = 0.0,
        double activeGpuPowerWatts = 0.0)
    {
        processCpuPercent = SanitizeFinite(processCpuPercent, 0.0);
        totalProcessCpuSum = SanitizeFinite(totalProcessCpuSum, 0.0);
        activeCpuPowerWatts = SanitizeFinite(activeCpuPowerWatts, 0.0);
        processDiskBytesPerSec = SanitizeFinite(processDiskBytesPerSec, 0.0);
        totalDiskBytesPerSec = SanitizeFinite(totalDiskBytesPerSec, 0.0);
        processGpuScore = SanitizeFinite(processGpuScore, 0.0);
        totalProcessGpuScore = SanitizeFinite(totalProcessGpuScore, 0.0);
        activeGpuPowerWatts = SanitizeFinite(activeGpuPowerWatts, 0.0);

        double watts = 0.0;
        if (processCpuPercent > 0.01 && totalProcessCpuSum > 0.01)
        {
            double share = Math.Clamp(processCpuPercent / Math.Max(processCpuPercent, totalProcessCpuSum), 0.0, 1.0);
            watts += share * Math.Max(0.0, activeCpuPowerWatts);
        }

        if (processDiskBytesPerSec > 1024.0 && totalDiskBytesPerSec > 1024.0)
        {
            double ioShare = Math.Clamp(processDiskBytesPerSec / Math.Max(processDiskBytesPerSec, totalDiskBytesPerSec), 0.0, 1.0);
            watts += ioShare * 3.5; // Active storage controller/NAND burst attribution
        }

        if (processGpuScore > 0.05 && totalProcessGpuScore > 0.05 && activeGpuPowerWatts > 0.01)
        {
            double gpuShare = Math.Clamp(processGpuScore / Math.Max(processGpuScore, totalProcessGpuScore), 0.0, 1.0);
            watts += gpuShare * Math.Max(0.0, activeGpuPowerWatts);
        }

        return Math.Round(watts, 2);
    }

    /// <summary>
    /// Detects sleep/hibernate transitions and guards against counting sleep duration as active power consumption.
    /// </summary>
    public static TimeSpan GuardSleepInterval(TimeSpan elapsedSinceLastTick, double thresholdSeconds = 5.0)
    {
        if (elapsedSinceLastTick < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (!double.IsFinite(thresholdSeconds) || thresholdSeconds <= 0.0)
        {
            thresholdSeconds = 5.0;
        }

        if (elapsedSinceLastTick.TotalSeconds > thresholdSeconds)
        {
            return TimeSpan.FromSeconds(1.0);
        }
        return elapsedSinceLastTick;
    }
}
