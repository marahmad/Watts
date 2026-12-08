using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Watts.Helpers;
using Watts.Models;
using Watts.Services.Interfaces;
using Watts.Views;
using Windows.UI;

namespace Watts;

public sealed partial class MainWindow : Window
{
    private CompactOverlayWindow? _overlayWindow;
    private readonly ISettingsService? _settingsService;
    private readonly bool _isMicaSupported;
    private bool _isExiting;
    private volatile bool _resourcesCleanedUp;

    public ICommand OpenMainWindowCommand { get; }

    public MainWindow()
    {
        Serilog.Log.Information("MainWindow initializing...");
        OpenMainWindowCommand = new RelayCommand(BringToForeground);
        InitializeComponent();
        Serilog.Log.Information("MainWindow.InitializeComponent completed.");

        _isMicaSupported = MicaController.IsSupported();
        if (!_isMicaSupported)
        {
            this.SystemBackdrop = null;
            Serilog.Log.Information("Mica backdrop unsupported on this host; using solid theme fallback background.");
        }

        if (RootGrid != null)
        {
            RootGrid.ActualThemeChanged += OnRootGridActualThemeChanged;
        }

        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            if (AppWindow.TitleBar != null)
            {
                AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to customize TitleBar.");
        }

        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to set AppWindow icon.");
        }

        // Listen for live theme changes from SettingsService
        _settingsService = App.Services.GetService<ISettingsService>();
        if (_settingsService != null)
        {
            _settingsService.SettingsChanged += OnSettingsChanged;
        }

        this.Closed += OnMainWindowClosed;

        WindowPositionHelper.EnsureOnScreen(AppWindow, 1160, 800);

        NavFrame.Navigate(typeof(DashboardPage));
        Serilog.Log.Information("NavFrame navigated to DashboardPage.");

