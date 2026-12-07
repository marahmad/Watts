using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using Serilog;

namespace WrenoneWatts.Helpers;

public static class ViewCaptureHelper
{
    private static readonly Color DarkBackdropColor = Color.FromArgb(255, 0x20, 0x20, 0x20);
    private static readonly Color LightBackdropColor = Color.FromArgb(255, 0xF3, 0xF3, 0xF3);

    public static async Task<bool> CaptureElementToFileAsync(UIElement element, string filePath, Color? backdropColor = null)
    {
        try
        {
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(element);

            if (rtb.PixelWidth <= 0 || rtb.PixelHeight <= 0)
            {
                Log.Warning("Skipped capturing empty render target ({Width}x{Height}) for {Path}",
                    rtb.PixelWidth, rtb.PixelHeight, filePath);
                return false;
            }

            var pixelBuffer = await rtb.GetPixelsAsync();
            byte[] pixels = pixelBuffer.ToArray();

            Color bg = backdropColor ?? (element is FrameworkElement fe && fe.ActualTheme == ElementTheme.Light
                ? LightBackdropColor
                : DarkBackdropColor);

            // Composite non-opaque BGRA8 premultiplied pixels over solid theme backdrop:
            // out = fg + bg * (1 - alpha)
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                if (a < 255)
                {
                    int invAlpha = 255 - a;
                    pixels[i]     = (byte)Math.Min(255, pixels[i]     + ((bg.B * invAlpha + 127) / 255));
                    pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + ((bg.G * invAlpha + 127) / 255));
                    pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + ((bg.R * invAlpha + 127) / 255));
                    pixels[i + 3] = 255;
                }
            }

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var randomAccessStream = fileStream.AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomAccessStream);
                encoder.SetPixelData(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    (uint)rtb.PixelWidth,
                    (uint)rtb.PixelHeight,
                    96.0,
                    96.0,
                    pixels);
                await encoder.FlushAsync();
            }

            Log.Information("Captured element screenshot to {Path} ({Width}x{Height}, {Bytes} bytes)",
                filePath, rtb.PixelWidth, rtb.PixelHeight, new FileInfo(filePath).Length);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to capture element screenshot to {Path}", filePath);
            return false;
        }
    }
}
