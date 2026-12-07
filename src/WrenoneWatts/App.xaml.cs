using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using WrenoneWatts.Services;
using WrenoneWatts.Services.Interfaces;
using WrenoneWatts.ViewModels;
using Serilog;

namespace WrenoneWatts;

public partial class App : Application
{
    private MainWindow? _window;

    public static IServiceProvider Services { get; private set; } = null!;
    public static MainWindow? MainAppWindow { get; private set; }
    public static bool IsCaptureAutomationActive { get; private set; }

    public App()
    {
        InitializeLogging();
        Log.Information("=== Wrenone Watts Initializing ===");

        UnhandledException += (sender, e) =>
        {
            Log.Error(e.Exception, "Unhandled XAML exception: {Message}", e.Message);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "AppDomain unhandled exception");
            Log.CloseAndFlush();
        };

        try
        {
            ConfigureServices();
            Log.Information("Services configured successfully.");
            InitializeComponent();
            Log.Information("App.InitializeComponent() completed.");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "FATAL: Exception in App constructor");
            Log.CloseAndFlush();
            throw;
        }
    }

    private static void InitializeLogging()
    {
        string logFolder = WrenoneWatts.Helpers.AppDataPaths.GetLogsDirectory();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                Path.Combine(logFolder, "wrenone-watts-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                buffered: false)
            .CreateLogger();
    }

    private static void ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(dispose: true);
        });

        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IHardwareMonitorBridge, HardwareMonitorBridge>();
        services.AddSingleton<ICpuService, CpuService>();
        services.AddSingleton<IMemoryService, MemoryService>();
        services.AddSingleton<IGpuService, GpuService>();
        services.AddSingleton<IDiskService, DiskService>();
        services.AddSingleton<INetworkService, NetworkService>();
        services.AddSingleton<IProcessService, ProcessService>();
        services.AddSingleton<IDatabaseService, DatabaseService>();
        services.AddSingleton<IPowerService, PowerService>();
        services.AddSingleton<ISmartPlugService, SmartPlugService>();
        services.AddSingleton<IBatteryService, BatteryService>();

        services.AddSingleton<MetricAggregator>();

        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<AnalyticsViewModel>();
        services.AddSingleton<CpuViewModel>();
        services.AddSingleton<MemoryViewModel>();
        services.AddSingleton<GpuViewModel>();
        services.AddSingleton<DiskViewModel>();
        services.AddSingleton<NetworkViewModel>();
        services.AddSingleton<ProcessesViewModel>();
        services.AddSingleton<SettingsViewModel>();

        Services = services.BuildServiceProvider();
    }

    public static ElementTheme ParseTheme(string? themeName) =>
        themeName?.Trim().ToUpperInvariant() switch
        {
            "LIGHT" => ElementTheme.Light,
            "DARK" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

    public static void ApplyThemeToAllWindows(string? themeName)
    {
        var theme = ParseTheme(themeName);
        MainAppWindow?.ApplyRequestedTheme(theme);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Log.Information("OnLaunched started.");
            var settingsService = Services.GetRequiredService<ISettingsService>();
            var settings = settingsService.CurrentSettings;
            Log.Information("Settings loaded: Theme={Theme}, StartMinimizedToTray={StartMinimizedToTray}, PollingIntervalMs={PollingIntervalMs}",
                settings.Theme, settings.StartMinimizedToTray, settings.PollingIntervalMs);

            bool isCaptureMode = Environment.GetCommandLineArgs()
                .Any(a => string.Equals(a, "--capture-all-views", StringComparison.OrdinalIgnoreCase));
            IsCaptureAutomationActive = isCaptureMode;
            WrenoneWatts.Services.SettingsService.IsCaptureAutomationActive = isCaptureMode;

            _window = new MainWindow();
            MainAppWindow = _window;
            _window.ApplyRequestedTheme(ParseTheme(settings.Theme));
            Log.Information("MainWindow constructed.");

            if (settings.StartMinimizedToTray && !isCaptureMode)
            {
                _window.InitializeTrayIcon();
                Log.Information("Starting Wrenone Watts minimized to system tray.");
            }
            else
            {
                _window.Activate();
                Log.Information("MainWindow activated successfully.");
            }
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "FATAL: Exception in OnLaunched");
            Log.CloseAndFlush();
            throw;
        }
    }

    public static void ShutdownServices()
    {
        try
        {
            Log.Information("=== Wrenone Watts Shutdown Cleanly ===");
            if (Services is IDisposable disposable)
            {
                disposable.Dispose();
            }
            Log.CloseAndFlush();
        }
        catch { }
    }
}
