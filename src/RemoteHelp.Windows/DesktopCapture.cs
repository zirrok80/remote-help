using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace RemoteHelp.Windows;

public static class DesktopCapture
{
    public static byte[] Primary()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        using var source = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(source))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        double scale = Math.Min(1, Math.Min(1280.0 / bounds.Width, 1080.0 / bounds.Height));
        using var output = new Bitmap(source, Math.Max(1, (int)(bounds.Width * scale)), Math.Max(1, (int)(bounds.Height * scale)));
        using var buffer = new MemoryStream();
        output.Save(buffer, ImageFormat.Jpeg);
        return buffer.ToArray();
    }
}
