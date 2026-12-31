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
            DrawTile(g, size);
            DrawSignal(g, size);
        }
        var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var output = Graphics.FromImage(result);
        output.InterpolationMode = InterpolationMode.HighQualityBicubic;
        output.PixelOffsetMode = PixelOffsetMode.Half;
        output.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, side, side, GraphicsUnit.Pixel);
        return result;
    }

    private static void DrawTile(Graphics g, int size)
    {
        float inset = size <= 24 ? 3 : 8;
        using var tile = Theme.Round(new RectangleF(inset, inset, 256 - 2 * inset, 256 - 2 * inset), 56);
        using var blue = new LinearGradientBrush(new Point(65, 0), new Point(189, 256), Color.Cyan, Color.Blue)
        {
            WrapMode = WrapMode.TileFlipXY,
            InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(38, 203, 255), Color.FromArgb(4, 122, 243),
                    Color.FromArgb(36, 69, 218), Color.FromArgb(52, 28, 170)],
                Positions = [0, .38f, .72f, 1]
            }
        };
        g.FillPath(blue, tile);
        if (size <= 24) return;

        // Two overlapping ribbons follow the edge of the tile, clear of the prompt.
        var state = g.Save();
        g.SetClip(tile);
        using var wave = new GraphicsPath();
        wave.AddBezier(0, 139, 76, 254, 186, 176, 256, 225);
        wave.AddLines([new Point(256, 256), new Point(0, 256)]);
        wave.CloseFigure();
        using var cyan = new LinearGradientBrush(new Point(8, 193), new Point(234, 242),
            Color.FromArgb(245, 37, 225, 255), Color.FromArgb(10, 42, 163, 255));
        cyan.WrapMode = WrapMode.TileFlipXY;
        g.FillPath(cyan, wave);
        wave.Reset();
        wave.AddBezier(0, 216, 94, 222, 179, 272, 256, 121);
        wave.AddLines([new Point(256, 256), new Point(0, 256)]);
        wave.CloseFigure();
        using var violet = new LinearGradientBrush(new Point(34, 239), new Point(247, 179),
            Color.FromArgb(65, 78, 61, 255), Color.FromArgb(205, 144, 124, 255));
        violet.WrapMode = WrapMode.TileFlipXY;
        g.FillPath(violet, wave);
        g.Restore(state);
        if (size >= 48)
        {
            using var rim = new Pen(Color.FromArgb(76, Color.White), 1.8f) { Alignment = PenAlignment.Inset };
            g.DrawPath(rim, tile);
        }
    }

    private static void DrawSignal(Graphics g, int size)
    {
        bool small = size <= 24;
        using var stroke = new Pen(Color.White, small ? 24 : 19)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        if (small)
        {
            g.DrawBezier(stroke, 44, 78, 93, 32, 163, 32, 212, 78);
            g.DrawBezier(stroke, 76, 113, 106, 85, 150, 85, 180, 113);
        }
        else
        {
            g.DrawBezier(stroke, 53, 83, 95, 43, 161, 43, 203, 83);
            g.DrawBezier(stroke, 81, 111, 108, 86, 148, 86, 175, 111);
        }
        int x = small ? 79 : 86, y = small ? 200 : 184;
        g.DrawLines(stroke, [new Point(x, 144), new Point(108, (144 + y) / 2), new Point(x, y)]);
        stroke.Color = Color.FromArgb(119, 248, 255);
        g.DrawLine(stroke, 138, y, 256 - x, y);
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