        var cmdArgs = Environment.GetCommandLineArgs();
        for (int i = 0; i < cmdArgs.Length; i++)
        {
            if (cmdArgs[i] == "--capture-all-views" && i + 1 < cmdArgs.Length)
            {
                string outputDir = cmdArgs[i + 1];
                Serilog.Log.Information("Automated capture mode requested. Output directory: {Dir}", outputDir);
                _ = Task.Run(() => RunCaptureAutomationAsync(outputDir));
                break;
            }
        }
    }

    public void InitializeTrayIcon()
    {
        try
        {
            TrayIcon?.ForceCreate(false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to force-create system tray icon.");
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings newSettings)
    {
        if (_isExiting) return;
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!_isExiting)
            {
                ApplyRequestedTheme(App.ParseTheme(newSettings.Theme));
            }
        });
    }

    private void OnRootGridActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateBackdropAndTitleBarColors();
    }

    public void ApplyRequestedTheme(ElementTheme theme)
    {
        if (RootGrid != null)
        {
            RootGrid.RequestedTheme = theme;
        }
        UpdateBackdropAndTitleBarColors();
        _overlayWindow?.ApplyRequestedTheme(theme);
    }

    private void UpdateBackdropAndTitleBarColors()
    {
        if (RootGrid == null) return;

        ElementTheme effectiveTheme = RootGrid.RequestedTheme == ElementTheme.Default
            ? RootGrid.ActualTheme
            : RootGrid.RequestedTheme;
        bool isLight = effectiveTheme == ElementTheme.Light;

        if (!_isMicaSupported)
        {
            RootGrid.Background = ResolveThemeBrush(
                "PulseBackdropFallbackBrush",
                isLight,
                Color.FromArgb(255, 0x20, 0x20, 0x20),
                Color.FromArgb(255, 0xF3, 0xF3, 0xF3));
        }
        else
        {
            RootGrid.Background = null;
        }

        try
        {
            if (AppWindowTitleBar.IsCustomizationSupported() && AppWindow.TitleBar != null)
            {
                var tb = AppWindow.TitleBar;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;

                if (isLight)
                {
                    tb.ButtonForegroundColor = Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
                    tb.ButtonHoverForegroundColor = Colors.Black;
                    tb.ButtonHoverBackgroundColor = Color.FromArgb(20, 0, 0, 0);
                    tb.ButtonPressedForegroundColor = Colors.Black;
                    tb.ButtonPressedBackgroundColor = Color.FromArgb(36, 0, 0, 0);
                    tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 0x70, 0x70, 0x70);
                }
                else
                {
                    tb.ButtonForegroundColor = Colors.White;
                    tb.ButtonHoverForegroundColor = Colors.White;
                    tb.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
                    tb.ButtonPressedForegroundColor = Colors.White;
                    tb.ButtonPressedBackgroundColor = Color.FromArgb(40, 255, 255, 255);
                    tb.ButtonInactiveForegroundColor = Color.FromArgb(255, 0x9B, 0x9B, 0x9B);
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Failed to update TitleBar caption button colors.");
        }
    }

    private static Brush ResolveThemeBrush(string key, bool isLight, Color darkFallback, Color lightFallback)
    {
        string themeKey = isLight ? "Light" : "Dark";
        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(key, out var brushObj) &&
            brushObj is Brush themeBrush)
        {
            return themeBrush;
        }
        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private Task<bool> EnqueueAsync(Action action)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (DispatcherQueue == null || !DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    private Task<bool> EnqueueAsync(Func<Task> asyncAction)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (DispatcherQueue == null || !DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await asyncAction();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    private async Task RunCaptureAutomationAsync(string outputDir)
    {
        ElementTheme originalTheme = App.ParseTheme(_settingsService?.CurrentSettings.Theme);
        try
        {
            Serilog.Log.Information("Starting automated view capture sequence...");
            Directory.CreateDirectory(outputDir);
            string lightDir = Path.Combine(outputDir, "light");
            Directory.CreateDirectory(lightDir);

            await EnqueueAsync(() => AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 1024)));
            await Task.Delay(3500);

            await CaptureThemeSuiteAsync(outputDir, ElementTheme.Dark, outputDir, copyLightDashboardToRoot: false);
            await CaptureThemeSuiteAsync(lightDir, ElementTheme.Light, outputDir, copyLightDashboardToRoot: true);

            // Restore original theme in memory (settings.json is never mutated by capture automation)
            await EnqueueAsync(() => ApplyRequestedTheme(originalTheme));
            await Task.Delay(300);

            Serilog.Log.Information("Automated capture sequence completed successfully!");
            await Task.Delay(300);

            if (DispatcherQueue == null || !DispatcherQueue.TryEnqueue(PerformExit))
            {
                Environment.Exit(0);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Fatal(ex, "Fatal error in RunCaptureAutomationAsync");
            DispatcherQueue?.TryEnqueue(PerformExit);
        }
    }

    private static async Task WaitForRenderTickAsync(int timeoutMs = 250)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, object args) => tcs.TrySetResult(true);
        CompositionTarget.Rendering += OnRendering;
        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    private async Task CaptureThemeSuiteAsync(string targetDir, ElementTheme theme, string rootOutputDir, bool copyLightDashboardToRoot)
    {
        var views = new (string Tag, Type PageType, string FileName)[]
        {
            ("dashboard", typeof(DashboardPage), "01_dashboard.png"),
            ("analytics", typeof(AnalyticsPage), "12_analytics.png"),
            ("cpu", typeof(CpuPage), "02_cpu.png"),
            ("memory", typeof(MemoryPage), "03_memory.png"),
            ("gpu", typeof(GpuPage), "04_gpu.png"),
            ("disk", typeof(DiskPage), "05_disk.png"),
            ("network", typeof(NetworkPage), "06_network.png"),
            ("processes", typeof(ProcessesPage), "07_processes.png"),
            ("settings", typeof(SettingsPage), "08_settings.png"),
        };

        await EnqueueAsync(async () =>
        {
            ApplyRequestedTheme(theme);
            if (this.Content is FrameworkElement fe)
            {
                fe.UpdateLayout();
            }
            await WaitForRenderTickAsync();
        });
        await Task.Delay(500);

        foreach (var view in views)
        {
            try
            {
                await EnqueueAsync(async () =>
                {
                    if (NavFrame.CurrentSourcePageType != view.PageType)
                    {
                        NavFrame.Navigate(view.PageType, null, new SuppressNavigationTransitionInfo());
                    }
                    if (NavFrame.Content is FrameworkElement pageFe && !pageFe.IsLoaded)
                    {
                        var loadedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        void OnLoaded(object sender, RoutedEventArgs e) => loadedTcs.TrySetResult(true);
                        pageFe.Loaded += OnLoaded;
                        try
                        {
                            await Task.WhenAny(loadedTcs.Task, Task.Delay(1000));
                        }
                        finally
                        {
                            pageFe.Loaded -= OnLoaded;
                        }
                    }
                    if (this.Content is FrameworkElement fe)
                    {
                        fe.UpdateLayout();
                    }
                    await WaitForRenderTickAsync();
                });

                await Task.Delay(1000);

                string filePath = Path.Combine(targetDir, view.FileName);
                await EnqueueAsync(async () =>
                {
                    if (this.Content is FrameworkElement fe)
                    {
                        fe.UpdateLayout();
                    }
                    await WaitForRenderTickAsync();
                    await ViewCaptureHelper.CaptureElementToFileAsync(this.Content, filePath);
                });

                if (copyLightDashboardToRoot && view.Tag == "dashboard" && File.Exists(filePath))
                {
                    File.Copy(filePath, Path.Combine(rootOutputDir, "09_dashboard_light.png"), overwrite: true);
                }

                if (view.Tag == "settings")
                {
                    await EnqueueAsync(async () =>
                    {
                        if (NavFrame.Content is SettingsPage settingsPage)
                        {
                            settingsPage.ScrollToTariffSection();
                        }
                        if (this.Content is FrameworkElement fe)
                        {
                            fe.UpdateLayout();
                        }
                        await WaitForRenderTickAsync();
                    });

                    await Task.Delay(700);

                    await EnqueueAsync(async () =>
                    {
                        if (this.Content is FrameworkElement fe)
                        {
                            fe.UpdateLayout();
                        }
                        await WaitForRenderTickAsync();
                        string tariffPath = Path.Combine(targetDir, "08_settings_tariff.png");
                        await ViewCaptureHelper.CaptureElementToFileAsync(this.Content, tariffPath);
                    });
                }

                await Task.Delay(250);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Failed capturing view {Tag} in {Theme}", view.Tag, theme);
            }
        }

        // Compact overlay capture
        try
        {
            await EnqueueAsync(async () =>
            {
                ShowCompactOverlay();
                _overlayWindow?.ApplyRequestedTheme(theme);
                if (_overlayWindow?.Content is FrameworkElement overlayFe)
                {
                    overlayFe.UpdateLayout();
                }
                await WaitForRenderTickAsync();
            });
            await Task.Delay(1200);

            await EnqueueAsync(async () =>
            {
                if (_overlayWindow != null)
                {
                    if (_overlayWindow.Content is FrameworkElement overlayFe)
                    {
                        overlayFe.UpdateLayout();
                    }
                    await WaitForRenderTickAsync();
                    if (_overlayWindow.Content is UIElement overlayContent)
                    {
                        string overlayPath = Path.Combine(targetDir, "10_compact_overlay.png");
                        await ViewCaptureHelper.CaptureElementToFileAsync(overlayContent, overlayPath);
                    }
                    _overlayWindow.SuppressPositionSaveOnClose = true;
                    _overlayWindow.Close();
                }
            });
            await Task.Delay(250);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed capturing compact overlay in {Theme}", theme);
        }

        // Calibration dialog capture (rendered in PopupRoot, captured directly on dialog)
        try
        {
            await EnqueueAsync(async () =>
            {
                if (NavFrame.CurrentSourcePageType != typeof(DashboardPage))
                {
                    NavFrame.Navigate(typeof(DashboardPage), null, new SuppressNavigationTransitionInfo());
                }
                if (this.Content is FrameworkElement fe)
                {
                    fe.UpdateLayout();
                }
                await WaitForRenderTickAsync();
            });
            await Task.Delay(500);

            await EnqueueAsync(async () =>
            {
                var xamlRoot = (this.Content as FrameworkElement)?.XamlRoot;
                if (xamlRoot == null) return;

                var powerService = App.Services.GetRequiredService<IPowerService>();
                var dbService = App.Services.GetRequiredService<IDatabaseService>();
                var dialog = new CalibrationDialog(powerService, dbService)
                {
                    XamlRoot = xamlRoot,
                    RequestedTheme = theme
                };

                var loadedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.Loaded += (_, _) => loadedTcs.TrySetResult(true);

                var showTask = dialog.ShowAsync().AsTask();
                await Task.WhenAny(loadedTcs.Task, Task.Delay(1500));
                await Task.Delay(350);
                dialog.UpdateLayout();
                await WaitForRenderTickAsync();

                string dialogPath = Path.Combine(targetDir, "11_calibration_dialog.png");
                await ViewCaptureHelper.CaptureElementToFileAsync(dialog, dialogPath);

                dialog.Hide();
                try
                {
                    await showTask;
                }
                catch { }
            });
            await Task.Delay(250);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed capturing calibration dialog in {Theme}", theme);
        }
    }

    private void BringToForeground()
    {
        AppWindow.Show();
        this.Activate();
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        if (NavFrame.CanGoBack)
        {
            NavFrame.GoBack();
        }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            NavigateToTag("settings");
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            if (tag == "overlay")
            {
                ShowCompactOverlay();
            }
            else
            {
                NavigateToTag(tag);
            }
        }
    }

    private void NavFrame_Navigated(object sender, NavigationEventArgs e)
    {
        string? tag = e.SourcePageType switch
        {
            Type t when t == typeof(DashboardPage) => "dashboard",
            Type t when t == typeof(AnalyticsPage) => "analytics",
            Type t when t == typeof(CpuPage) => "cpu",
            Type t when t == typeof(MemoryPage) => "memory",
            Type t when t == typeof(GpuPage) => "gpu",
            Type t when t == typeof(DiskPage) => "disk",
            Type t when t == typeof(NetworkPage) => "network",
            Type t when t == typeof(ProcessesPage) => "processes",
            Type t when t == typeof(SettingsPage) => "settings",
            _ => null
        };

        if (tag == null || NavView == null) return;

        var match = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .Concat(NavView.FooterMenuItems.OfType<NavigationViewItem>())
            .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase));

        if (match != null && !ReferenceEquals(NavView.SelectedItem, match))
        {
            NavView.SelectedItem = match;
        }
    }

    private void NavigateToTag(string tag)
    {
        Type? pageType = tag switch
        {
            "dashboard" => typeof(DashboardPage),
            "analytics" => typeof(AnalyticsPage),
            "cpu" => typeof(CpuPage),
            "memory" => typeof(MemoryPage),
            "gpu" => typeof(GpuPage),
            "disk" => typeof(DiskPage),
            "network" => typeof(NetworkPage),
            "processes" => typeof(ProcessesPage),
            "settings" => typeof(SettingsPage),
            _ => null
        };

        if (pageType != null && NavFrame.CurrentSourcePageType != pageType)
        {
            NavFrame.Navigate(pageType);
        }
    }

    public void ShowCompactOverlay()
    {
        if (_overlayWindow == null)
        {
            _overlayWindow = new CompactOverlayWindow();
            ElementTheme activeTheme = RootGrid != null
                ? RootGrid.RequestedTheme
                : App.ParseTheme(_settingsService?.CurrentSettings.Theme);
            _overlayWindow.ApplyRequestedTheme(activeTheme);
            _overlayWindow.Closed += (s, e) => _overlayWindow = null;
        }
        _overlayWindow.Activate();
    }

    private void OnOpenFromTrayClick(object sender, RoutedEventArgs e)
    {
        BringToForeground();
    }

    private void OnOpenOverlayClick(object sender, RoutedEventArgs e)
    {
        ShowCompactOverlay();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        PerformExit();
    }

    private void CleanupResourcesForExit()
    {
        if (_resourcesCleanedUp) return;
        _resourcesCleanedUp = true;

        if (_settingsService != null)
        {
            _settingsService.SettingsChanged -= OnSettingsChanged;
        }
        try
        {
            if (RootGrid != null)
            {
                RootGrid.ActualThemeChanged -= OnRootGridActualThemeChanged;
            }
        }
        catch { }

        try { TrayIcon?.Dispose(); } catch { }

        if (_overlayWindow != null)
        {
            try
            {
                _overlayWindow.SuppressPositionSaveOnClose = true;
                _overlayWindow.Close();
            }
            catch { }
            _overlayWindow = null;
        }

        App.ShutdownServices();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _isExiting = true;
        CleanupResourcesForExit();
    }

    private void PerformExit()
    {
        if (_isExiting) return;
        _isExiting = true;

        try { TrayIcon?.Dispose(); } catch { }

        if (_overlayWindow != null)
        {
            try
            {
                _overlayWindow.SuppressPositionSaveOnClose = true;
                _overlayWindow.Close();
            }
            catch { }
            _overlayWindow = null;
        }

        this.Close();

        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            CleanupResourcesForExit();
            Environment.Exit(0);
        });
    }
}
