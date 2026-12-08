using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Watts.Helpers;
using Watts.Models;
using Watts.Services;
using Xunit;

namespace Watts.Tests;

public class DatabaseAndSettingsTests : IDisposable
{
    private readonly string _tempDir;

    public DatabaseAndSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WattsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    [Fact]
    public async Task DatabaseService_ConcurrentInitializeAsync_IsIdempotent()
    {
        string dbPath = Path.Combine(_tempDir, "concurrent_init.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);

        var tasks = Enumerable.Range(0, 16).Select(_ => db.InitializeAsync()).ToArray();
        await Task.WhenAll(tasks);

        var tariffs = (await db.GetTariffsAsync()).ToList();
        Assert.Single(tariffs);
        Assert.True(tariffs[0].IsActive);
        Assert.Equal("USD", tariffs[0].CurrencyCode);
    }

    [Fact]
    public async Task DatabaseService_PersistsAcrossReopen()
    {
        string dbPath = Path.Combine(_tempDir, "reopen.db");

        var db1 = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db1.InitializeAsync();

        var tariff = new Tariff
        {
            Name = "Peak Rate",
            RatePerKWh = 0.42,
            CurrencyCode = "EUR",
            CurrencySymbol = "€",
            IsActive = true
        };
        await db1.AddTariffAsync(tariff);
        await db1.SaveCalibrationAsync(new Calibration
        {
            Component = "System",
            ScaleMultiplier = 1.12,
            OffsetW = 8.5
        });

        long sessionId = await db1.StartSessionAsync(tariff.Id);
        await db1.AccumulateSessionEnergyAsync(sessionId, 3600.0); // 1.0 Wh
        await db1.EndSessionAsync(sessionId);

        var now = DateTime.UtcNow;
        var hourBucket = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        await db1.LogHistoryAsync(new EnergyHistory
        {
            Timestamp = hourBucket,
            Resolution = "Hour",
            EnergyConsumedWh = 250.0,
            CpuEnergyWh = 100.0,
            GpuEnergyWh = 100.0,
            OtherEnergyWh = 50.0
        });

        SqliteConnection.ClearAllPools();

        var db2 = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db2.InitializeAsync();

        var tariffs = (await db2.GetTariffsAsync()).ToList();
        var active = Assert.Single(tariffs, t => t.IsActive);
        Assert.Equal("Peak Rate", active.Name);
        Assert.Equal(0.42, active.RatePerKWh, precision: 4);
        Assert.Equal("EUR", active.CurrencyCode);

        var cal = await db2.GetCalibrationAsync("System");
        Assert.NotNull(cal);
        Assert.Equal(1.12, cal!.ScaleMultiplier, precision: 4);
        Assert.Equal(8.5, cal.OffsetW, precision: 2);

        var history = (await db2.GetHistoryAsync(TimeSpan.FromHours(2), "Hour")).ToList();
        Assert.Single(history);
        Assert.Equal(250.0, history[0].EnergyConsumedWh, precision: 3);

        var totals = await db2.GetTotalsAsync(0.42);
        Assert.Equal(0.25, totals.TodayKWh, precision: 4);
    }

    [Fact]
    public async Task DatabaseService_ConcurrentLogHistoryAndGetTotals_NoBusyErrorsAndExactSum()
    {
        string dbPath = Path.Combine(_tempDir, "concurrent_rw.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db.InitializeAsync();

        var now = DateTime.UtcNow;
        var hourBucket = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);

        var writers = Enumerable.Range(0, 20).Select(_ => db.LogHistoryAsync(new EnergyHistory
        {
            Timestamp = hourBucket,
            Resolution = "Hour",
            EnergyConsumedWh = 10.0,
            CpuEnergyWh = 4.0,
            GpuEnergyWh = 4.0,
            OtherEnergyWh = 2.0
        }));

        var readers = Enumerable.Range(0, 10).Select(_ => db.GetTotalsAsync(0.20));

        await Task.WhenAll(writers.Cast<Task>().Concat(readers));

        var totals = await db.GetTotalsAsync(0.20);
        Assert.Equal(0.20, totals.TodayKWh, precision: 4); // 20 * 10 Wh = 200 Wh = 0.20 kWh
    }

    [Fact]
    public async Task DatabaseService_TariffReuseAndUpdate_DoesNotInsertDuplicates()
    {
        string dbPath = Path.Combine(_tempDir, "tariffs.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db.InitializeAsync();

        // Repeatedly saving an identical tariff must reuse existing row
        var custom1 = new Tariff { Name = "Home Plan", RatePerKWh = 0.22, CurrencyCode = "USD", CurrencySymbol = "$", IsActive = true };
        var custom2 = new Tariff { Name = "Home Plan", RatePerKWh = 0.22, CurrencyCode = "USD", CurrencySymbol = "$", IsActive = true };
        await db.AddTariffAsync(custom1);
        await db.AddTariffAsync(custom2);

        var allAfterDup = (await db.GetTariffsAsync()).ToList();
        Assert.Equal(2, allAfterDup.Count); // Default + Home Plan
        Assert.Equal(custom1.Id, custom2.Id);

        // UpdateTariffAsync with Id=0 updates the active tariff in place rather than inserting a new row
        await db.UpdateTariffAsync(new Tariff
        {
            Id = 0,
            Name = "Home Plan Updated",
            RatePerKWh = 0.30,
            CurrencyCode = "GBP",
            CurrencySymbol = "£",
            IsActive = true
        });

        var allAfterUpdate = (await db.GetTariffsAsync()).ToList();
        Assert.Equal(2, allAfterUpdate.Count);
        var active = Assert.Single(allAfterUpdate, t => t.IsActive);
        Assert.Equal("Home Plan Updated", active.Name);
        Assert.Equal(0.30, active.RatePerKWh, precision: 4);
        Assert.Equal("GBP", active.CurrencyCode);
    }

    [Fact]
    public async Task DatabaseService_SaveCalibration_OverwritesExistingComponent()
    {
        string dbPath = Path.Combine(_tempDir, "calibration.db");
        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);

        await db.SaveCalibrationAsync(new Calibration { Component = "System", ScaleMultiplier = 1.05, OffsetW = 4.0 });
        await db.SaveCalibrationAsync(new Calibration { Component = "System", ScaleMultiplier = 1.25, OffsetW = -3.0 });

        var loaded = await db.GetCalibrationAsync("System");
        Assert.NotNull(loaded);
        Assert.Equal(1.25, loaded!.ScaleMultiplier, precision: 4);
        Assert.Equal(-3.0, loaded.OffsetW, precision: 2);
    }

    [Fact]
    public void SettingsService_MissingAndCorruptJson_RecoverCleanlyToDefaults()
    {
        string missingPath = Path.Combine(_tempDir, "nested", "settings_missing.json");
        var svc1 = new SettingsService(NullLogger<SettingsService>.Instance, missingPath);
        Assert.True(File.Exists(missingPath));
        Assert.Equal("Dark", svc1.CurrentSettings.Theme);
        Assert.Equal("Gold", svc1.CurrentSettings.PsuRatingCode);

        string corruptPath = Path.Combine(_tempDir, "settings_corrupt.json");
        File.WriteAllText(corruptPath, "{ invalid json ::: [");
        var svc2 = new SettingsService(NullLogger<SettingsService>.Instance, corruptPath);
        Assert.Equal("Dark", svc2.CurrentSettings.Theme);
        Assert.Equal(650, svc2.CurrentSettings.PsuRatedWatts);

        // Reloading from repaired disk file succeeds cleanly
        var svc2Reloaded = new SettingsService(NullLogger<SettingsService>.Instance, corruptPath);
        Assert.Equal(svc2.CurrentSettings.Theme, svc2Reloaded.CurrentSettings.Theme);
    }

    [Fact]
    public void SettingsService_ClampsOutOfRangeAndInvalidValues_AndPreservesNegativeMultiMonitorCoords()
    {
        string path = Path.Combine(_tempDir, "settings_clamp.json");
        var svc = new SettingsService(NullLogger<SettingsService>.Instance, path);

        svc.SaveSettings(new AppSettings
        {
            Theme = "  light  ",
            PollingIntervalMs = 10,
            SmoothingAlpha = 5.0,
            PsuEfficiencyPercent = 10.0,
            PsuRatedWatts = 50,
            PsuRatingCode = "  ",
            ElectricityTariffRate = -10.0,
            CarbonIntensityGramsPerKWh = 0.0,
            OverlayPositionX = -1920,
            OverlayPositionY = double.NaN,
            CaseFanCount = -3,
            MechanicalHddCount = -1,
            SataSsdCount = -2,
            NvmeDriveCount = -5,
            RamStickCount = -4,
            DailyUsageHours = 0.0,
            CurrencyCode = " ",
            CurrencySymbol = ""
        });

        var s = svc.CurrentSettings;
        Assert.Equal("Light", s.Theme);
        Assert.Equal(250, s.PollingIntervalMs);
        Assert.Equal(1.0, s.SmoothingAlpha);
        Assert.Equal(50.0, s.PsuEfficiencyPercent);
        Assert.Equal(200, s.PsuRatedWatts);
        Assert.Equal("Gold", s.PsuRatingCode);
        Assert.Equal(0.15, s.ElectricityTariffRate);
        Assert.Equal(24.0, s.DailyUsageHours);
        Assert.Equal(400.0, s.CarbonIntensityGramsPerKWh);
        Assert.Equal(-1920, s.OverlayPositionX);
        Assert.Equal(-1, s.OverlayPositionY);
        Assert.Equal(0, s.CaseFanCount);
        Assert.Equal(0, s.MechanicalHddCount);
        Assert.Equal(0, s.SataSsdCount);
        Assert.Equal(0, s.NvmeDriveCount);
        Assert.Equal(0, s.RamStickCount);
        Assert.Equal("USD", s.CurrencyCode);
        Assert.Equal("$", s.CurrencySymbol);

        // Verify upper bounds and reload persistence
        svc.SaveSettings(new AppSettings
        {
            Theme = "DEFAULT",
            PollingIntervalMs = 99999,
            SmoothingAlpha = double.NaN,
            PsuEfficiencyPercent = double.PositiveInfinity,
            PsuRatedWatts = 9999,
            ElectricityTariffRate = double.PositiveInfinity,
            DailyUsageHours = 99.0,
            CarbonIntensityGramsPerKWh = double.NaN
        });

        var reloaded = new SettingsService(NullLogger<SettingsService>.Instance, path).CurrentSettings;
        Assert.Equal("System", reloaded.Theme);
        Assert.Equal(10000, reloaded.PollingIntervalMs);
        Assert.Equal(0.3, reloaded.SmoothingAlpha);
        Assert.Equal(85.0, reloaded.PsuEfficiencyPercent);
        Assert.Equal(2500, reloaded.PsuRatedWatts);
        Assert.Equal(0.15, reloaded.ElectricityTariffRate);
        Assert.Equal(24.0, reloaded.DailyUsageHours);
        Assert.Equal(400.0, reloaded.CarbonIntensityGramsPerKWh);

        // Valid custom usage hours (e.g. 12.5h) persists intact
        svc.SaveSettings(new AppSettings { DailyUsageHours = 12.5 });
        var customHoursReloaded = new SettingsService(NullLogger<SettingsService>.Instance, path).CurrentSettings;
        Assert.Equal(12.5, customHoursReloaded.DailyUsageHours);
    }

    [Fact]
    public async Task SettingsService_ThreadSafeConcurrentSaveAndRead()
    {
        string path = Path.Combine(_tempDir, "settings_concurrent.json");
        var svc = new SettingsService(NullLogger<SettingsService>.Instance, path);

        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(() =>
        {
            svc.SaveSettings(new AppSettings
            {
                Theme = i % 2 == 0 ? "Dark" : "Light",
                PollingIntervalMs = 500 + (i * 50),
                ElectricityTariffRate = 0.10 + (i * 0.01)
            });
            var current = svc.CurrentSettings;
            Assert.InRange(current.PollingIntervalMs, 250, 10000);
        })).ToArray();

        await Task.WhenAll(tasks);

        var reloaded = new SettingsService(NullLogger<SettingsService>.Instance, path);
        Assert.Contains(reloaded.CurrentSettings.Theme, new[] { "Dark", "Light" });
        Assert.InRange(reloaded.CurrentSettings.PollingIntervalMs, 500, 1500);
    }

