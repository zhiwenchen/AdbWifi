using QRCoder;
using System.ComponentModel;

namespace AdbWifi.App;

internal sealed class QrView : Control
{
    private bool[,]? modules;
    internal QrView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; AccessibleName = "Android 无线调试配对二维码";
    }
    internal void SetPayload(string payload)
    {
        using var generator = new QRCodeGenerator(); using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        int count = data.ModuleMatrix.Count; modules = new bool[count, count];
        for (int y = 0; y < count; y++) for (int x = 0; x < count; x++) modules[y, x] = data.ModuleMatrix[y][x];
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.White);
        if (modules is null) return;
        int count = modules.GetLength(0), scale = Math.Min(Width, Height) / count;
        int left = (Width - count * scale) / 2, top = (Height - count * scale) / 2;
        for (int y = 0; y < count; y++) for (int x = 0; x < count; x++)
            if (modules[y, x]) e.Graphics.FillRectangle(Brushes.Black, left + x * scale, top + y * scale, scale, scale);
    }
}
