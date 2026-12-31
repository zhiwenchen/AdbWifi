using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace AdbWifi.App;

internal static class Theme
{
    public static bool IsLight { get; private set; }
    public static bool Contrast { get; private set; }
    public static bool Animations { get; private set; }
    public static int Material { get; private set; }
    internal static int Tint { get; private set; }
    private static string accent = "Blue";
    private static Color Pick(int light, int dark, Color accessible) =>
        Contrast ? accessible : Color.FromArgb(unchecked((int)0xff000000) | (IsLight ? light : dark));
    public static Color Background => Pick(0xf5f7fa, 0x202124, SystemColors.Window);
    public static Color Surface => Pick(0xffffff, 0x2c2e33, SystemColors.Window);
    public static Color Raised => Pick(0xf1f4f9, 0x383b41, SystemColors.Control);
    public static Color Line => Pick(0xd9dee6, 0x46494f, SystemColors.WindowText);
    public static Color Text => Pick(0x1a1a1a, 0xf2f2f2, SystemColors.WindowText);
    public static Color Muted => Pick(0x60646c, 0xb7bdc7, SystemColors.WindowText);
    public static Color Accent => accent switch
    {
        "Teal" => Pick(0x007863, 0x65dec1, SystemColors.Highlight),
        "Violet" => Pick(0x7146c8, 0xc7aeff, SystemColors.Highlight),
        _ => Pick(0x0078d4, 0x60cdff, SystemColors.Highlight)
    };
    public static Color OnAccent => Contrast ? SystemColors.HighlightText : IsLight ? Color.White : Color.FromArgb(12, 25, 38);
    public static Color Amber => Pick(0x92520a, 0xffc375, SystemColors.WindowText);
    public static Color Danger => Pick(0xb52632, 0xff999e, SystemColors.WindowText);
    public static Color Success => Pick(0x087451, 0x73e0ba, SystemColors.WindowText);
    public static Color ConnectedFill => Pick(0xe1f6ed, 0x213f37, SystemColors.Window);
    public static Color Hover => Pick(0xe3ebf5, 0x454950, SystemColors.Highlight);
    public static Color PrimaryHover => Blend(Accent, IsLight ? Color.Black : Color.White, .1f);
    internal static Color Blend(Color a, Color b, float mix)
    {
        int Channel(int x, int y) => (int)(x + (y - x) * mix);
        return Color.FromArgb(Channel(a.A,b.A),Channel(a.R,b.R),Channel(a.G,b.G),Channel(a.B,b.B));
    }
    private static int Preference(string name, int fallback)
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, fallback) as int? ?? fallback; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return fallback; }
    }
    internal static int ResolveMaterial(string value, bool supported, bool transparency, bool contrast, bool saver) =>
        !supported || !transparency || contrast || saver ? 1 :
        value switch { "Mica" => 2, "MicaAlt" => 4, "Solid" => 1, _ => 3 };

    internal static Dictionary<Color, Color> Configure(AdbWifi.Core.Settings settings)
    {
        Color[] before = Palette();
        IsLight = settings.ThemeMode switch { "Light" => true, "Dark" => false, _ => Preference("AppsUseLightTheme", 1) != 0 };
        Contrast = SystemInformation.HighContrast;
        accent = settings.Accent;
        Tint = settings.Tint switch { "Clear" => 115, "Soft" => 213, _ => IsLight ? 177 : 166 };
        Animations = settings.Animations && !Contrast && Native.SystemParametersInfo(0x1042, 0, out bool enabled, 0) && enabled;
        Material = ResolveMaterial(settings.Material, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621),
            Preference("EnableTransparency", 0) != 0, Contrast, Native.GetSystemPowerStatus(out var power) && power.Saver != 0);
        var colors = new Dictionary<Color, Color>();
        Color[] after = Palette();
        for (int i = 0; i < before.Length; i++) colors.TryAdd(before[i], after[i]);
        return colors;
    }

    private static Color[] Palette() => [Background, Surface, Raised, Line, Text, Muted, Accent, Amber, Danger, ConnectedFill, Success];

    public static void Recolor(Control control, IReadOnlyDictionary<Color, Color> colors)
    {
        if (control is Surface surface && colors.TryGetValue(surface.Fill, out var fill)) surface.Fill = fill;
        if (control is ModernButton button && button.TextColor is { } text && colors.TryGetValue(text, out var buttonColor))
            button.TextColor = buttonColor;
        if (control is not QrView && colors.TryGetValue(control.BackColor, out var background)) control.BackColor = background;
        if (colors.TryGetValue(control.ForeColor, out var foreground)) control.ForeColor = foreground;
        foreach (Control child in control.Controls) Recolor(child, colors);
        control.Invalidate(true);
    }
    public static Font Font(float size = 15, bool bold = false) => new("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    public static GraphicsPath Round(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
    }
    public static Label Label(string text, float size = 15, Color? color = null, bool bold = false) => new FluentLabel()
    {
        Text = text, Font = Font(size, bold), ForeColor = color ?? Text, BackColor = Color.Empty,
        AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseCompatibleTextRendering = false
    };
}