    [Fact]
    public void AppDataPaths_MigratesLegacyPulseMonitorFilesOnce_WithoutOverwritingNewData()
    {
        string legacyDir = Path.Combine(_tempDir, AppDataPaths.LegacyFolderName);
        Directory.CreateDirectory(legacyDir);
        string legacySettings = Path.Combine(legacyDir, AppDataPaths.SettingsFileName);
        string legacyDb = Path.Combine(legacyDir, AppDataPaths.LegacyDatabaseFileName);
        File.WriteAllText(legacySettings, "{\"Theme\":\"Light\"}");
        File.WriteAllText(legacyDb, "legacy-db-bytes");
        File.WriteAllText(legacyDb + "-wal", "legacy-wal-bytes");

        string newSettings = AppDataPaths.GetSettingsFilePath(_tempDir);
        string newDb = AppDataPaths.GetDatabaseFilePath(_tempDir);

        Assert.Equal(Path.Combine(_tempDir, AppDataPaths.AppFolderName, AppDataPaths.SettingsFileName), newSettings);
        Assert.Equal(Path.Combine(_tempDir, AppDataPaths.AppFolderName, AppDataPaths.DatabaseFileName), newDb);
        Assert.Equal("{\"Theme\":\"Light\"}", File.ReadAllText(newSettings));
        Assert.Equal("legacy-db-bytes", File.ReadAllText(newDb));
        Assert.Equal("legacy-wal-bytes", File.ReadAllText(newDb + "-wal"));

        // Subsequent edits in Watts must never be overwritten by legacy files
        File.WriteAllText(newSettings, "{\"Theme\":\"Dark\"}");
        File.WriteAllText(newDb, "updated-db-bytes");
        Assert.Equal("{\"Theme\":\"Dark\"}", File.ReadAllText(AppDataPaths.GetSettingsFilePath(_tempDir)));
        Assert.Equal("updated-db-bytes", File.ReadAllText(AppDataPaths.GetDatabaseFilePath(_tempDir)));
    }

