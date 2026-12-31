using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AdbWifi.App;

internal static class AppArtwork
{
    private static Bitmap Bitmap(int size)
    {
        // Render at an integer multiple so small sizes have smooth, transparent edges.
        int side = size * (size <= 64 ? 8 : 3);
        using var source = new Bitmap(side, side, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(source))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.ScaleTransform(side / 256f, side / 256f);
            g.TranslateTransform(128, 128);
            g.ScaleTransform(size <= 24 ? 1.95f : 1.7f, 1.36f);
            g.TranslateTransform(-101, -114);
            DrawPhone(g, Color.FromArgb(0, 135, 235), size);
        }
        var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var output = Graphics.FromImage(result);
        output.InterpolationMode = InterpolationMode.HighQualityBicubic;
        output.PixelOffsetMode = PixelOffsetMode.Half;
        output.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, side, side, GraphicsUnit.Pixel);
        return result;
    }

    // Same 200 × 230 illustration as the device card, without its connection badge.
    internal static void DrawPhone(Graphics g, Color accent, int iconSize = 0)
    {
        bool small = iconSize is > 0 and <= 24;
        using var body = Theme.Round(new RectangleF(56, 25, 90, 178), 17);
        using (var shell = new SolidBrush(Color.FromArgb(28, 36, 49))) g.FillPath(shell, body);
        using (var rim = new Pen(Color.FromArgb(119, 137, 158), 1.4f)) g.DrawPath(rim, body);
        using var screen = Theme.Round(new RectangleF(61, 30, 80, 168), 13);
        using (var fill = new LinearGradientBrush(new Point(66, 30), new Point(138, 198),
            Theme.Blend(accent, Color.White, iconSize == 0 ? .38f : .24f),
            Theme.Blend(accent, Color.FromArgb(16, 25, 66), iconSize == 0 ? .86f : .68f))) g.FillPath(fill, screen);
        var clipped = g.Save();
        g.SetClip(screen, CombineMode.Intersect);
        using (var wave = new SolidBrush(Color.FromArgb(60, 8, 28, 75)))
        {
            g.FillEllipse(wave, 9, 122, 132, 124);
            g.FillEllipse(wave, 88, 136, 109, 100);
        }
        g.Restore(clipped);
        if (!small)
        {
            using var lens = new SolidBrush(Color.FromArgb(21, 33, 49));
            float height = iconSize == 0 ? 6 : 7.5f;
            g.FillEllipse(lens, 98, 37 - height / 2, 6, height);
        }
        if (iconSize == 0)
        {
            using var wifi = new Pen(Color.White, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(wifi, 77, 85, 48, 45, 222, 96);
            g.DrawArc(wifi, 85, 97, 32, 29, 222, 96);
            g.FillEllipse(Brushes.White, 98, 118, 6, 6);
        }
        else
        {
            // Keep both arcs and the dot distinct down to a 16 px tray icon.
            using var wifi = new Pen(Color.White, small ? 10 : 7) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawBezier(wifi, 72, 94, 88, 73, 114, 73, 130, 94);
            g.DrawBezier(wifi, 85, 112, 94, 100, 108, 100, 117, 112);
            float radiusY = small ? 8 : 6.25f;
            g.FillEllipse(Brushes.White, 96, 132 - radiusY, 10, 2 * radiusY);
        }
        float barHeight = iconSize == 0 ? 2 : small ? 6 : 3;
        g.FillRoundedRectangle(Brushes.White, new RectangleF(86, 191 - barHeight / 2, 30, barHeight), barHeight / 2);
    }

    private static byte[] IconBytes()
    {
        int[] sizes = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256];
        var frames = sizes.Select(size => { using var bitmap = Bitmap(size); using var data = new MemoryStream(); bitmap.Save(data, ImageFormat.Png); return data.ToArray(); }).ToArray();
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
        int offset = 6 + sizes.Length * 16;
        for (int n = 0; n < sizes.Length; n++)
        {
            writer.Write((byte)(sizes[n] == 256 ? 0 : sizes[n])); writer.Write((byte)(sizes[n] == 256 ? 0 : sizes[n]));
            writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(frames[n].Length); writer.Write(offset); offset += frames[n].Length;
        }
        foreach (var frame in frames) writer.Write(frame);
        return output.ToArray();
    }
    // Share the pre-rendered frames with the executable instead of rasterizing at startup.
    internal static Icon Icon(int size = 32)
    {
        using var stream = typeof(AppArtwork).Assembly.GetManifestResourceStream("AdbWifi.AppIcon.ico")!;
        using var icon = new Icon(stream, size, size);
        return (Icon)icon.Clone();
    }

    internal static void Export(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "AppIcon.ico"), IconBytes());
        using var image = Bitmap(256); image.Save(Path.Combine(directory, "AppIcon.png"), ImageFormat.Png);
    }
}
