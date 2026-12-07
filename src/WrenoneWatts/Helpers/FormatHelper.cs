namespace WrenoneWatts.Helpers;

public static class FormatHelper
{
    private static readonly string[] ByteUnits = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string FormatBytes(ulong bytes, int decimals = 1)
    {
        if (bytes == 0) return "0 B";
        decimals = Math.Clamp(decimals, 0, 15);
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < ByteUnits.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size.ToString($"F{decimals}")} {ByteUnits[order]}";
    }

    public static string FormatBytes(long bytes, int decimals = 1)
    {
        if (bytes < 0) bytes = 0;
        return FormatBytes((ulong)bytes, decimals);
    }

    public static string FormatBytesPerSec(double bytesPerSec, int decimals = 1)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0) return "0 B/s";
        decimals = Math.Clamp(decimals, 0, 15);
        int order = 0;
        double size = bytesPerSec;
        while (size >= 1024 && order < ByteUnits.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size.ToString($"F{decimals}")} {ByteUnits[order]}/s";
    }

    public static string FormatPercent(double percent, int decimals = 1)
    {
        decimals = Math.Clamp(decimals, 0, 15);
        if (!double.IsFinite(percent)) return $"{0.0.ToString($"F{decimals}")}%";
        return $"{Math.Clamp(percent, 0.0, 100.0).ToString($"F{decimals}")}%";
    }

    public static string FormatGhz(double ghz, int decimals = 2)
    {
        if (!double.IsFinite(ghz) || ghz <= 0) return "-- GHz";
        decimals = Math.Clamp(decimals, 0, 15);
        return $"{ghz.ToString($"F{decimals}")} GHz";
    }

    public static string FormatCelsius(double? temp, int decimals = 0)
    {
        if (!temp.HasValue || !double.IsFinite(temp.Value)) return "--°C";
        decimals = Math.Clamp(decimals, 0, 15);
        return $"{temp.Value.ToString($"F{decimals}")}°C";
    }

    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1)
        {
            return $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m";
        }
        if (uptime.TotalHours >= 1)
        {
            return $"{uptime.Hours}h {uptime.Minutes}m {uptime.Seconds}s";
        }
        return $"{uptime.Minutes}m {uptime.Seconds}s";
    }
}
