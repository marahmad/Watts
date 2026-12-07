using System.Collections.Generic;
using System.Globalization;
using WrenoneWatts.Models;

namespace WrenoneWatts.Helpers;

/// <summary>
/// Helper for international currency presets and professional currency formatting.
/// </summary>
public static class CurrencyHelper
{
    public static readonly List<CurrencyOption> PredefinedCurrencies = new()
    {
        new CurrencyOption { Code = "USD", Symbol = "$", Name = "US Dollar" },
        new CurrencyOption { Code = "EUR", Symbol = "€", Name = "Euro" },
        new CurrencyOption { Code = "GBP", Symbol = "£", Name = "British Pound" },
        new CurrencyOption { Code = "PKR", Symbol = "Rs", Name = "Pakistani Rupee" },
        new CurrencyOption { Code = "INR", Symbol = "₹", Name = "Indian Rupee" },
        new CurrencyOption { Code = "CAD", Symbol = "CA$", Name = "Canadian Dollar" },
        new CurrencyOption { Code = "AUD", Symbol = "A$", Name = "Australian Dollar" },
        new CurrencyOption { Code = "JPY", Symbol = "¥", Name = "Japanese Yen" },
        new CurrencyOption { Code = "CNY", Symbol = "¥", Name = "Chinese Yuan" },
        new CurrencyOption { Code = "BRL", Symbol = "R$", Name = "Brazilian Real" },
        new CurrencyOption { Code = "CHF", Symbol = "CHF", Name = "Swiss Franc" },
        new CurrencyOption { Code = "AED", Symbol = "AED", Name = "UAE Dirham" },
        new CurrencyOption { Code = "SAR", Symbol = "SAR", Name = "Saudi Riyal" },
        new CurrencyOption { Code = "CUSTOM", Symbol = "¤", Name = "Custom Currency", IsCustom = true }
    };

    /// <summary>
    /// Formats a monetary cost with the given currency symbol and precision.
    /// Automatically detects whether the symbol should be prefixed with or without a space.
    /// </summary>
    public static string FormatCost(double amount, string currencySymbol = "$", int decimals = 2)
    {
        if (!double.IsFinite(amount))
        {
            amount = 0.0;
        }
        decimals = Math.Clamp(decimals, 0, 15);

        string symbol = string.IsNullOrWhiteSpace(currencySymbol) ? "$" : currencySymbol.Trim();
        string formattedNumber = amount.ToString($"N{decimals}", CultureInfo.InvariantCulture);

        // Single-character symbols like $, €, £, ¥, ₹ typically don't have spaces
        // Multi-character currency codes like Rs, AED, CHF, CA$ look best with a space
        if (symbol.Length > 1 && !symbol.EndsWith("$"))
        {
            return $"{symbol} {formattedNumber}";
        }

        return $"{symbol}{formattedNumber}";
    }

    /// <summary>
    /// Formats an electricity tariff rate (e.g. "$0.15/kWh" or "Rs 35.50/kWh").
    /// </summary>
    public static string FormatTariffRate(double rate, string currencySymbol = "$")
    {
        string formattedCost = FormatCost(rate, currencySymbol, 2);
        return $"{formattedCost}/kWh";
    }
}