internal class Surface : Panel
{
    private Color fill = Theme.Surface;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 10;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Fill
    {
        get => fill;
        set { if (fill == value) return; fill = value; BackColor = value; Invalidate(true); }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Border { get; set; } = true;
    public Surface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, false);
        BackColor = fill;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var layer = new GlassPaint(this, e.Graphics);
        layer.Canvas.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), Radius * DeviceDpi / 96f);
        using var fill = new SolidBrush(Fill); layer.Canvas.FillPath(fill, shape);
        if (Border) { using var pen = new Pen(ContainsFocus && this is TextField ? Theme.Accent : Theme.Line); layer.Canvas.DrawPath(pen, shape); }
        base.OnPaint(e);
    }
}

internal sealed class ModernButton : Button
{
    private bool hover;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Danger { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Quiet { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? TextColor { get; set; }
    public ModernButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, false);
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = Theme.Background;
        Font = Theme.Font(14); Cursor = Cursors.Hand; Size = new Size(132, 44); UseVisualStyleBackColor = false;
    }
    internal string Glyph = "";
    internal string Subtitle = "";
    internal bool Selected;
    private float progress;
    private long lastTick;
    private System.Windows.Forms.Timer? transition;

    private void Hover(bool value)
    {
        hover = value;
        if (!Theme.Animations || !Enabled)
        {
            transition?.Stop(); progress = hover ? 1 : 0; Invalidate(); return;
        }
        if (transition is null)
        {
            transition = new() { Interval = 16 };
            transition.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                progress = Math.Clamp(progress + (hover ? 1 : -1) * (now - lastTick) / 120f, 0, 1);
                lastTick = now;
                if (progress == (hover ? 1 : 0)) transition.Stop();
                Invalidate();
            };
        }
        lastTick = Environment.TickCount64; transition.Start();
    }
    protected override void Dispose(bool disposing) { if (disposing) transition?.Dispose(); base.Dispose(disposing); }
    protected override void OnMouseEnter(EventArgs e) { Hover(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover(false); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) Hover(false); Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var layer = new GlassPaint(this, e.Graphics);
        var g = layer.Canvas;
        float unit = Font.Size / 14f;
        bool tile = Subtitle.Length > 0;
        bool prominent = Enabled && (Primary || Danger);
        bool flat = Quiet && !tile && !prominent;
        Color fill = prominent ? Danger ? Theme.Danger : Theme.Accent :
            tile ? Theme.Surface : Selected ? Theme.Raised : Parent is Surface ? Theme.Raised : Theme.Surface;
        float step = !Enabled ? 0 : Capture && MouseButtons == MouseButtons.Left ? 1 : progress * .72f;
        if (flat) fill = Color.FromArgb((int)(step * 220), Theme.Hover);
        else if (step != 0) fill = Theme.Blend(fill, prominent ? Danger ? Theme.Amber : Theme.PrimaryHover : Theme.Hover, step);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.Round(new RectangleF(.5f, .5f, Width - 1, Height - 1), (tile ? 10 : 6) * unit);
        using var paint = new SolidBrush(fill);
        g.FillPath(paint, shape);
        if ((!prominent && !flat) || Theme.Contrast)
        {
            using var pen = new Pen(Selected ? Theme.Accent : Theme.Line); g.DrawPath(pen, shape);
        }
        Color ink = !Enabled ? Theme.Muted : prominent ? Theme.OnAccent : TextColor ?? Theme.Text;
        if (Theme.Contrast && (prominent || step > 0)) ink = SystemColors.HighlightText;
        float icon = Glyph == "" ? 0 : (tile ? 23 : 16) * unit;
        float gap = icon == 0 ? 0 : (tile ? 14 : 7) * unit;
        bool wide = tile && Width >= 160 * unit;
        var textBox = new RectangleF(0, 0, Width, Height);
        if (icon > 0)
        {
            float left = wide ? 18 * unit : (Width - icon - gap - g.MeasureString(Text, Font).Width) / 2;
            if (tile && !wide) left = (Width - icon) / 2;
            using var glyph = new Font(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", icon, GraphicsUnit.Pixel);
            GlassPaint.Text(g, Danger && tile ? "\uE71A" : Glyph, glyph,
                tile && Enabled && !Danger ? Theme.Accent : ink,
                new RectangleF(left - unit * 3, tile && !wide ? -Height * .17f : 0, icon + unit * 6, Height));
            textBox.X = wide ? left + icon + gap : icon + gap;
            textBox.Width = Width - textBox.X;
            if (tile && !wide) textBox = new RectangleF(0, Height * .42f, Width, Height * .54f);
            else if (wide)
            {
                textBox.Height = Height * .72f;
                using var note = Theme.Font(12 * unit);
                GlassPaint.Text(g, Danger ? "点击结束" : Subtitle, note, Danger ? ink : Theme.Muted,
                    new RectangleF(textBox.X, Height * .42f, textBox.Width, Height * .48f), StringAlignment.Near);
            }
        }
        GlassPaint.Text(g, Text, Font, ink, textBox, wide ? StringAlignment.Near : StringAlignment.Center);
        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(ink, 2);
            using var focus = Theme.Round(Rectangle.Inflate(ClientRectangle, -4, -4), 4 * unit);
            g.DrawPath(pen, focus);
        }
    }
}

