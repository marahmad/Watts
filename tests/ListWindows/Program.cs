using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

class Program
{
    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool BringWindowToTop(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    static void Main()
    {
        var procs = Process.GetProcessesByName("WrenoneWatts");
        if (procs.Length == 0)
        {
            Console.WriteLine("No WrenoneWatts process found!");
            return;
        }

        Console.WriteLine($"Looking for WrenoneWatts PID {procs[0].Id}...");
        int count = 0;
        EnumWindows((hWnd, lParam) =>
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            var sbTitle = new StringBuilder(256);
            var sbClass = new StringBuilder(256);
            GetWindowText(hWnd, sbTitle, 256);
            GetClassName(hWnd, sbClass, 256);
            bool vis = IsWindowVisible(hWnd);
            GetWindowRect(hWnd, out RECT r);

            string title = sbTitle.ToString();
            string cls = sbClass.ToString();

            if (pid == procs[0].Id || title.Contains("Wrenone", StringComparison.OrdinalIgnoreCase) || count < 10)
            {
                Console.WriteLine($"HWND: 0x{hWnd.ToInt64():X} | PID: {pid} | Class: '{cls}' | Title: '{title}' | Vis: {vis} | Rect: [{r.Left},{r.Top},{r.Right},{r.Bottom}]");
                count++;
            }
            return true;
        }, IntPtr.Zero);
    }
}
