namespace WrenoneWatts.Models;

/// <summary>
/// Represents a supported international or custom currency option.
/// </summary>
public class CurrencyOption
{
    public string Code { get; set; } = "USD";
    public string Symbol { get; set; } = "$";
    public string Name { get; set; } = "US Dollar";
    public bool IsCustom { get; set; } = false;

    public string DisplayText => IsCustom 
        ? $"Custom ({Symbol}) - User Defined" 
        : $"{Code} ({Symbol}) - {Name}";

    public override string ToString() => DisplayText;
}
