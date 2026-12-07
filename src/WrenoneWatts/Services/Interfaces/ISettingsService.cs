using WrenoneWatts.Models;

namespace WrenoneWatts.Services.Interfaces;

public interface ISettingsService
{
    AppSettings CurrentSettings { get; }
    void SaveSettings(AppSettings settings);
    event EventHandler<AppSettings>? SettingsChanged;
}
