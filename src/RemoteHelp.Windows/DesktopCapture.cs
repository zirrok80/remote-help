using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RemoteHelp.Windows;

public sealed class DesktopCapture : IDisposable
{
    private readonly Rectangle bounds = Screen.PrimaryScreen!.Bounds;
    private readonly Bitmap source;
    private readonly Bitmap output;
    private readonly ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().Single(c => c.FormatID == ImageFormat.Jpeg.Guid);
    private readonly EncoderParameters quality = new(1);
    private int[] previous, current;
    private bool initial = true;

    public DesktopCapture()
    {
        double scale = Math.Min(1, Math.Min(1920.0 / bounds.Width, 1080.0 / bounds.Height));
        source = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        output = scale == 1 ? source : new Bitmap(Math.Max(1, (int)(bounds.Width * scale)),
            Math.Max(1, (int)(bounds.Height * scale)), PixelFormat.Format32bppRgb);
        previous = new int[output.Width * output.Height];
        current = new int[previous.Length];
        quality.Param[0] = new EncoderParameter(Encoder.Quality, 88L);
    }

    public byte[] Primary()
    {
        if (Screen.PrimaryScreen?.Bounds != bounds) throw new IOException("Anzeige geändert.");
        using (var graphics = Graphics.FromImage(source))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        if (output != source)
        {
            using var graphics = Graphics.FromImage(output);
            graphics.DrawImage(source, new Rectangle(Point.Empty, output.Size));
        }
        return Encode(output);
    }

    internal byte[] Encode(Bitmap image)
    {
        if (image.Size != output.Size) throw new ArgumentException(nameof(image));
        var full = new Rectangle(Point.Empty, image.Size);
        var data = image.LockBits(full, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try { Marshal.Copy(data.Scan0, current, 0, current.Length); }
        finally { image.UnlockBits(data); }
        var area = initial ? full : Changes(image.Width, image.Height);
        initial = false;
        (previous, current) = (current, previous);
        if (area.IsEmpty) return [];

        using var buffer = new MemoryStream();
        using var patch = area == full ? null : image.Clone(area, PixelFormat.Format32bppRgb);
        bool lossless = area.Width * area.Height <= 120000;
        Span<byte> header = stackalloc byte[5];
        header[0] = lossless ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(header[1..], (ushort)area.X);
        BinaryPrimitives.WriteUInt16BigEndian(header[3..], (ushort)area.Y);

        if (lossless) (patch ?? image).Save(buffer, ImageFormat.Png);
        else (patch ?? image).Save(buffer, jpeg, quality);
        byte[] packet = new byte[5 + buffer.Length];
        header.CopyTo(packet);
        buffer.GetBuffer().AsSpan(0, (int)buffer.Length).CopyTo(packet.AsSpan(5));
        return packet;
    }

    private Rectangle Changes(int width, int height)
    {
        int left = width, top = height, right = 0, bottom = 0;
        for (int y = 0; y < height; y++)
        {
            var row = current.AsSpan(y * width, width);
            var old = previous.AsSpan(y * width, width);
            if (row.SequenceEqual(old)) continue;
            top = Math.Min(top, y);
            bottom = y + 1;
            for (int x = 0; x < left; x++)
                if (row[x] != old[x]) { left = x; break; }
            for (int x = width - 1; x >= right; x--)
                if (row[x] != old[x]) { right = x + 1; break; }
        }
        if (bottom == 0) return Rectangle.Empty;
        return Rectangle.FromLTRB(left & ~15, top & ~15, Math.Min(width, (right + 15) & ~15),
            Math.Min(height, (bottom + 15) & ~15));
    }

    public void Dispose()
    {
        quality.Dispose();
        if (output != source) output.Dispose();
        source.Dispose();
    }
}
