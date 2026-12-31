using System.Diagnostics;
namespace AdbWifi.App;

// Only used by --smoke-glass. Take one still per position inside the test window.
internal sealed partial class MainForm
{
    internal void PreviewTheme(string mode)
    {
        settings.ThemeMode = mode;
        ApplyAppearance();
    }
}
internal static class GlassChecks
{
    internal static void Run(MainForm app, string report)
    {
        string dir = Path.GetDirectoryName(report)!;
        var area = Screen.FromControl(app).WorkingArea;
        using var left = Board(Color.FromArgb(250, 85, 40), area.Left);
        using var right = Board(Color.FromArgb(10, 80, 230), area.Left + area.Width / 2);
        Form Board(Color color, int x)
        {
            var f = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                BackColor = color, StartPosition = FormStartPosition.Manual, Bounds = new(x, area.Top, area.Width / 2, area.Height) };
            f.Paint += (_, e) => {
                using var pen = new Pen(Color.FromArgb(100, Color.White), 2);
                for (int i = 0; i < f.Width; i += 8) e.Graphics.DrawLine(pen, i, 0, i, f.Height);
            };
            f.Show();
            return f;
        }
        app.PreviewTheme("Light"); app.SetPreview("connected"); app.ApplyBackdrop();
        app.BringToFront(); app.Activate(); Native.SetForegroundWindow(app.Handle);
        void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(8); }
        }
        Pump(380);
        var lines = new List<string> { $"WorkArea={area} screens={Screen.AllScreens.Length} dpi={app.DeviceDpi}" };
        using var process = Process.GetCurrentProcess();
        void Measure(bool moving)
        {
            TimeSpan cpu = process.TotalProcessorTime;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 60; ++i)
            {
                if (moving) app.Left = area.Left + (area.Width - app.Width) * Math.Abs(30 - i) / 30;
                Pump(16);
            }
            process.Refresh();
            lines.Add($"moving={moving} time={sw.ElapsedMilliseconds}ms CPU={(process.TotalProcessorTime - cpu).TotalMilliseconds:0}ms WS={process.WorkingSet64 / 1048576}MiB");
        }
        Measure(false); Measure(true);
        void Capture(string name, int x)
        {
            app.Left = x;
            app.Activate(); Native.SetForegroundWindow(app.Handle);
            Pump(550);
            if (Native.GetForegroundWindow() != app.Handle) throw new InvalidOperationException("Test window lost activation");
            var rect = Rectangle.Intersect(area, app.Bounds);
            using var b = new Bitmap(rect.Width, rect.Height);
            using (var g = Graphics.FromImage(b)) g.CopyFromScreen(rect.Location, Point.Empty, b.Size);
            b.Save(Path.Combine(dir, name + ".png"));
            var pt = app.PointToScreen(new Point(app.ClientSize.Width/2, 10)) - new Size(rect.Location);
            var samples = Enumerable.Range(-8, 16).Select(i => b.GetPixel(pt.X + i, pt.Y)).ToArray();
            lines.Add($"{name} R={samples.Average(c=>c.R):F1} G={samples.Average(c=>c.G):F1} B={samples.Average(c=>c.B):F1} range={samples.Max(c=>c.R)-samples.Min(c=>c.R)}");
        }
        Capture("left", area.Left + 2);
        Capture("right", area.Right - app.Width - 2);
        foreach (var material in new[] { 2, 4, 1 })
        {
            app.ApplyBackdrop(material);
            Capture($"type{material}a", area.Left + 2);
            Capture($"type{material}b", area.Right - app.Width - 2);
        }
        app.PreviewTheme("Dark");
        Capture("dark", area.Left + (area.Width - app.Width) / 2);
        foreach (string name in new[] { "settings", "pair-new", "details", "qr" })
        {
            app.SetPreview(name);
            using var panel = app.OpenPreviewPanel();
            panel.Show(app); panel.Activate(); Pump(400);
            if (Native.GetForegroundWindow() != panel.Handle) throw new InvalidOperationException("Panel lost activation");
            var rect = Rectangle.Intersect(area, panel.Bounds);
            using var bitmap = new Bitmap(rect.Width, rect.Height);
            using (var g = Graphics.FromImage(bitmap)) g.CopyFromScreen(rect.Location, Point.Empty, bitmap.Size);
            bitmap.Save(Path.Combine(dir, name + ".png"));
            panel.Close(); Pump(100);
        }
        var old = app.Bounds;
        app.WindowState = FormWindowState.Maximized; Pump(200);
        if (app.WindowState != FormWindowState.Maximized) throw new InvalidOperationException("Maximize failed");
        app.WindowState = FormWindowState.Normal; Pump(200);
        lines.Add($"Restore: {old} -> {app.Bounds}");
        if (Screen.AllScreens.FirstOrDefault(s => s.WorkingArea != area) is { } other)
        {
            app.Location = other.WorkingArea.Location; Pump(350);
            lines.Add($"Monitor 2: {Screen.FromControl(app).WorkingArea} DPI={app.DeviceDpi} bounds={app.Bounds}");
            app.Location = old.Location; Pump(350);
            lines.Add($"Monitor 1: {Screen.FromControl(app).WorkingArea} DPI={app.DeviceDpi} bounds={app.Bounds}");
        }
        File.WriteAllLines(report, lines);
    }
}
