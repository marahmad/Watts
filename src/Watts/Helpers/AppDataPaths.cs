namespace Watts.Helpers;

/// <summary>
/// Resolves per-user LocalAppData paths for Watts and migrates legacy WrenoneWatts / PulseMonitor files once.
/// </summary>
public static class AppDataPaths
{
    public const string AppFolderName = "Watts";
    public const string PreviousFolderName = "WrenoneWatts";
    public const string LegacyFolderName = "PulseMonitor";
    public const string DatabaseFileName = "watts.db";
    public const string PreviousDatabaseFileName = "wrenonewatts.db";
    public const string LegacyDatabaseFileName = "pulsemonitor.db";
    public const string SettingsFileName = "settings.json";

    public static string GetLocalAppDataFolder() =>
        GetLocalAppDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetLocalAppDataFolder(string localAppDataRoot)
    {
        string folder = Path.Combine(localAppDataRoot, AppFolderName);
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static string GetPreviousLocalAppDataFolder() =>
        GetPreviousLocalAppDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetPreviousLocalAppDataFolder(string localAppDataRoot) =>
        Path.Combine(localAppDataRoot, PreviousFolderName);

    public static string GetLegacyLocalAppDataFolder() =>
        GetLegacyLocalAppDataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetLegacyLocalAppDataFolder(string localAppDataRoot) =>
        Path.Combine(localAppDataRoot, LegacyFolderName);

    public static string GetLogsDirectory() =>
        GetLogsDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetLogsDirectory(string localAppDataRoot)
    {
        string logsDir = Path.Combine(GetLocalAppDataFolder(localAppDataRoot), "logs");
        Directory.CreateDirectory(logsDir);
        return logsDir;
    }

    public static string GetExportsDirectory() =>
        GetExportsDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetExportsDirectory(string localAppDataRoot)
    {
        string exportsDir = Path.Combine(GetLocalAppDataFolder(localAppDataRoot), "exports");
        Directory.CreateDirectory(exportsDir);
        return exportsDir;
    }

    public static string GetSettingsFilePath() =>
        GetSettingsFilePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetSettingsFilePath(string localAppDataRoot)
    {
        string target = Path.Combine(GetLocalAppDataFolder(localAppDataRoot), SettingsFileName);
        if (!File.Exists(target))
        {
            string previous = Path.Combine(GetPreviousLocalAppDataFolder(localAppDataRoot), SettingsFileName);
            if (!TryCopyIfPresent(previous, target))
            {
                string legacy = Path.Combine(GetLegacyLocalAppDataFolder(localAppDataRoot), SettingsFileName);
                TryCopyIfPresent(legacy, target);
            }
        }
        return target;
    }

    public static string GetDatabaseFilePath() =>
        GetDatabaseFilePath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string GetDatabaseFilePath(string localAppDataRoot)
    {
        string target = Path.Combine(GetLocalAppDataFolder(localAppDataRoot), DatabaseFileName);
        if (!File.Exists(target))
        {
            string previousDir = GetPreviousLocalAppDataFolder(localAppDataRoot);
            string previousDb = Path.Combine(previousDir, PreviousDatabaseFileName);
            if (TryCopyIfPresent(previousDb, target))
            {
                TryCopyIfPresent(previousDb + "-wal", target + "-wal");
                TryCopyIfPresent(previousDb + "-shm", target + "-shm");
            }
            else
            {
                string legacyDir = GetLegacyLocalAppDataFolder(localAppDataRoot);
                string legacyDb = Path.Combine(legacyDir, LegacyDatabaseFileName);
                if (TryCopyIfPresent(legacyDb, target))
                {
                    TryCopyIfPresent(legacyDb + "-wal", target + "-wal");
                    TryCopyIfPresent(legacyDb + "-shm", target + "-shm");
                }
            }
        }
        return target;
    }

    private static bool TryCopyIfPresent(string sourcePath, string destinationPath)
    {
        try
        {
            if (File.Exists(sourcePath) && !File.Exists(destinationPath))
            {
                File.Copy(sourcePath, destinationPath, overwrite: false);
                return true;
            }
        }
        catch
        {
            // Best-effort migration; fall back cleanly to fresh creation
        }
        return false;
    }
}
