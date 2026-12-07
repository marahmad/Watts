using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace WrenoneWatts.SqliteInspector;

class Program
{
    static int Main(string[] args)
    {
        string? argPath = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : null;
        string? envPath = Environment.GetEnvironmentVariable("WATTS_DB_PATH");
        string appDataFolder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dbPath = argPath
            ?? (!string.IsNullOrWhiteSpace(envPath) ? envPath : null)
            ?? Path.Combine(appDataFolder, "WrenoneWatts", "wrenonewatts.db");

        Console.WriteLine("=========================================================");
        Console.WriteLine(" WRENONE WATTS SQLITE DATABASE EMPIRICAL INSPECTION");
        Console.WriteLine("=========================================================");
        Console.WriteLine($"DB Path: {dbPath}");
        if (!File.Exists(dbPath))
        {
            Console.WriteLine("ERROR: Database file does not exist!");
            return 1;
        }

        Console.WriteLine($"DB Size: {new FileInfo(dbPath).Length} bytes");
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();

        // 1. List Tables
        Console.WriteLine("\n--- DATABASE TABLES ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Console.WriteLine($"Table: {reader.GetString(0)}");
            }
        }

        // 2. Tariffs Table
        Console.WriteLine("\n--- TARIFFS CONFIGURATION ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, Name, RatePerKWh, IsActive FROM Tariffs;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Console.WriteLine($"  Tariff #{reader["Id"]}: Name='{reader["Name"]}', Rate=${reader["RatePerKWh"]}/kWh, Active={reader["IsActive"]}");
            }
        }

        // 3. Calibration Table
        Console.WriteLine("\n--- CALIBRATION CONFIGURATION ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, Component, OffsetW, ScaleMultiplier FROM Calibration;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Console.WriteLine($"  Calibration #{reader["Id"]}: Component='{reader["Component"]}', Offset={reader["OffsetW"]}W, Scale={reader["ScaleMultiplier"]}");
            }
        }

        // 4. Energy Sessions Summary
        Console.WriteLine("\n--- SESSIONS ACCUMULATION ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), SUM(TotalWattSeconds) FROM EnergySessions;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                long count = reader.GetInt64(0);
                double totalWs = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
                double wh = totalWs / 3600.0;
                double kwh = wh / 1000.0;
                Console.WriteLine($"  Total Session Records: {count}");
                Console.WriteLine($"  Total Accumulated Watt-Seconds: {totalWs:F1} Ws");
                Console.WriteLine($"  Total Accumulated Energy: {wh:F4} Wh ({kwh:F6} kWh)");
            }
        }

        // 5. Recent Sessions
        Console.WriteLine("\n--- RECENT 5 SESSIONS ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, StartTime, EndTime, TotalWattSeconds, CostTariffId FROM EnergySessions ORDER BY Id DESC LIMIT 5;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string start = reader.GetString(1);
                string end = reader.IsDBNull(2) ? "ACTIVE" : reader.GetString(2);
                double ws = reader.GetDouble(3);
                Console.WriteLine($"  Session #{id}: Start={start}, End={end}, WattSec={ws:F1} ({ws/3600.0:F4} Wh)");
            }
        }

        // 6. Energy History (Hourly Buckets)
        Console.WriteLine("\n--- HOURLY ENERGY HISTORY BUCKETS ---");
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), SUM(EnergyConsumedWh), SUM(CpuEnergyWh), SUM(GpuEnergyWh), SUM(OtherEnergyWh) FROM EnergyHistory;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                long count = reader.GetInt64(0);
                double wh = reader.IsDBNull(1) ? 0 : reader.GetDouble(1);
                double cpuWh = reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
                double gpuWh = reader.IsDBNull(3) ? 0 : reader.GetDouble(3);
                double otherWh = reader.IsDBNull(4) ? 0 : reader.GetDouble(4);
                Console.WriteLine($"  Hourly Buckets Logged: {count}");
                Console.WriteLine($"  Total Historic Wh: {wh:F4} Wh (CPU: {cpuWh:F4}, GPU: {gpuWh:F4}, Other: {otherWh:F4})");
            }
        }

        Console.WriteLine("=========================================================\n");
        return 0;
    }
}
