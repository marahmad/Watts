namespace WrenoneWatts.Models;

public class PsuRatingOption
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double EfficiencyPercent { get; set; }
    public string EfficiencyBadge { get; set; } = string.Empty;
    public string BadgeColorHex { get; set; } = "#00D4AA";
    public string Description { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public bool IsPopular { get; set; }
    public bool IsSelected { get; set; }

    public string DisplayText => $"{Name} ({EfficiencyPercent:F0}%)";
}
