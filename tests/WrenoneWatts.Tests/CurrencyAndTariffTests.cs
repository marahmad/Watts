using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using Xunit;

namespace WrenoneWatts.Tests;

public class CurrencyAndTariffTests
{
    [Theory]
    [InlineData(12.3456, "$", 2, "$12.35")]
    [InlineData(0.0, "€", 2, "€0.00")]
    [InlineData(1500.5, "Rs", 2, "Rs 1,500.50")]
    [InlineData(45.2, "PKR", 2, "PKR 45.20")]
    [InlineData(99.99, "£", 2, "£99.99")]
    [InlineData(0.00123, "$", 4, "$0.0012")]
    public void FormatCost_FormatsExpectedString(double cost, string symbol, int decimals, string expected)
    {
        string actual = CurrencyHelper.FormatCost(cost, symbol, decimals);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0.15, "$", "$0.15/kWh")]
    [InlineData(0.28, "€", "€0.28/kWh")]
    [InlineData(35.5, "Rs", "Rs 35.50/kWh")]
    [InlineData(8.25, "₹", "₹8.25/kWh")]
    public void FormatTariffRate_FormatsExpectedString(double rate, string symbol, string expected)
    {
        string actual = CurrencyHelper.FormatTariffRate(rate, symbol);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void PredefinedCurrencies_ContainsExpectedCurrencies()
    {
        var list = CurrencyHelper.PredefinedCurrencies;
        Assert.NotEmpty(list);
        Assert.Contains(list, c => c.Code == "USD" && c.Symbol == "$");
        Assert.Contains(list, c => c.Code == "EUR" && c.Symbol == "€");
        Assert.Contains(list, c => c.Code == "GBP" && c.Symbol == "£");
        Assert.Contains(list, c => c.Code == "PKR" && c.Symbol == "Rs");
        Assert.Contains(list, c => c.Code == "INR" && c.Symbol == "₹");
        Assert.Contains(list, c => c.IsCustom);
    }

    [Fact]
    public void Tariff_RetainsCurrencyProperties()
    {
        var tariff = new Tariff
        {
            Id = 1,
            Name = "Pakistani Commercial",
            RatePerKWh = 42.50,
            CurrencyCode = "PKR",
            CurrencySymbol = "Rs",
            IsActive = true
        };

        Assert.Equal("PKR", tariff.CurrencyCode);
        Assert.Equal("Rs", tariff.CurrencySymbol);
        Assert.Equal(42.50, tariff.RatePerKWh);
    }
}
