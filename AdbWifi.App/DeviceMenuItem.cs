using AdbWifi.Core;
using System.Drawing.Drawing2D;

namespace AdbWifi.App;

internal sealed class DeviceMenuItem : ToolStripMenuItem
{
    private readonly string title;
    private readonly string detail;
    private readonly string glyph;
    private readonly float scale;

    internal DeviceMenuItem(Device? device, bool current, float scale)
    {
        this.scale = scale;
        Tag = device;
        Enabled = device?.State == "device";
        Checked = current;
        title = device?.DisplayName ?? "未发现设备";
        glyph = device is { Usb: false } ? "\uE701" : "\uE88E";
        string status = device?.State switch
        {
            "device" => "",
            "unauthorized" => "等待授权 · ",
            "offline" => "已离线 · ",
            _ => "不可用 · "
        };
        detail = device is null ? "请插入手机并允许 USB 调试" :
            $"{(device.Usb ? "USB" : "无线")} · {status}{device.Serial}";
        Text = title;
        AccessibleName = ToolTipText = $"{title}，{detail}";
        AutoSize = false;
        Size = new Size(U(300), U(60));
    }

    private int U(int value) => (int)Math.Round(value * scale);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool hover = Selected && Enabled;
            Color text = Theme.Contrast && hover ? SystemColors.HighlightText : Enabled ? Theme.Text : Theme.Muted;
            Color muted = Theme.Contrast ? text : Theme.Muted;
            Color accent = Theme.Contrast ? text : Theme.Accent;
            using var bg = new SolidBrush(hover ? Theme.Hover : Checked ? Theme.Raised : Theme.Surface);
            g.FillRoundedRectangle(bg, new RectangleF(U(4), U(2), Width - U(8), Height - U(4)), U(6));
            if (Checked)
            {
                using var mark = new SolidBrush(accent);
                g.FillRoundedRectangle(mark, new RectangleF(U(5), U(18), U(3), U(24)), U(2));
            }
            using var icon = new Font(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ?
                "Segoe Fluent Icons" : "Segoe MDL2 Assets", 17 * scale, GraphicsUnit.Pixel);
            GlassPaint.Text(g, glyph, icon, Checked ? accent : muted, new Rectangle(U(12), 0, U(30), Height));
            if (Checked) GlassPaint.Text(g, "\uE73E", icon, accent, new Rectangle(Width - U(42), 0, U(32), Height));
            using var name = Theme.Font(14 * scale, Checked);
            using var caption = Theme.Font(12 * scale);
            int width = Width - U(48) - U(Checked ? 44 : 16);
            GlassPaint.Text(g, title, name, text, new Rectangle(U(48), U(7), width, U(23)), StringAlignment.Near);
            GlassPaint.Text(g, detail, caption, muted, new Rectangle(U(48), U(29), width, U(22)), StringAlignment.Near);
        }
        finally { g.Restore(state); }
    }
}
