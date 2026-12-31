using System.Drawing.Drawing2D;

namespace AdbWifi.App;

// Exercise dirty paint buffers, which a clean whole-form DrawToBitmap preview cannot detect.
internal sealed class PaintProbe : Control
{
    internal void Render(Control control, Graphics graphics, Rectangle clip) => InvokePaint(control, new PaintEventArgs(graphics, clip));
}

internal static class RenderingChecks
{
    internal static void Run(MainForm form, string reportPath)
    {
        using var probe = new PaintProbe();
        var lines = new List<string>();
        // A memory DC has no DWM behind it. Exercise the opaque fallback here,
        // and use --smoke-glass to verify the composited version on a real desktop.
        form.ApplyBackdrop(1);
        int checks = 0;
        foreach (var size in new[] { new Size(900, 570), new Size(820, 530), new Size(1200, 900), form.MinimumSize })
        {
            form.ClientSize = size; form.PerformLayout(); Application.DoEvents();
            foreach (Control control in Descendants(form))
            {
                if (!control.Visible) continue;
                if (control.Left < 0 || control.Top < 0 || control.Right > control.Parent!.ClientSize.Width || control.Bottom > control.Parent.ClientSize.Height)
                    throw new InvalidOperationException($"Control outside parent at {size}: {control.GetType().Name} {control.Text}: {control.Bounds}");
                if (control is not (ModernButton or ModernToggle or Surface or PhoneVisual)) continue;
                using var bitmap = new Bitmap(control.Width, control.Height);
                using var graphics = Graphics.FromImage(bitmap);
                var garbage = Color.Magenta;
                graphics.Clear(garbage);
                var clip = new Rectangle(0, 0, Math.Min(6, control.Width), Math.Min(6, control.Height));
                graphics.SetClip(clip);
                probe.Render(control, graphics, clip);
                if (bitmap.GetPixel(0, 0).ToArgb() != control.Parent.BackColor.ToArgb())
                    throw new InvalidOperationException($"Dirty background retained: {control.GetType().Name} {control.Text}");
                if (bitmap.GetPixel(control.Width - 1, control.Height - 1).ToArgb() != garbage.ToArgb())
                    throw new InvalidOperationException($"Paint escaped dirty rectangle: {control.GetType().Name}");
                graphics.ResetClip();
                graphics.TranslateTransform(3, 4);
                using var before = graphics.Transform;
                probe.Render(control, graphics, control.ClientRectangle);
                using var after = graphics.Transform;
                if (!before.Elements.SequenceEqual(after.Elements))
                    throw new InvalidOperationException($"Graphics transform leaked: {control.GetType().Name}");
                checks += 3;
            }
            lines.Add($"PASS {size.Width}x{size.Height}: bounds, dirty repaint, clipping, transform isolation");
        }
        // Exercise the real layout math at five densities independently of monitor hardware.
        var previous = form.MinimumSize;
        form.MinimumSize = Size.Empty;
        form.SetPreview("connected");
        foreach (int dpi in new[] { 96, 120, 144, 168, 192 })
        {
            foreach (int width in new[] { 456, 668, 836 })
            {
                form.ClientSize = new Size(width * dpi / 96, 470 * dpi / 96);
                form.LayoutDevicePage(dpi);
                foreach (var c in Descendants(form).Where(c => c.Visible))
                {
                    if (!c.Parent!.ClientRectangle.Contains(c.Bounds))
                        throw new InvalidOperationException($"DPI {dpi} {width}: {c.Text} outside {c.Parent.GetType().Name}");
                    foreach (Control other in c.Parent.Controls)
                        if (other != c && other.Visible && c.Bounds.IntersectsWith(other.Bounds))
                            throw new InvalidOperationException($"DPI {dpi} {width}: overlap {c.Text} / {other.Text}");
                }
                checks++;
            }
            lines.Add($"PASS layout geometry at {dpi * 100 / 96}%: compact, breakpoint and regular widths");
        }
        form.MinimumSize = previous;
        form.ClientSize = new Size(900, 570);
        // Add/remove modal windows repeatedly to verify the shared live log is not disposed.
        foreach (string view in new[] { "qr", "pair", "pair-new", "settings", "details", "details" })
        {
            form.SetPreview(view);
            using var dialog = form.OpenPreviewPanel(); dialog.Show(form); Application.DoEvents();
            if (view == "settings")
            {
                var version = dialog.Controls.Find("AppVersion", true).SingleOrDefault();
                if (version?.Text != "版本号 v" + Application.ProductVersion.Split('+')[0])
                    throw new InvalidOperationException("Settings does not show the running application version");
                lines.Add("PASS settings shows the running application version"); checks++;
            }
            foreach (Control control in Descendants(dialog).Where(c => c.Visible))
                if (control.Left < 0 || control.Top < 0 || control.Right > control.Parent!.ClientSize.Width || control.Bottom > control.Parent.ClientSize.Height)
                    throw new InvalidOperationException($"Dialog control outside parent: {view} {control.GetType().Name} {control.Text}");
            dialog.Close(); lines.Add("PASS modal " + view); checks++;
        }
        lines.Add($"{checks} repaint and lifecycle checks passed");
        File.WriteAllLines(reportPath, lines);
    }
    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            yield return control;
            foreach (var child in Descendants(control)) yield return child;
        }
    }
}
