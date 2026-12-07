using Microsoft.UI.Windowing;
using Windows.Graphics;
using Serilog;

namespace WrenoneWatts.Helpers;

public static class WindowPositionHelper
{
    public static void EnsureOnScreen(AppWindow appWindow, int defaultWidth = 1100, int defaultHeight = 750, int? savedX = null, int? savedY = null)
    {
        try
        {
            var primaryArea = DisplayArea.Primary;
            if (primaryArea == null)
            {
                Log.Warning("Primary DisplayArea is null, resizing to default.");
                appWindow.Resize(new SizeInt32(defaultWidth, defaultHeight));
                return;
            }

            var workArea = primaryArea.WorkArea;

            // Check if saved position is valid and visible on any display
            if (savedX.HasValue && savedY.HasValue && savedX.Value != -1 && savedY.Value != -1)
            {
                var point = new PointInt32(savedX.Value, savedY.Value);
                var displayArea = DisplayArea.GetFromPoint(point, DisplayAreaFallback.None);

                if (displayArea != null)
                {
                    // Check if at least 200x200 of the window is inside the work area
                    var targetWorkArea = displayArea.WorkArea;
                    bool isInside = savedX.Value >= targetWorkArea.X - (defaultWidth - 200) &&
                                    savedX.Value <= targetWorkArea.X + targetWorkArea.Width - 200 &&
                                    savedY.Value >= targetWorkArea.Y &&
                                    savedY.Value <= targetWorkArea.Y + targetWorkArea.Height - 100;

                    if (isInside)
                    {
                        Log.Information("Restoring window position to ({X}, {Y}) on display {DisplayId}", savedX.Value, savedY.Value, displayArea.DisplayId.Value);
                        appWindow.MoveAndResize(new RectInt32(savedX.Value, savedY.Value, defaultWidth, defaultHeight));
                        return;
                    }
                }
            }

            // Fallback: Center window on primary monitor
            int centerX = workArea.X + Math.Max(0, (workArea.Width - defaultWidth) / 2);
            int centerY = workArea.Y + Math.Max(0, (workArea.Height - defaultHeight) / 2);

            Log.Information("Centering window on primary monitor WorkArea ({W}x{H}) at ({X}, {Y})", workArea.Width, workArea.Height, centerX, centerY);
            appWindow.MoveAndResize(new RectInt32(centerX, centerY, defaultWidth, defaultHeight));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to apply window position safety bounds.");
            try
            {
                appWindow.Resize(new SizeInt32(defaultWidth, defaultHeight));
            }
            catch { }
        }
    }
}
