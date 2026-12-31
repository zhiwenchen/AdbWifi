using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AdbWifi.App;

// GDI text can zero out alpha in an extended frame. Composite a dirty control in
// premultiplied BGRA and transfer it once, preserving antialiased glyph edges.
internal sealed class GlassPaint : IDisposable
{
    private readonly Bitmap? buffer;
    private readonly Graphics target;
    internal Graphics Canvas { get; }

    internal GlassPaint(Control control, Graphics target)
    {
        this.target = target;
        Canvas = target;
        if (control.FindForm() is ModernWindow { Glass: true })
        {
            buffer = new Bitmap(control.Width, control.Height, PixelFormat.Format32bppPArgb);
            Canvas = Graphics.FromImage(buffer);
            Canvas.Clear(control.Parent is ModernWindow ? Tint : control.Parent!.BackColor);
        }
        else
        {
            using var brush = new SolidBrush(control.Parent?.BackColor ?? Theme.Background);
            Canvas.FillRectangle(brush, control.ClientRectangle);
        }
    }

    private static Color Tint => Color.FromArgb(Theme.Tint, Theme.Background);

    internal static void Fill(Graphics target, Rectangle rect)
    {
        Color c = Tint;
        int pixel = (c.A << 24) | (c.R * c.A / 255 << 16) | (c.G * c.A / 255 << 8) | c.B * c.A / 255;
        var info = new Header(1, -1);
        nint dc = target.GetHdc();
        try
        {
            // Ease the tint in just below the system caption.
            int top = rect.Y;
            while (top < Math.Min(10, rect.Bottom))
            {
                int alpha = c.A * top / 10;
                int row = (alpha << 24) | (c.R * alpha / 255 << 16) | (c.G * alpha / 255 << 8) | c.B * alpha / 255;
                StretchDIBits(dc, rect.X, top++, rect.Width, 1, 0, 0, 1, 1, ref row, ref info, 0, 0xcc0020);
            }
            if (top < rect.Bottom)
                StretchDIBits(dc, rect.X, top, rect.Width, rect.Bottom - top, 0, 0, 1, 1, ref pixel, ref info, 0, 0xcc0020);
        }
        finally { target.ReleaseHdc(dc); }
    }

    public void Dispose()
    {
        if (buffer is null) return;
        Canvas.Dispose();
        using (buffer)
        {
            var bits = buffer.LockBits(new Rectangle(Point.Empty, buffer.Size), ImageLockMode.ReadOnly, buffer.PixelFormat);
            try
            {
                var info = new Header(buffer.Width, -buffer.Height);
                nint dc = target.GetHdc();
                try { SetDIBitsToDevice(dc, 0, 0, buffer.Width, buffer.Height, 0, 0, 0, buffer.Height, bits.Scan0, ref info, 0); }
                finally { target.ReleaseHdc(dc); }
            }
            finally { buffer.UnlockBits(bits); }
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header(int width, int height)
    {
        public int Size = 40, Width = width, Height = height;
        public short Planes = 1, BitCount = 32;
        public int Compression, SizeImage, XPels, YPels, Used, Important;
    }
    [DllImport("gdi32.dll")]
    private static extern int SetDIBitsToDevice(nint dc, int x, int y, int w, int h, int sx, int sy, int start, int lines, nint bits, ref Header header, int usage);
    [DllImport("gdi32.dll")]
    private static extern int StretchDIBits(nint dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, ref int bits, ref Header header, int usage, int rop);

    internal static void Text(Graphics g, string text, Font font, Color color, RectangleF box,
        StringAlignment align = StringAlignment.Center, bool wrap = false, bool top = false)
    {
        using var format = new StringFormat {
            Alignment = align, LineAlignment = top ? StringAlignment.Near : StringAlignment.Center,
            FormatFlags = wrap ? 0 : StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter
        };
        using var brush = new SolidBrush(color);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, brush, box, format);
    }
}

internal sealed class FluentLabel : Label
{
    public FluentLabel() => SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
    protected override void OnPaint(PaintEventArgs e)
    {
        using var layer = new GlassPaint(this, e.Graphics);
        var alignment = TextAlign switch
        {
            ContentAlignment.MiddleCenter => StringAlignment.Center,
            ContentAlignment.MiddleRight => StringAlignment.Far,
            _ => StringAlignment.Near
        };
        GlassPaint.Text(layer.Canvas, Text, Font, ForeColor, ClientRectangle, alignment, Height > Font.Height * 1.9, TextAlign == ContentAlignment.TopLeft);
    }
}
