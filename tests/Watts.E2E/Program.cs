using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Watts.E2E;

class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    private static string GetName(AutomationElement e) => e.Properties.Name.ValueOrDefault ?? string.Empty;
    private static string GetAutomationId(AutomationElement e) => e.Properties.AutomationId.ValueOrDefault ?? string.Empty;
    private static string GetHelpText(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? string.Empty;

    private static void ActivateElement(AutomationElement element)
    {
        if (element.Patterns.ScrollItem.IsSupported)
        {
            try { element.Patterns.ScrollItem.Pattern.ScrollIntoView(); } catch { }
        }
        if (element.Patterns.Invoke.IsSupported)
        {
            element.Patterns.Invoke.Pattern.Invoke();
            return;
        }
        if (element.Patterns.SelectionItem.IsSupported)
        {
            element.Patterns.SelectionItem.Pattern.Select();
            return;
        }
        element.Click();
    }

    static int Main(string[] args)
    {
        Console.WriteLine("=== Watts Settings & Currency Verification Test ===");

        string repoRoot = ResolveRepoRoot();
        string? envArtifacts = Environment.GetEnvironmentVariable("WATTS_TEST_ARTIFACTS_DIR");
        string artifactsDir = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
            ? args[0]
            : (!string.IsNullOrWhiteSpace(envArtifacts) ? envArtifacts : Path.Combine(repoRoot, "TestResults", "e2e"));
        Directory.CreateDirectory(artifactsDir);

        string settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Watts",
            "settings.json");
        bool settingsExisted = File.Exists(settingsPath);
        byte[]? settingsBackup = settingsExisted ? File.ReadAllBytes(settingsPath) : null;

        using var automation = new UIA3Automation();

        var processes = Process.GetProcessesByName("Watts");
        FlaUI.Core.Application? app = null;
        bool launchedByTest = false;
        if (processes.Length > 0)
        {
            Console.WriteLine($"Attaching to running Watts process PID: {processes[0].Id}");
            app = FlaUI.Core.Application.Attach(processes[0]);
        }
        else
        {
            string? envExe = Environment.GetEnvironmentVariable("WATTS_EXE_PATH");
            string exePath = !string.IsNullOrWhiteSpace(envExe)
                ? envExe
                : Path.Combine(repoRoot, "publish", "win-x64", "Watts.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine($"ERROR: Watts executable not found at {exePath}");
                return 1;
            }
            Console.WriteLine($"Launching {exePath}...");
            app = FlaUI.Core.Application.Launch(exePath);
            launchedByTest = true;
            Thread.Sleep(2500);
        }

        try
        {
            Window? mainWindow = null;
            for (int i = 0; i < 15; i++)
            {
                IntPtr foundHwnd = IntPtr.Zero;
                EnumWindows((hWnd, lParam) =>
                {
                    GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid == app.ProcessId)
                    {
                        GetWindowRect(hWnd, out RECT r);
                        if (r.Right - r.Left > 400 && r.Bottom - r.Top > 300)
                        {
                            foundHwnd = hWnd;
                            return false;
                        }
                    }
                    return true;
                }, IntPtr.Zero);

                if (foundHwnd != IntPtr.Zero)
                {
                    ShowWindow(foundHwnd, 9);
                    ShowWindow(foundHwnd, 5);
                    BringWindowToTop(foundHwnd);
                    SetForegroundWindow(foundHwnd);
                    var elem = automation.FromHandle(foundHwnd);
                    if (elem != null)
                    {
                        mainWindow = elem.AsWindow();
                        break;
                    }
                }
                Thread.Sleep(1000);
            }

            if (mainWindow == null)
            {
                Console.WriteLine("ERROR: Could not find Watts main window.");
                return 1;
            }

            string windowTitle = GetName(mainWindow);
            Console.WriteLine($"Found window: '{windowTitle}' ({mainWindow.BoundingRectangle})");
            if (!windowTitle.Contains("Watts", StringComparison.Ordinal))
            {
                Console.WriteLine($"ERROR: Unexpected window title '{windowTitle}'.");
                return 1;
            }

            SetForegroundWindow(mainWindow.Properties.NativeWindowHandle.Value);

            // Wait for WinUI 3 XAML visual tree (DesktopChildSiteBridge) to hydrate
            AutomationElement[] allElements = Array.Empty<AutomationElement>();
            AutomationElement? settingsItem = null;
            for (int w = 0; w < 20; w++)
            {
                allElements = mainWindow.FindAllDescendants();
                settingsItem = allElements.FirstOrDefault(e =>
                    string.Equals(GetName(e), "Settings", StringComparison.Ordinal) ||
                    string.Equals(GetAutomationId(e), "settings", StringComparison.OrdinalIgnoreCase));
                if (settingsItem != null)
                {
                    break;
                }
                Thread.Sleep(500);
            }

            // 1. Capture Initial Dashboard
            CaptureElement(mainWindow, Path.Combine(artifactsDir, "verified_01_dashboard.png"));
            Console.WriteLine("[Step 1] Initial Dashboard captured.");

            // 2. Find and Click Settings
            Console.WriteLine("[Step 2] Finding 'Settings' navigation item...");
            if (settingsItem == null)
            {
                Console.WriteLine($"ERROR: Could not find Settings navigation item (descendants={allElements.Length}).");
                foreach (var el in allElements.Take(25))
                {
                    Console.WriteLine($"  Element: Name='{GetName(el)}', Id='{GetAutomationId(el)}', Type={el.ControlType}");
                }
                return 1;
            }

            Console.WriteLine($"Found Settings item! ControlType: {settingsItem.ControlType}, Bounds: {settingsItem.BoundingRectangle}");
            ActivateElement(settingsItem);
            Console.WriteLine("Activated Settings navigation item.");
            Thread.Sleep(2000);

            // 3. Verify Settings Page loaded + AppVersion in About section
            allElements = mainWindow.FindAllDescendants();
            var tariffHeader = allElements.FirstOrDefault(e =>
            {
                string name = GetName(e);
                return name.Contains("Power & Electricity Tariff", StringComparison.Ordinal) ||
                       name.Contains("Electricity Tariff Rate", StringComparison.Ordinal);
            });
            if (tariffHeader == null)
            {
                Console.WriteLine("ERROR: Could not find tariff header text on Settings page.");
                return 1;
            }
            Console.WriteLine($"SUCCESS: Navigated to Settings Page! Found section: '{GetName(tariffHeader)}'");

            const string expectedAppVersion = "Version 2.1.0 — Silicon RAPL, Smart Plug & Analytics Edition";
            var aboutVersion = allElements.FirstOrDefault(e =>
                string.Equals(GetName(e), expectedAppVersion, StringComparison.Ordinal));
            if (aboutVersion == null)
            {
                var scrollViewer = allElements.FirstOrDefault(e =>
                    string.Equals(GetAutomationId(e), "SettingsScrollViewer", StringComparison.Ordinal) ||
                    (e.ControlType == ControlType.Pane && e.Patterns.Scroll.IsSupported));
                if (scrollViewer != null && scrollViewer.Patterns.Scroll.IsSupported)
                {
                    scrollViewer.Patterns.Scroll.Pattern.SetScrollPercent(0, 100);
                    Thread.Sleep(500);
                    allElements = mainWindow.FindAllDescendants();
                    aboutVersion = allElements.FirstOrDefault(e =>
                        string.Equals(GetName(e), expectedAppVersion, StringComparison.Ordinal));
                }
            }

            if (aboutVersion == null)
            {
                Console.WriteLine($"ERROR: Could not verify AppVersion text '{expectedAppVersion}' in Settings About section.");
                return 1;
            }
            Console.WriteLine($"SUCCESS: Verified Settings About AppVersion: '{GetName(aboutVersion)}'");

            // Capture Settings Page
            CaptureElement(mainWindow, Path.Combine(artifactsDir, "verified_02_settings.png"));
            Console.WriteLine("[Step 3] Settings page captured.");

            // 4. Test Currency Selection & Rate Controls
            Console.WriteLine("[Step 4] Inspecting Currency and Rate controls...");
            var comboBoxes = mainWindow.FindAllDescendants(cf => cf.ByControlType(ControlType.ComboBox));
            Console.WriteLine($"Found {comboBoxes.Length} ComboBox controls.");
            if (comboBoxes.Length > 0)
            {
                var currencyCombo = comboBoxes[0].AsComboBox();
                string selected = currencyCombo.SelectedItem != null ? GetName(currencyCombo.SelectedItem) : "none";
                Console.WriteLine($"Current Currency selection: '{selected}'");
            }

            // Find rate stepper buttons
            var stepButtons = mainWindow.FindAllDescendants(cf => cf.ByControlType(ControlType.Button));
            var plusSmallBtn = stepButtons.FirstOrDefault(b =>
                GetName(b) == "+0.01" || GetHelpText(b).Contains("Increase by 0.01", StringComparison.Ordinal));
            if (plusSmallBtn != null)
            {
                Console.WriteLine("Found '+0.01' stepper button. Invoking 5 times...");
                for (int i = 0; i < 5; i++)
                {
                    ActivateElement(plusSmallBtn);
                    Thread.Sleep(100);
                }
            }

            var plusLargeBtn = stepButtons.FirstOrDefault(b =>
                GetName(b) == "+1" || GetHelpText(b).Contains("Increase by 1.0", StringComparison.Ordinal));
            if (plusLargeBtn != null)
            {
                Console.WriteLine("Found '+1' stepper button. Invoking once...");
                ActivateElement(plusLargeBtn);
                Thread.Sleep(200);
            }

            // Find Save Changes button
            var saveBtn = stepButtons.FirstOrDefault(b => GetName(b) == "Save Changes");
            if (saveBtn == null)
            {
                Console.WriteLine("ERROR: 'Save Changes' button not found.");
                return 1;
            }

            Console.WriteLine("Found 'Save Changes' button! Invoking Save...");
            ActivateElement(saveBtn);
            Thread.Sleep(1000);

            // Capture Settings after changes
            CaptureElement(mainWindow, Path.Combine(artifactsDir, "verified_03_settings_saved.png"));
            Console.WriteLine("[Step 5] Settings saved screenshot captured.");

            // 5. Navigate back to Dashboard to confirm live reflection
            Console.WriteLine("[Step 6] Navigating back to Dashboard...");
            allElements = mainWindow.FindAllDescendants();
            var dashboardItem = allElements.FirstOrDefault(e =>
                string.Equals(GetName(e), "Dashboard", StringComparison.Ordinal) ||
                string.Equals(GetAutomationId(e), "dashboard", StringComparison.OrdinalIgnoreCase));
            if (dashboardItem == null)
            {
                Console.WriteLine("ERROR: Could not find Dashboard navigation item.");
                return 1;
            }

            ActivateElement(dashboardItem);
            Console.WriteLine("Activated Dashboard navigation item.");
            Thread.Sleep(2000);
            CaptureElement(mainWindow, Path.Combine(artifactsDir, "verified_04_dashboard_updated.png"));
            Console.WriteLine("[Step 7] Updated Dashboard captured.");

            Console.WriteLine("=== All verification steps completed successfully! ===");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Exception during verification: {ex}");
            return 1;
        }
        finally
        {
            if (launchedByTest && app != null)
            {
                try
                {
                    if (!app.HasExited)
                    {
                        int pid = app.ProcessId;
                        app.Kill();
                        try
                        {
                            using var proc = Process.GetProcessById(pid);
                            proc.WaitForExit(3000);
                        }
                        catch { }
                    }
                }
                catch { }
                app.Dispose();
            }

            try
            {
                if (settingsBackup != null)
                {
                    string? dir = Path.GetDirectoryName(settingsPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(settingsPath, settingsBackup);
                    Console.WriteLine($"Restored original settings.json ({settingsBackup.Length} bytes).");
                }
                else if (!settingsExisted && File.Exists(settingsPath))
                {
                    File.Delete(settingsPath);
                    Console.WriteLine("Removed temporary settings.json created during E2E test.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"WARNING: Failed restoring settings.json: {ex.Message}");
            }
        }
    }

    private static bool IsMostlyBlack(Bitmap bmp)
    {
        int stepX = Math.Max(1, bmp.Width / 20);
        int stepY = Math.Max(1, bmp.Height / 20);
        for (int y = 0; y < bmp.Height; y += stepY)
        {
            for (int x = 0; x < bmp.Width; x += stepX)
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 4 || c.G > 4 || c.B > 4)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static void CaptureElement(AutomationElement element, string filePath)
    {
        try
        {
            using var image = FlaUI.Core.Capturing.Capture.Element(element);
            if (!IsMostlyBlack(image.Bitmap))
            {
                image.ToFile(filePath);
                Console.WriteLine($"Saved screenshot to: {filePath} ({new FileInfo(filePath).Length} bytes)");
                return;
            }
            Console.WriteLine("Capture.Element returned black pixels (likely non-interactive session); falling back to PrintWindow...");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Capture.Element failed ({ex.Message}). Falling back to PrintWindow...");
        }

        try
        {
            IntPtr hWnd = element.Properties.NativeWindowHandle.Value;
            var rect = element.BoundingRectangle;
            using var bmp = new Bitmap(Math.Max(1, (int)rect.Width), Math.Max(1, (int)rect.Height));
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                PrintWindow(hWnd, hdc, 2);
                g.ReleaseHdc(hdc);
            }
            bmp.Save(filePath, ImageFormat.Png);
            Console.WriteLine($"Saved PrintWindow screenshot to: {filePath} ({new FileInfo(filePath).Length} bytes)");
        }
        catch (Exception ex2)
        {
            Console.WriteLine($"PrintWindow also failed: {ex2.Message}");
        }
    }

    private static string ResolveRepoRoot()
    {
        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Watts.sln")) ||
                    File.Exists(Path.Combine(dir.FullName, "publish", "win-x64", "Watts.exe")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }
        return Environment.CurrentDirectory;
    }
}