    [Fact]
    public void AppDataPaths_MigratesPreviousWrenoneWattsFilesOnce_WithPriorityOverPulseMonitor()
    {
        string prevDir = Path.Combine(_tempDir, AppDataPaths.PreviousFolderName);
        string legacyDir = Path.Combine(_tempDir, AppDataPaths.LegacyFolderName);
        Directory.CreateDirectory(prevDir);
        Directory.CreateDirectory(legacyDir);

        File.WriteAllText(Path.Combine(prevDir, AppDataPaths.SettingsFileName), "{\"Theme\":\"Dark\"}");
        File.WriteAllText(Path.Combine(legacyDir, AppDataPaths.SettingsFileName), "{\"Theme\":\"Light\"}");

        string prevDb = Path.Combine(prevDir, AppDataPaths.PreviousDatabaseFileName);
        File.WriteAllText(prevDb, "previous-db-bytes");
        File.WriteAllText(prevDb + "-wal", "previous-wal-bytes");
        File.WriteAllText(Path.Combine(legacyDir, AppDataPaths.LegacyDatabaseFileName), "legacy-db-bytes");

        string newSettings = AppDataPaths.GetSettingsFilePath(_tempDir);
        string newDb = AppDataPaths.GetDatabaseFilePath(_tempDir);

        Assert.Equal(Path.Combine(_tempDir, AppDataPaths.AppFolderName, AppDataPaths.SettingsFileName), newSettings);
        Assert.Equal(Path.Combine(_tempDir, AppDataPaths.AppFolderName, AppDataPaths.DatabaseFileName), newDb);
        Assert.Equal("{\"Theme\":\"Dark\"}", File.ReadAllText(newSettings));
        Assert.Equal("previous-db-bytes", File.ReadAllText(newDb));
        Assert.Equal("previous-wal-bytes", File.ReadAllText(newDb + "-wal"));
    }

