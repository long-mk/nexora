using System;
using System.IO;
using System.Text.Json;
using System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace Nexora.App;

/// Captures the primary screen to a PNG under the app data folder and records it in the core.
public static class ScreenCapture
{
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "screenshots");

    public static string? CapturePrimary()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            using var bmp = new Bitmap(b.Width, b.Height, DrawingImaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
            string file = Path.Combine(Dir, $"shot_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            bmp.Save(file, DrawingImaging.ImageFormat.Png);
            CoreNative.Call("screenshots.add", JsonSerializer.Serialize(new { path = file }));
            return file;
        }
        catch
        {
            return null;
        }
    }
}
