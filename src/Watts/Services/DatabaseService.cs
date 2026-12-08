using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Watts.Helpers;
using Watts.Models;
using Watts.Services.Interfaces;

namespace Watts.Services;

public class DatabaseService : IDatabaseService
{
    private readonly string _connectionString;
    private readonly ILogger<DatabaseService> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _isInitialized;

    [ActivatorUtilitiesConstructor]
    public DatabaseService(ILogger<DatabaseService> logger)
        : this(logger, GetDefaultDbPath())
    {
    }

    public DatabaseService(ILogger<DatabaseService> logger, string dbPath)
    {
        _logger = logger;
        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        _connectionString = $"Data Source={dbPath};Pooling=True";
    }

    private static string GetDefaultDbPath() =>
        AppDataPaths.GetDatabaseFilePath();

    private async Task<SqliteConnection> OpenConnectionAsync()
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await connection.ExecuteAsync("PRAGMA busy_timeout=5000;").ConfigureAwait(false);
        return connection;
    }

    public Task InitializeAsync() => EnsureInitializedAsync();

    public async Task EnsureInitializedAsync()
    {
        if (_isInitialized) return;

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isInitialized) return;

            using var connection = await OpenConnectionAsync().ConfigureAwait(false);

            // Enable Write-Ahead Logging (WAL) for lock-free concurrent UI reads & background writes
            await connection.ExecuteAsync("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;").ConfigureAwait(false);

            var initSql = @"
                CREATE TABLE IF NOT EXISTS EnergySessions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    StartTime DATETIME NOT NULL,
                    EndTime DATETIME,
                    TotalWattSeconds REAL NOT NULL DEFAULT 0,
                    CostTariffId INTEGER
                );

                CREATE TABLE IF NOT EXISTS EnergyHistory (
                    Timestamp DATETIME PRIMARY KEY,
                    Resolution TEXT NOT NULL,
                    EnergyConsumedWh REAL NOT NULL DEFAULT 0,
                    CpuEnergyWh REAL NOT NULL DEFAULT 0,
                    GpuEnergyWh REAL NOT NULL DEFAULT 0,
                    OtherEnergyWh REAL NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS Tariffs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    RatePerKWh REAL NOT NULL DEFAULT 0,
                    CurrencyCode TEXT NOT NULL DEFAULT 'USD',
                    CurrencySymbol TEXT NOT NULL DEFAULT '$',
                    IsActive INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS Calibration (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Component TEXT NOT NULL UNIQUE,
                    OffsetW REAL NOT NULL DEFAULT 0,
                    ScaleMultiplier REAL NOT NULL DEFAULT 1.0
                );

                CREATE TABLE IF NOT EXISTS AppEnergyHistory (
                    BucketUtc DATETIME NOT NULL,
                    AppName TEXT NOT NULL,
                    EnergyConsumedWh REAL NOT NULL DEFAULT 0,
                    PeakWatts REAL NOT NULL DEFAULT 0,
                    PRIMARY KEY (BucketUtc, AppName)
                );
            ";

            await connection.ExecuteAsync(initSql).ConfigureAwait(false);

            await connection.ExecuteAsync(@"
                INSERT INTO AppEnergyHistory (BucketUtc, AppName, EnergyConsumedWh, PeakWatts)
                SELECT BucketUtc, 'Watts', SUM(EnergyConsumedWh), MAX(PeakWatts)
                FROM AppEnergyHistory
                WHERE AppName IN ('WrenoneWatts', 'PulseMonitor')
                GROUP BY BucketUtc
                ON CONFLICT(BucketUtc, AppName) DO UPDATE SET
                    EnergyConsumedWh = AppEnergyHistory.EnergyConsumedWh + excluded.EnergyConsumedWh,
                    PeakWatts = MAX(AppEnergyHistory.PeakWatts, excluded.PeakWatts);
                DELETE FROM AppEnergyHistory WHERE AppName IN ('WrenoneWatts', 'PulseMonitor');
            ").ConfigureAwait(false);

            try { await connection.ExecuteAsync("ALTER TABLE Tariffs ADD COLUMN CurrencyCode TEXT DEFAULT 'USD';").ConfigureAwait(false); } catch { }
            try { await connection.ExecuteAsync("ALTER TABLE Tariffs ADD COLUMN CurrencySymbol TEXT DEFAULT '$';").ConfigureAwait(false); } catch { }

            var count = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Tariffs").ConfigureAwait(false);
            if (count == 0)
            {
                await connection.ExecuteAsync("INSERT INTO Tariffs (Name, RatePerKWh, CurrencyCode, CurrencySymbol, IsActive) VALUES ('Default (Average)', 0.15, 'USD', '$', 1)").ConfigureAwait(false);
            }

            _isInitialized = true;
            _logger.LogInformation("Database initialized successfully (WAL mode enabled).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize database.");
            throw;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<long> StartSessionAsync(long? tariffId = null)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var sql = "INSERT INTO EnergySessions (StartTime, CostTariffId) VALUES (@StartTime, @CostTariffId); SELECT last_insert_rowid();";
        return await connection.ExecuteScalarAsync<long>(sql, new { StartTime = DateTime.UtcNow, CostTariffId = tariffId }).ConfigureAwait(false);
    }

    public async Task EndSessionAsync(long sessionId)
    {
        if (sessionId <= 0) return;
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var sql = "UPDATE EnergySessions SET EndTime = @EndTime WHERE Id = @Id";
        await connection.ExecuteAsync(sql, new { EndTime = DateTime.UtcNow, Id = sessionId }).ConfigureAwait(false);
    }

    public async Task AccumulateSessionEnergyAsync(long sessionId, double wattSeconds)
    {
        if (sessionId <= 0 || !double.IsFinite(wattSeconds) || wattSeconds <= 0) return;
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var sql = "UPDATE EnergySessions SET TotalWattSeconds = TotalWattSeconds + @WattSeconds WHERE Id = @Id";
        await connection.ExecuteAsync(sql, new { WattSeconds = wattSeconds, Id = sessionId }).ConfigureAwait(false);
    }

    public async Task LogHistoryAsync(EnergyHistory history)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var sql = @"
            INSERT INTO EnergyHistory (Timestamp, Resolution, EnergyConsumedWh, CpuEnergyWh, GpuEnergyWh, OtherEnergyWh)
            VALUES (@Timestamp, @Resolution, @EnergyConsumedWh, @CpuEnergyWh, @GpuEnergyWh, @OtherEnergyWh)
            ON CONFLICT(Timestamp) DO UPDATE SET
                EnergyConsumedWh = EnergyConsumedWh + excluded.EnergyConsumedWh,
                CpuEnergyWh = CpuEnergyWh + excluded.CpuEnergyWh,
                GpuEnergyWh = GpuEnergyWh + excluded.GpuEnergyWh,
                OtherEnergyWh = OtherEnergyWh + excluded.OtherEnergyWh;
        ";
        await connection.ExecuteAsync(sql, history).ConfigureAwait(false);
    }

    public async Task<IEnumerable<EnergyHistory>> GetHistoryAsync(TimeSpan period, string resolution)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var cutoff = DateTime.UtcNow.Subtract(period);
        var sql = "SELECT * FROM EnergyHistory WHERE Timestamp >= @Cutoff AND Resolution = @Resolution ORDER BY Timestamp ASC";
        return await connection.QueryAsync<EnergyHistory>(sql, new { Cutoff = cutoff, Resolution = resolution }).ConfigureAwait(false);
    }

    public async Task<IEnumerable<Tariff>> GetTariffsAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        return await connection.QueryAsync<Tariff>("SELECT * FROM Tariffs ORDER BY Id DESC").ConfigureAwait(false);
    }

    public async Task AddTariffAsync(Tariff tariff)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        using var tx = connection.BeginTransaction();

        // Check if an identical tariff already exists to avoid duplicate rows on repeated saves
        var existing = await connection.QueryFirstOrDefaultAsync<Tariff>(
            @"SELECT * FROM Tariffs
              WHERE Name = @Name
                AND ABS(RatePerKWh - @RatePerKWh) < 1e-9
                AND UPPER(CurrencyCode) = UPPER(@CurrencyCode)
                AND CurrencySymbol = @CurrencySymbol
              ORDER BY Id DESC LIMIT 1",
            tariff,
            transaction: tx).ConfigureAwait(false);

        if (existing != null)
        {
            tariff.Id = existing.Id;
            if (tariff.IsActive)
            {
                await connection.ExecuteAsync("UPDATE Tariffs SET IsActive = 0 WHERE Id != @Id", new { tariff.Id }, transaction: tx).ConfigureAwait(false);
            }
            await connection.ExecuteAsync("UPDATE Tariffs SET IsActive = @IsActive WHERE Id = @Id", new { tariff.IsActive, tariff.Id }, transaction: tx).ConfigureAwait(false);
            tx.Commit();
            return;
        }

        if (tariff.IsActive)
        {
            await connection.ExecuteAsync("UPDATE Tariffs SET IsActive = 0", transaction: tx).ConfigureAwait(false);
        }
        var sql = "INSERT INTO Tariffs (Name, RatePerKWh, CurrencyCode, CurrencySymbol, IsActive) VALUES (@Name, @RatePerKWh, @CurrencyCode, @CurrencySymbol, @IsActive); SELECT last_insert_rowid();";
        tariff.Id = await connection.ExecuteScalarAsync<long>(sql, tariff, transaction: tx).ConfigureAwait(false);
        tx.Commit();
    }

    public async Task UpdateTariffAsync(Tariff tariff)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        using var tx = connection.BeginTransaction();

        if (tariff.Id <= 0)
        {
            var activeId = await connection.ExecuteScalarAsync<long?>(
                "SELECT Id FROM Tariffs WHERE IsActive = 1 ORDER BY Id DESC LIMIT 1",
                transaction: tx).ConfigureAwait(false);
            if (activeId.HasValue && activeId.Value > 0)
            {
                tariff.Id = activeId.Value;
            }
            else
            {
                if (tariff.IsActive)
                {
                    await connection.ExecuteAsync("UPDATE Tariffs SET IsActive = 0", transaction: tx).ConfigureAwait(false);
                }
                var insertSql = "INSERT INTO Tariffs (Name, RatePerKWh, CurrencyCode, CurrencySymbol, IsActive) VALUES (@Name, @RatePerKWh, @CurrencyCode, @CurrencySymbol, @IsActive); SELECT last_insert_rowid();";
                tariff.Id = await connection.ExecuteScalarAsync<long>(insertSql, tariff, transaction: tx).ConfigureAwait(false);
                tx.Commit();
                return;
            }
        }

        if (tariff.IsActive)
        {
            await connection.ExecuteAsync("UPDATE Tariffs SET IsActive = 0 WHERE Id != @Id", new { tariff.Id }, transaction: tx).ConfigureAwait(false);
        }
        var sql = "UPDATE Tariffs SET Name = @Name, RatePerKWh = @RatePerKWh, CurrencyCode = @CurrencyCode, CurrencySymbol = @CurrencySymbol, IsActive = @IsActive WHERE Id = @Id";
        int affected = await connection.ExecuteAsync(sql, tariff, transaction: tx).ConfigureAwait(false);
        if (affected == 0)
        {
            var insertSql = "INSERT INTO Tariffs (Name, RatePerKWh, CurrencyCode, CurrencySymbol, IsActive) VALUES (@Name, @RatePerKWh, @CurrencyCode, @CurrencySymbol, @IsActive); SELECT last_insert_rowid();";
            tariff.Id = await connection.ExecuteScalarAsync<long>(insertSql, tariff, transaction: tx).ConfigureAwait(false);
        }
        tx.Commit();
    }

    public async Task<Calibration?> GetCalibrationAsync(string component)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        return await connection.QuerySingleOrDefaultAsync<Calibration>("SELECT * FROM Calibration WHERE Component = @Component", new { Component = component }).ConfigureAwait(false);
    }

    public async Task SaveCalibrationAsync(Calibration calibration)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        var sql = @"
            INSERT INTO Calibration (Component, OffsetW, ScaleMultiplier)
            VALUES (@Component, @OffsetW, @ScaleMultiplier)
            ON CONFLICT(Component) DO UPDATE SET
                OffsetW = excluded.OffsetW,
                ScaleMultiplier = excluded.ScaleMultiplier;
        ";
        await connection.ExecuteAsync(sql, calibration).ConfigureAwait(false);
    }

    public async Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh)
    {
        try
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            using var connection = await OpenConnectionAsync().ConfigureAwait(false);

            double safeRate = double.IsFinite(activeRatePerKWh) && activeRatePerKWh >= 0 ? activeRatePerKWh : 0.0;

            // Use user's local midnight and local 1st-of-month converted to UTC so daily/monthly
            // energy counters align with local utility billing cycles rather than UTC midnight.
            var localNow = DateTime.Now;
            var localTodayStartUtc = new DateTime(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var localMonthStartUtc = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Local).ToUniversalTime();

            double todayWh = await connection.ExecuteScalarAsync<double>(
                "SELECT IFNULL(SUM(EnergyConsumedWh), 0) FROM EnergyHistory WHERE Timestamp >= @TodayStart",
                new { TodayStart = localTodayStartUtc }).ConfigureAwait(false);

            double monthWh = await connection.ExecuteScalarAsync<double>(
                "SELECT IFNULL(SUM(EnergyConsumedWh), 0) FROM EnergyHistory WHERE Timestamp >= @MonthStart",
                new { MonthStart = localMonthStartUtc }).ConfigureAwait(false);

            double lifetimeWh = await connection.ExecuteScalarAsync<double>(
                "SELECT IFNULL(SUM(EnergyConsumedWh), 0) FROM EnergyHistory").ConfigureAwait(false);

            double sessionWh = await connection.ExecuteScalarAsync<double>(
                "SELECT IFNULL(SUM(TotalWattSeconds), 0) / 3600.0 FROM EnergySessions").ConfigureAwait(false);

            lifetimeWh = Math.Max(lifetimeWh, sessionWh);

            return new EnergyTotals
            {
                TodayKWh = Math.Round(todayWh / 1000.0, 4),
                TodayCost = Math.Round((todayWh / 1000.0) * safeRate, 4),
                MonthKWh = Math.Round(monthWh / 1000.0, 3),
                MonthCost = Math.Round((monthWh / 1000.0) * safeRate, 2),
                LifetimeKWh = Math.Round(lifetimeWh / 1000.0, 3),
                LifetimeCost = Math.Round((lifetimeWh / 1000.0) * safeRate, 2)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to calculate energy totals.");
            return new EnergyTotals();
        }
    }

    public async Task<EnergyTotals> GetTotalsAsync(double activeRatePerKWh, AppSettings? billingSettings)
    {
        if (billingSettings == null ||
            (!billingSettings.EnableTimeOfUsePricing &&
             !billingSettings.EnableTieredSlabPricing &&
             billingSettings.UtilityTaxAndSurchargePercent <= 0.001))
        {
            return await GetTotalsAsync(activeRatePerKWh).ConfigureAwait(false);
        }

        try
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            using var connection = await OpenConnectionAsync().ConfigureAwait(false);

            var localNow = DateTime.Now;
            var localTodayStart = new DateTime(localNow.Year, localNow.Month, localNow.Day, 0, 0, 0, DateTimeKind.Local);
            var localMonthStart = new DateTime(localNow.Year, localNow.Month, 1, 0, 0, 0, DateTimeKind.Local);

            var rows = (await connection.QueryAsync<(DateTime Timestamp, double EnergyConsumedWh)>(
                "SELECT Timestamp, EnergyConsumedWh FROM EnergyHistory WHERE Resolution = 'Hour' ORDER BY Timestamp ASC")
                .ConfigureAwait(false)).ToList();

            double baseRate = Math.Max(0.0, double.IsFinite(billingSettings.ElectricityTariffRate) ? billingSettings.ElectricityTariffRate : activeRatePerKWh);
            double peakRate = Math.Max(0.0, double.IsFinite(billingSettings.PeakTariffRate) ? billingSettings.PeakTariffRate : baseRate);
            double slabThreshold = double.IsFinite(billingSettings.SlabThresholdMonthlyKWh) && billingSettings.SlabThresholdMonthlyKWh > 0
                ? billingSettings.SlabThresholdMonthlyKWh
                : 200.0;
            double slabTier2Rate = Math.Max(0.0, double.IsFinite(billingSettings.SlabTier2TariffRate) ? billingSettings.SlabTier2TariffRate : baseRate);
            double taxFactor = 1.0 + (Math.Clamp(double.IsFinite(billingSettings.UtilityTaxAndSurchargePercent) ? billingSettings.UtilityTaxAndSurchargePercent : 0.0, 0.0, 200.0) / 100.0);

            double todayWh = 0.0, todayCost = 0.0;
            double monthWh = 0.0, monthCost = 0.0;
            double lifetimeWh = 0.0, lifetimeCost = 0.0;

            var cumulativeMonthlyKWh = new Dictionary<(int Year, int Month), double>();

            foreach (var (tsRaw, rawWh) in rows)
            {
                if (!double.IsFinite(rawWh) || rawWh <= 0) continue;

                var utcTs = tsRaw.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(tsRaw, DateTimeKind.Utc)
                    : tsRaw.ToUniversalTime();
                var localTs = utcTs.ToLocalTime();

                var monthKey = (localTs.Year, localTs.Month);
                double prevMonthKWh = cumulativeMonthlyKWh.TryGetValue(monthKey, out var mk) ? mk : 0.0;
                double bucketKWh = rawWh / 1000.0;
                double nextMonthKWh = prevMonthKWh + bucketKWh;
                cumulativeMonthlyKWh[monthKey] = nextMonthKWh;

                // Split bucket cleanly at Tier 2 boundary if crossing SlabThresholdMonthlyKWh
                double tier1PortionKWh;
                double tier2PortionKWh;
                if (!billingSettings.EnableTieredSlabPricing || nextMonthKWh <= slabThreshold)
                {
                    tier1PortionKWh = bucketKWh;
                    tier2PortionKWh = 0.0;
                }
                else if (prevMonthKWh >= slabThreshold)
                {
                    tier1PortionKWh = 0.0;
                    tier2PortionKWh = bucketKWh;
                }
                else
                {
                    tier1PortionKWh = slabThreshold - prevMonthKWh;
                    tier2PortionKWh = bucketKWh - tier1PortionKWh;
                }

                bool isPeak = billingSettings.EnableTimeOfUsePricing &&
                              Helpers.PowerMathHelper.IsPeakHour(localTs.Hour, billingSettings.PeakStartHour, billingSettings.PeakEndHour);

                double r1 = isPeak ? peakRate : baseRate;
                double r2 = isPeak ? Math.Max(slabTier2Rate, peakRate) : slabTier2Rate;
                double bucketCost = ((tier1PortionKWh * r1) + (tier2PortionKWh * r2)) * taxFactor;

                lifetimeWh += rawWh;
                lifetimeCost += bucketCost;

                if (localTs >= localMonthStart)
                {
                    monthWh += rawWh;
                    monthCost += bucketCost;
                }
                if (localTs >= localTodayStart)
                {
                    todayWh += rawWh;
                    todayCost += bucketCost;
                }
            }

            double sessionWh = await connection.ExecuteScalarAsync<double>(
                "SELECT IFNULL(SUM(TotalWattSeconds), 0) / 3600.0 FROM EnergySessions").ConfigureAwait(false);
            if (sessionWh > lifetimeWh)
            {
                double diffKWh = (sessionWh - lifetimeWh) / 1000.0;
                lifetimeWh = sessionWh;
                lifetimeCost += diffKWh * baseRate * taxFactor;
            }

            return new EnergyTotals
            {
                TodayKWh = Math.Round(todayWh / 1000.0, 4),
                TodayCost = Math.Round(todayCost, 4),
                MonthKWh = Math.Round(monthWh / 1000.0, 3),
                MonthCost = Math.Round(monthCost, 2),
                LifetimeKWh = Math.Round(lifetimeWh / 1000.0, 3),
                LifetimeCost = Math.Round(lifetimeCost, 2)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to calculate TOU/slab energy totals.");
            return await GetTotalsAsync(activeRatePerKWh).ConfigureAwait(false);
        }
    }

    public async Task LogAppEnergyBatchAsync(DateTime bucketUtc, IEnumerable<AppEnergyRecord> records)
    {
        if (records == null) return;
        var items = records
            .Where(r => !string.IsNullOrWhiteSpace(r.AppName) && double.IsFinite(r.EnergyWh) && r.EnergyWh > 0.0001)
            .ToList();
        if (items.Count == 0) return;

        var utcBucket = bucketUtc.Kind == DateTimeKind.Utc
            ? new DateTime(bucketUtc.Year, bucketUtc.Month, bucketUtc.Day, bucketUtc.Hour, 0, 0, DateTimeKind.Utc)
            : new DateTime(bucketUtc.ToUniversalTime().Year, bucketUtc.ToUniversalTime().Month, bucketUtc.ToUniversalTime().Day, bucketUtc.ToUniversalTime().Hour, 0, 0, DateTimeKind.Utc);

        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        using var tx = connection.BeginTransaction();

        const string sql = @"
            INSERT INTO AppEnergyHistory (BucketUtc, AppName, EnergyConsumedWh, PeakWatts)
            VALUES (@BucketUtc, @AppName, @EnergyConsumedWh, @PeakWatts)
            ON CONFLICT(BucketUtc, AppName) DO UPDATE SET
                EnergyConsumedWh = EnergyConsumedWh + excluded.EnergyConsumedWh,
                PeakWatts = MAX(PeakWatts, excluded.PeakWatts);
        ";

        foreach (var item in items)
        {
            await connection.ExecuteAsync(sql, new
            {
                BucketUtc = utcBucket,
                AppName = item.AppName.Trim(),
                EnergyConsumedWh = item.EnergyWh,
                PeakWatts = double.IsFinite(item.PeakWatts) && item.PeakWatts >= 0.0 ? item.PeakWatts : 0.0
            }, transaction: tx).ConfigureAwait(false);
        }

        tx.Commit();
    }

    public async Task<IReadOnlyList<AppEnergySummary>> GetTopAppEnergyAsync(TimeSpan period, int limit = 15)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);

        var cutoff = DateTime.UtcNow.Subtract(period > TimeSpan.Zero ? period : TimeSpan.FromDays(30));
        int safeLimit = Math.Clamp(limit, 1, 100);
        const string sql = @"
            SELECT AppName,
                   SUM(EnergyConsumedWh) AS TotalEnergyWh,
                   MAX(PeakWatts) AS PeakWatts
            FROM AppEnergyHistory
            WHERE BucketUtc >= @Cutoff
            GROUP BY AppName
            ORDER BY TotalEnergyWh DESC
            LIMIT @Limit;
        ";

        var rows = await connection.QueryAsync<AppEnergySummary>(sql, new { Cutoff = cutoff, Limit = safeLimit }).ConfigureAwait(false);
        return rows.ToList();
    }

    public async Task<double?> GetEmpiricalPeakUsageRatioAsync(int peakStartHour, int peakEndHour, int daysBack = 30)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var connection = await OpenConnectionAsync().ConfigureAwait(false);

        var cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(daysBack, 1, 365));
        var rows = (await connection.QueryAsync<(DateTime Timestamp, double EnergyConsumedWh)>(
            "SELECT Timestamp, EnergyConsumedWh FROM EnergyHistory WHERE Timestamp >= @Cutoff AND Resolution = 'Hour'",
            new { Cutoff = cutoff }).ConfigureAwait(false)).ToList();

        double peakWh = 0.0;
        double totalWh = 0.0;
        foreach (var (tsRaw, wh) in rows)
        {
            if (!double.IsFinite(wh) || wh <= 0.0) continue;
            var utc = tsRaw.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(tsRaw, DateTimeKind.Utc) : tsRaw.ToUniversalTime();
            var local = utc.ToLocalTime();
            totalWh += wh;
            if (Helpers.PowerMathHelper.IsPeakHour(local.Hour, peakStartHour, peakEndHour))
            {
                peakWh += wh;
            }
        }

        if (totalWh < 1.0) return null;
        return Math.Clamp(peakWh / totalWh, 0.0, 1.0);
    }
}