internal sealed class ModernToggle : CheckBox
{
    public ModernToggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, false);
        BackColor = Theme.Surface; Cursor = Cursors.Hand; Size = new Size(46, 28); AccessibleName = "自动重连";
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var layer = new GlassPaint(this, e.Graphics);
        layer.Canvas.SmoothingMode = SmoothingMode.AntiAlias;
        float u = Height / 28f;
        var box = new RectangleF(1, 3 * u, Width - 2, 22 * u);
        using var path = Theme.Round(box, 13 * u);
        using var brush = new SolidBrush(Checked ? Theme.Accent : Theme.Line); layer.Canvas.FillPath(brush, path);
        using var dot = new SolidBrush(Checked ? Theme.OnAccent : Theme.Muted);
        layer.Canvas.FillEllipse(dot, Checked ? Width - 19 * u : 5 * u, 7 * u, 14 * u, 14 * u);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(layer.Canvas, ClientRectangle);
    }
    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
}

internal sealed class TextField : Surface
{
    public TextBox Input { get; }
    public TextField(string placeholder = "", bool secret = false)
    {
        Radius = 6; Fill = Theme.Background; Size = new Size(400, 46);
        Input = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Font(14), ForeColor = Theme.Text,
            BackColor = Theme.Background, PlaceholderText = placeholder, UseSystemPasswordChar = secret };
        Input.HandleCreated += (_, _) => Native.ProtectEditor(Input);
        Input.GotFocus += (_, _) => Invalidate();
        Input.LostFocus += (_, _) => Invalidate();
        Controls.Add(Input);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Input is null) return;
        Input.SetBounds(14, Math.Max(8, (Height - Input.PreferredHeight) / 2), Math.Max(20, Width - 28), Input.PreferredHeight);
    }
}

internal sealed class PhoneVisual : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Connected { get; set; }
    public PhoneVisual()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.SupportsTransparentBackColor, false);
        BackColor = Theme.Surface;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var layer = new GlassPaint(this, e.Graphics);
        var g = layer.Canvas;
        var graphicsState = g.Save();
        try
        {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Min(Width / 200f, Height / 230f);
        g.TranslateTransform((Width - 200 * scale) / 2f, (Height - 230 * scale) / 2f);
        g.ScaleTransform(scale, scale);
        Color accent = Connected ? Theme.Accent : Theme.Muted;
        using (var haze = new SolidBrush(Color.FromArgb(19, accent))) g.FillEllipse(haze, 14, 28, 172, 172);
        using (var ring = new Pen(Color.FromArgb(48, accent)))
        {
            g.DrawEllipse(ring, 2, 16, 196, 196);
            g.DrawEllipse(ring, 28, 42, 144, 144);
        }
        using var body = Theme.Round(new RectangleF(56, 25, 90, 178), 17);
        using (var shell = new SolidBrush(Color.FromArgb(28, 36, 49))) g.FillPath(shell, body);
        using (var rim = new Pen(Color.FromArgb(119, 137, 158), 1.4f)) g.DrawPath(rim, body);
        using var screen = Theme.Round(new RectangleF(61, 30, 80, 168), 13);
        using (var fill = new LinearGradientBrush(new Point(66, 30), new Point(138, 198),
            Theme.Blend(accent, Color.White, .38f), Theme.Blend(accent, Color.FromArgb(16, 25, 66), .86f))) g.FillPath(fill, screen);
        var clipped = g.Save();
        g.SetClip(screen, CombineMode.Intersect);
        using (var wave = new SolidBrush(Color.FromArgb(60, 8, 28, 75)))
        {
            g.FillEllipse(wave, 9, 122, 132, 124);
            g.FillEllipse(wave, 88, 136, 109, 100);
        }
        g.Restore(clipped);
        using (var lens = new SolidBrush(Color.FromArgb(21, 33, 49))) g.FillEllipse(lens, 98, 34, 6, 6);
        using var wifi = new Pen(Color.White, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(wifi, 77, 85, 48, 45, 222, 96); g.DrawArc(wifi, 85, 97, 32, 29, 222, 96);
        g.FillEllipse(Brushes.White, 98, 118, 6, 6);
        g.FillRoundedRectangle(Brushes.White, new RectangleF(86, 190, 30, 2), 1);
        if (Connected)
        {
            using var border = new SolidBrush(Theme.Surface);
            g.FillEllipse(border, 122, 155, 39, 39);
            using var bubble = new SolidBrush(Theme.IsLight ? Color.FromArgb(0, 140, 98) : Theme.Success);
            g.FillEllipse(bubble, 125, 158, 33, 33);
            using var check = new Pen(Theme.IsLight ? Color.White : Theme.Background, 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(check, [new PointF(135, 175), new PointF(140, 180), new PointF(149, 170)]);
        }
        }
        finally { g.Restore(graphicsState); }
    }
}