    [Fact]
    public async Task DatabaseService_EnsureInitializedAsync_MigratesLegacyAppEnergyHistoryRowsToWatts()
    {
        string dbPath = Path.Combine(_tempDir, "migrate_app_history.db");
        DateTime nowUtc = DateTime.UtcNow;
        string b1 = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, 0, 0, DateTimeKind.Utc).AddHours(-2).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string b2 = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, 0, 0, DateTimeKind.Utc).AddHours(-1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        await using (var setupConn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await setupConn.OpenAsync();
            using var cmd = setupConn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE AppEnergyHistory (
                    BucketUtc DATETIME NOT NULL,
                    AppName TEXT NOT NULL,
                    EnergyConsumedWh REAL NOT NULL DEFAULT 0,
                    PeakWatts REAL NOT NULL DEFAULT 0,
                    PRIMARY KEY (BucketUtc, AppName)
                );
                INSERT INTO AppEnergyHistory (BucketUtc, AppName, EnergyConsumedWh, PeakWatts) VALUES
                    (@b1, 'WrenoneWatts', 1.25, 12.0),
                    (@b1, 'Watts', 0.50, 9.0),
                    (@b2, 'PulseMonitor', 0.75, 14.5),
                    (@b2, 'Discord', 2.00, 28.0);
            ";
            cmd.Parameters.AddWithValue("@b1", b1);
            cmd.Parameters.AddWithValue("@b2", b2);
            await cmd.ExecuteNonQueryAsync();
        }

        var db = new DatabaseService(NullLogger<DatabaseService>.Instance, dbPath);
        await db.EnsureInitializedAsync();

        var topApps = await db.GetTopAppEnergyAsync(TimeSpan.FromDays(30), 10);
        Assert.DoesNotContain(topApps, a => a.AppName == "WrenoneWatts" || a.AppName == "PulseMonitor");
        var wattsEntry = Assert.Single(topApps, a => a.AppName == "Watts");
        Assert.Equal(2.50, wattsEntry.TotalEnergyWh, 3);
        Assert.Equal(14.5, wattsEntry.PeakWatts, 2);
    }
}
