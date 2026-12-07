using WrenoneWatts.Helpers;

namespace WrenoneWatts.Tests;

public class FormatHelperTests
{
    [Theory]
    [InlineData(0UL, "0 B")]
    [InlineData(500UL, "500.0 B")]
    [InlineData(1024UL, "1.0 KB")]
    [InlineData(1048576UL, "1.0 MB")]
    [InlineData(1073741824UL, "1.0 GB")]
    [InlineData(1099511627776UL, "1.0 TB")]
    public void FormatBytes_FormatsAccurately(ulong bytes, string expected)
    {
        string formatted = FormatHelper.FormatBytes(bytes, 1);
        Assert.Equal(expected, formatted);
    }

    [Theory]
    [InlineData(0.0, "0 B/s")]
    [InlineData(1024.0, "1.0 KB/s")]
    [InlineData(5242880.0, "5.0 MB/s")]
    public void FormatBytesPerSec_FormatsAccurately(double bytesPerSec, string expected)
    {
        string formatted = FormatHelper.FormatBytesPerSec(bytesPerSec, 1);
        Assert.Equal(expected, formatted);
    }

    [Theory]
    [InlineData(0.0, "0.0%")]
    [InlineData(47.234, "47.2%")]
    [InlineData(100.0, "100.0%")]
    [InlineData(120.0, "100.0%")] // Clamped to 100
    [InlineData(-5.0, "0.0%")]    // Clamped to 0
    public void FormatPercent_ClampsAndFormats(double percent, string expected)
    {
        string formatted = FormatHelper.FormatPercent(percent, 1);
        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void FormatCelsius_HandlesNull()
    {
        Assert.Equal("--°C", FormatHelper.FormatCelsius(null));
        Assert.Equal("65°C", FormatHelper.FormatCelsius(65.4, 0));
    }

    [Fact]
    public void FormatUptime_FormatsCorrectly()
    {
        var ts1 = new TimeSpan(2, 14, 23, 10);
        Assert.Equal("2d 14h 23m", FormatHelper.FormatUptime(ts1));

        var ts2 = new TimeSpan(0, 3, 15, 30);
        Assert.Equal("3h 15m 30s", FormatHelper.FormatUptime(ts2));
    }
}