internal static class DrawingExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, RectangleF bounds, float radius)
    { using var path = Theme.Round(bounds, radius); graphics.FillPath(brush, path); }
}

internal class ModernWindow : Form
{
    internal bool Glass { get; private set; }
    public ModernWindow()
    {
        FormBorderStyle = FormBorderStyle.Sizable; AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Background; ForeColor = Theme.Text; Font = Theme.Font();
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        StartPosition = FormStartPosition.CenterScreen;
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyBackdrop();
    }
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ApplyBackdrop();
    }
    internal void ApplyBackdrop(int? requested = null)
    {
        if (!IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;
        int dark = Theme.IsLight ? 0 : 1;
        int material = requested ?? Theme.Material;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        var margins = new Native.Margins(-1, -1, -1, -1);
        Glass = material != 1 && Native.DwmSetWindowAttribute(Handle, 38, ref material, 4) == 0 &&
                Native.DwmExtendFrameIntoClientArea(Handle, ref margins) == 0;
        if (!Glass)
        {
            material = 1; margins = default;
            Native.DwmSetWindowAttribute(Handle, 38, ref material, 4);
            Native.DwmExtendFrameIntoClientArea(Handle, ref margins);
        }
        Invalidate(true);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (Glass) GlassPaint.Fill(e.Graphics, e.ClipRectangle);
        else base.OnPaintBackground(e);
    }
    private readonly Dictionary<Control, Font> original = [];
    protected void ScaleFonts(Control root, float factor)
    {
        foreach (Control c in root.Controls)
        {
            if (!original.TryGetValue(c, out var font)) original[c] = font = c.Font;
            float px = font.Size * factor;
            if (Math.Abs(c.Font.Size - px) > .05)
                c.Font = new Font(font.FontFamily, px, font.Style, GraphicsUnit.Pixel);
            ScaleFonts(c, factor);
        }
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct PowerStatus
    {
        public byte AC, Flag, Percent, Saver;
        public uint Life, FullLife;
    }
    [DllImport("kernel32.dll")] internal static extern bool GetSystemPowerStatus(out PowerStatus power);
    [DllImport("user32.dll")] internal static extern bool SystemParametersInfo(int action, int param, out bool enabled, int flags);
    [StructLayout(LayoutKind.Sequential)] internal record struct Margins(int Left, int Right, int Top, int Bottom);
    [DllImport("dwmapi.dll")] internal static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins margins);
    // Native EDIT and RichEdit paint via GDI. Keep only these child HWNDs on
    // separate, fully opaque surfaces so their glyphs cannot erase frame alpha.
    internal static void ProtectEditor(Control edit)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;
        const int extendedStyle = -20, layered = 0x80000;
        int style = GetWindowLong(edit.Handle, extendedStyle);
        SetWindowLong(edit.Handle, extendedStyle, style | layered);
        if (!SetLayeredWindowAttributes(edit.Handle, 0, 255, 2))
            SetWindowLong(edit.Handle, extendedStyle, style);
    }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, int key, byte alpha, int flags);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint hwnd);
}
