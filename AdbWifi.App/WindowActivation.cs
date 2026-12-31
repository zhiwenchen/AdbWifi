using System.Runtime.InteropServices;

namespace AdbWifi.App;

// A message-only window stays discoverable even when the form is hidden in
// the tray, has a modal dialog open, or recreates its own window handle.
internal sealed class WindowActivation : NativeWindow, IDisposable
{
    private static readonly nint MessageOnly = -3; // HWND_MESSAGE
    private const int RestoreMessage = 0x8000 + 1; // WM_APP + 1
    private readonly Action restore;

    internal WindowActivation(string name, Action restore)
    {
        this.restore = restore;
        CreateHandle(new CreateParams { Parent = MessageOnly, Caption = name });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == RestoreMessage) restore();
        else base.WndProc(ref m);
    }

    internal static bool RequestRestore(string name)
    {
        // Rapid double launches can reach the mutex before the first window exists.
        long deadline = Environment.TickCount64 + 4000;
        do
        {
            nint receiver = FindWindowEx(MessageOnly, 0, null, name);
            if (receiver != 0 && GetWindowThreadProcessId(receiver, out uint pid) != 0)
            {
                // Pass the launching process's foreground permission to the running UI.
                AllowSetForegroundWindow(pid);
                if (PostMessage(receiver, RestoreMessage, 0, 0)) return true;
            }
            Thread.Sleep(50);
        } while (Environment.TickCount64 < deadline);
        return false;
    }

    public void Dispose() => DestroyHandle();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string? className, string windowName);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);
}
