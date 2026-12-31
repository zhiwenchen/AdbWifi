namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private void ApplyAppearance(Form? dialog = null, bool save = false)
    {
        settings.ThemeMode ??= settings.LightTheme ? "Light" : "Dark";
        var colors = Theme.Configure(settings);
        var roots = new Control?[] { this, dialog, auxiliary, logs, devices, deviceMenu, trayMenu };
        foreach (Control root in roots.OfType<Control>().Distinct())
        {
            if (root.IsDisposed || root == logs && logs.Parent != null) continue;
            Theme.Recolor(root, colors);
            if (root is ModernWindow window) window.ApplyBackdrop();
        }
        deviceMenu.Renderer = new ThemeMenuRenderer();
        trayMenu.Renderer = new ThemeMenuRenderer();
        settings.LightTheme = Theme.IsLight;
        if (save) Save();
        UpdateDeviceCard();
    }

    private bool appearanceQueued;
    private void RequestAppearanceUpdate()
    {
        if (appearanceQueued || closing || !IsHandleCreated || settings is null || tray is null) return;
        appearanceQueued = true;
        BeginInvoke(() =>
        {
            appearanceQueued = false;
            if (!closing) ApplyAppearance();
        });
    }
}

internal sealed class ThemeMenuRenderer : ToolStripRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.Surface);

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        using var brush = new SolidBrush(e.Item.Selected ? Theme.Raised : Theme.Surface);
        using var shape = Theme.Round(new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2), 5);
        e.Graphics.FillPath(brush, shape);
        if (e.Item is ToolStripMenuItem { Checked: true })
        {
            using var accent = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(accent, 2, 5, 3, e.Item.Height - 10);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Line);
        e.Graphics.DrawLine(pen, 5, e.Item.Height / 2, e.Item.Width - 5, e.Item.Height / 2);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
}
