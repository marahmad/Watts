using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WrenoneWatts.Helpers;
using WrenoneWatts.Models;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using WinRT.Interop;

namespace WrenoneWatts.Views;

public sealed partial class CompactOverlayWindow : Window
{
    private readonly MetricAggregator _aggregator;
    private readonly IPowerService _powerService;
    private readonly ISettingsService? _settingsService;
    private readonly AppWindow? _appWindow;
    private volatile bool _isClosed;

    public bool SuppressPositionSaveOnClose { get; set; }

    public CompactOverlayWindow()
    {
        this.InitializeComponent();

        _aggregator = App.Services.GetRequiredService<MetricAggregator>();
        _powerService = App.Services.GetRequiredService<IPowerService>();
        _settingsService = App.Services.GetService<ISettingsService>();

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(DragRegion);
        }
        catch { }

        var hWnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow != null)
        {
            var settings = _settingsService?.CurrentSettings;
            int? posX = settings != null && double.IsFinite(settings.OverlayPositionX) && (int)Math.Round(settings.OverlayPositionX) != -1
                ? (int)Math.Round(settings.OverlayPositionX)
                : null;
            int? posY = settings != null && double.IsFinite(settings.OverlayPositionY) && (int)Math.Round(settings.OverlayPositionY) != -1
                ? (int)Math.Round(settings.OverlayPositionY)
                : null;

            WindowPositionHelper.EnsureOnScreen(_appWindow, 310, 465, posX, posY);

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = settings?.CompactOverlayAlwaysOnTop ?? true;
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.SetBorderAndTitleBar(true, false);
            }
        }

        if (_settingsService != null)
        {
            _settingsService.SettingsChanged += OnSettingsChanged;
            UpdatePsuQuickLabel(_settingsService.CurrentSettings);
        }

        if (_aggregator.LatestSnapshot != null)
        {
            ApplySnapshot(_aggregator.LatestSnapshot);
        }

        _aggregator.SnapshotAvailable += OnSnapshotAvailable;
        this.Closed += OnWindowClosed;
    }

    public void ApplyRequestedTheme(ElementTheme theme)
    {
        if (_isClosed) return;
        if (OverlayRootGrid != null)
        {
            OverlayRootGrid.RequestedTheme = theme;
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_isClosed) return;
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isClosed) return;
            ApplyRequestedTheme(App.ParseTheme(settings.Theme));
            if (_appWindow?.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = settings.CompactOverlayAlwaysOnTop;
            }
            UpdatePsuQuickLabel(settings);
            if (_aggregator.LatestSnapshot != null)
            {
                ApplySnapshot(_aggregator.LatestSnapshot);
            }
        });
    }

    private void UpdatePsuQuickLabel(AppSettings settings)
    {
        if (PsuQuickLabel == null) return;
        string code = settings.PsuRatingCode ?? "Gold";
        PsuQuickLabel.Text = code.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            ? $"{settings.PsuEfficiencyPercent:F0}%"
            : code;
    }

    private void OnQuickPsuSelect(object sender, RoutedEventArgs e)
    {
        if (_settingsService == null || sender is not MenuFlyoutItem item || item.Tag is not string tag)
            return;

        string[] parts = tag.Split(':');
        if (parts.Length != 2) return;

        string code = parts[0];
        if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double eff))
            return;

        var updated = _settingsService.CurrentSettings.Clone();
        updated.PsuRatingCode = code;
        updated.PsuEfficiencyPercent = eff;
        UpdatePsuQuickLabel(updated);

        if (!App.IsCaptureAutomationActive)
        {
            _settingsService.SaveSettings(updated);
        }
        ApplySnapshot(_powerService, updated);
    }

    private void ApplySnapshot(IPowerService powerService, AppSettings settings)
    {
        if (_aggregator.LatestSnapshot != null)
        {
            ApplySnapshot(_aggregator.LatestSnapshot, settings);
        }
    }

    private void OnSnapshotAvailable(object? sender, SystemSnapshot snapshot)
    {
        if (_isClosed) return;
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isClosed) return;
            ApplySnapshot(snapshot);
        });
    }

    private void ApplySnapshot(SystemSnapshot snapshot, AppSettings? overrideSettings = null)
    {
        double cpuPct = double.IsFinite(snapshot.Cpu.TotalUsagePercent) ? Math.Clamp(snapshot.Cpu.TotalUsagePercent, 0.0, 100.0) : 0.0;
        double cpuWatts = double.IsFinite(snapshot.Power.CpuWatts) ? Math.Max(0.0, snapshot.Power.CpuWatts) : 0.0;
        CpuRing.Value = cpuPct;
        CpuPercentText.Text = $"{cpuPct:F0}%";
        CpuDetailText.Text = $"{FormatHelper.FormatGhz(snapshot.Cpu.CurrentClockGhz)} · {cpuWatts:F1}W";

        double ramPct = double.IsFinite(snapshot.Memory.UsagePercent) ? Math.Clamp(snapshot.Memory.UsagePercent, 0.0, 100.0) : 0.0;
        RamRing.Value = ramPct;
        RamPercentText.Text = $"{ramPct:F0}%";
        RamDetailText.Text = $"{FormatHelper.FormatBytes(snapshot.Memory.UsedPhysicalBytes)} / {FormatHelper.FormatBytes(snapshot.Memory.TotalPhysicalBytes)}";

        double gpuPct = double.IsFinite(snapshot.Gpu.UtilizationPercent) ? Math.Clamp(snapshot.Gpu.UtilizationPercent, 0.0, 100.0) : 0.0;
        double gpuWatts = double.IsFinite(snapshot.Power.GpuWatts) ? Math.Max(0.0, snapshot.Power.GpuWatts) : 0.0;
        GpuRing.Value = gpuPct;
        GpuPercentText.Text = $"{gpuPct:F0}%";
        string gpuTemp = snapshot.Gpu.TemperatureCelsius.HasValue ? FormatHelper.FormatCelsius(snapshot.Gpu.TemperatureCelsius) : "GPU";
        GpuDetailText.Text = $"{gpuTemp} · {gpuWatts:F1}W";

        NetUploadText.Text = FormatHelper.FormatBytesPerSec(snapshot.Network.TotalBytesSentPerSec);
        NetDownloadText.Text = FormatHelper.FormatBytesPerSec(snapshot.Network.TotalBytesReceivedPerSec);

        double totalWatts = double.IsFinite(snapshot.Power.TotalSystemWatts) ? Math.Max(0.0, snapshot.Power.TotalSystemWatts) : 0.0;
        double maxWatts = double.IsFinite(snapshot.Power.TotalMaxWatts) ? Math.Max(100.0, snapshot.Power.TotalMaxWatts) : 100.0;
        PowerRing.Value = Math.Clamp((totalWatts / maxWatts) * 100.0, 0.0, 100.0);
        PowerPercentText.Text = $"{totalWatts:F0}W";

        double forecastWatts = double.IsFinite(snapshot.Power.RollingAverageWatts) && snapshot.Power.RollingAverageWatts > 0
            ? snapshot.Power.RollingAverageWatts
            : totalWatts;
        var activeSettings = overrideSettings ?? _settingsService?.CurrentSettings;
        double usageHours = activeSettings?.DailyUsageHours ?? 24.0;
        double tariffRate = _powerService.GetActiveTariff().RatePerKWh;
        var proj = PowerMathHelper.CalculateProjectedUsage(totalWatts, forecastWatts, usageHours, tariffRate, activeSettings, DateTime.Now, 0.0);
        string hTag = PowerMathHelper.FormatHoursCompact(usageHours);
        string symbol = activeSettings?.CurrencySymbol ?? "$";
        PowerDetailText.Text = $"{CurrencyHelper.FormatCost(proj.DailyCost, symbol, 2)}/d ({hTag})";
    }

    private void OnCloseOverlayClick(object sender, RoutedEventArgs e)
    {
        this.Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _aggregator.SnapshotAvailable -= OnSnapshotAvailable;
        if (_settingsService != null)
        {
            _settingsService.SettingsChanged -= OnSettingsChanged;
            if (_appWindow != null && !App.IsCaptureAutomationActive && !SuppressPositionSaveOnClose)
            {
                try
                {
                    var pos = _appWindow.Position;
                    var cur = _settingsService.CurrentSettings;
                    if ((int)Math.Round(cur.OverlayPositionX) != pos.X ||
                        (int)Math.Round(cur.OverlayPositionY) != pos.Y)
                    {
                        cur.OverlayPositionX = pos.X;
                        cur.OverlayPositionY = pos.Y;
                        _settingsService.SaveSettings(cur);
                    }
                }
                catch { }
            }
        }
    }
}
