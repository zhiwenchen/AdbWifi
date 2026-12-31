using System.Runtime.InteropServices;
using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    private readonly System.Windows.Forms.Timer deviceChangeTimer = new() { Interval = 500 };
    private DateTimeOffset nextHeartbeat;
    private DateTimeOffset NextConnectionCheck => manager?.NextRetryAt ?? nextHeartbeat;
    private DateTimeOffset nextDeviceRefresh;
    private bool deviceRefreshRequested;
    private bool foregroundRequested;
    private Device? attachedUsb;
    private bool checkingConnection;
    private DateTimeOffset usbSettleUntil;
    private DateTimeOffset nextForegroundCheck;
    private DateTimeOffset ignoreUsbRestartUntil;
    private nint deviceNotification;
    private CancellationTokenSource? monitorOperation;
    private bool MainWindowForeground => IsHandleCreated && Visible && WindowState != FormWindowState.Minimized &&
        Native.GetForegroundWindow() == Handle;

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (!restoringWindow && !offline) RequestForegroundCheck();
    }

    private void RequestForegroundCheck()
    {
        if (closing || manager is null || auxiliary is not null) return;
        if (manager.Enabled && manager.Current is not null && !checkingConnection && !choosingDevice &&
            DateTimeOffset.UtcNow >= nextForegroundCheck)
            foregroundRequested = true;
        RequestDeviceRefresh();
    }

    private void InitializeDeviceMonitoring()
    {
        deviceChangeTimer.Tick += async (_, _) => { deviceChangeTimer.Stop(); await MonitorDevicesAsync(lifetime.Token); };
    }
    private void RequestDeviceRefresh(bool interruptMonitor = false)
    {
        if (closing) return;
        deviceRefreshRequested = true;
        if (interruptMonitor)
        {
            // Switching adbd to TCP also emits USB removal/arrival notifications.
            if (!checkingConnection) monitorOperation?.Cancel();
            usbSettleUntil = DateTimeOffset.UtcNow.AddSeconds(12);
        }
        if (!offline) { deviceChangeTimer.Stop(); deviceChangeTimer.Start(); }
    }
    private async Task MonitorDevicesAsync(CancellationToken ct)
    {
        if (busy || ticking || closing || manager is null) return;
        var now = DateTimeOffset.UtcNow;
        bool refreshDue = deviceRefreshRequested || now >= nextDeviceRefresh;
        // Only a verified USB arrival or foreground request may bypass an active deadline.
        bool heartbeatDue = manager.Enabled && !manager.RetryPaused && manager.Current is not null &&
            now >= NextConnectionCheck;
        if (!refreshDue && !heartbeatDue && !foregroundRequested && attachedUsb is null) return;
        ticking = true;
        using var monitor = CancellationTokenSource.CreateLinkedTokenSource(ct);
        monitorOperation = monitor; ct = monitor.Token;
        try
        {
            // Check the USB snapshot first when a new device or authorization is expected.
            if (refreshDue && (foregroundRequested || now < usbSettleUntil))
            {
                await RefreshInventoryAsync(ct);
                refreshDue = false;
            }
            if (heartbeatDue || foregroundRequested || attachedUsb is not null)
                await CheckPendingConnectionAsync(heartbeatDue, ct);
            if (refreshDue || deviceRefreshRequested)
            {
                await RefreshInventoryAsync(ct);
                if (attachedUsb is not null) await CheckPendingConnectionAsync(false, ct);
            }
            UpdateDeviceCard();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            nextDeviceRefresh = DateTimeOffset.UtcNow.AddSeconds(30);
            nextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(60);
            deviceRefreshRequested = false;
            foregroundRequested = false;
            attachedUsb = null;
            storage.Log("自动刷新设备暂未完成，30 秒后重试：" + e.Message);
        }
        finally { monitorOperation = null; ticking = false; }
    }
    private async Task RefreshInventoryAsync(CancellationToken ct)
    {
        deviceRefreshRequested = false;
        await RefreshDevices(ct, quiet: true);
        var now = DateTimeOffset.UtcNow;
        nextDeviceRefresh = now.AddSeconds(Manager.Enabled && now < usbSettleUntil ? 2 : MainWindowForeground ? 5 : 30);
    }

    private void DetectUsbArrival(IReadOnlyList<Device> list)
    {
        var pendingSerial = attachedUsb?.Serial;
        attachedUsb = null;
        if (!Manager.Enabled || choosingDevice || DateTimeOffset.UtcNow < ignoreUsbRestartUntil) return;
        var usb = list.Where(d => d.Usb).ToArray();
        var candidate = Manager.Current is { } target
            ? usb.FirstOrDefault(d => d.Serial == target.Serial)
            : usb.Length == 1 ? usb[0] : null;
        if (candidate?.State != "device") return;
        if (pendingSerial == candidate.Serial ||
            !devices.Items.Cast<Device>().Any(d => d.Usb && d.Serial == candidate.Serial && d.State == "device"))
            attachedUsb = candidate;
    }

    private async Task CheckPendingConnectionAsync(bool heartbeatDue, CancellationToken ct)
    {
        var usb = attachedUsb;
        bool foreground = foregroundRequested;
        attachedUsb = null;
        foregroundRequested = false;
        if (!Manager.Enabled) return;
        ct.ThrowIfCancellationRequested();
        checkingConnection = true;
        try
        {
            if (usb is not null && Manager.Current is null && !choosingDevice)
            {
                storage.Log("检测到唯一已授权的 USB 手机，正在开启无线连接。");
                try { await Manager.BootstrapAsync(usb, fixedPort, ct, automatic: true); }
                catch (Exception e) when (e is IOException or InvalidDataException or TimeoutException or ArgumentException or System.ComponentModel.Win32Exception)
                {
                    storage.Log("USB 自动连接未完成：" + e.Message);
                    if (!Manager.RetryPaused) RenderStatus(new("操作未完成", e.Message));
                }
            }
            else if (Manager.Current is { } target && (foreground || usb?.Serial == target.Serial))
            {
                bool inserted = usb?.Serial == target.Serial;
                storage.Log(inserted ? "目标 USB 手机已就绪，检查无线连接。" : "主窗口回到前台，检查无线连接。");
                await Manager.CheckOnActivityAsync(inserted, ct);
            }
            else if (heartbeatDue) await Manager.TickAsync(ct);
            else return;
            nextHeartbeat = DateTimeOffset.UtcNow.AddSeconds(MainWindowForeground ? 30 : 60);
        }
        finally
        {
            checkingConnection = false;
            if (foreground || usb is not null) nextForegroundCheck = DateTimeOffset.UtcNow.AddSeconds(2);
            if (usb is not null) ignoreUsbRestartUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        }
    }
    private void ApplyDeviceSnapshot(IReadOnlyList<Device> list, bool quiet)
    {
        if (devices.Items.Cast<Device>().SequenceEqual(list)) return;
        if (deviceMenu.Visible) deviceMenu.Close();
        var selected = (devices.SelectedItem as Device)?.Serial;
        devices.Items.Clear(); devices.Items.AddRange(list.Cast<object>().ToArray());
        var retained = list.FirstOrDefault(d => d.Serial == selected);
        if (retained is null) choosingDevice = false;
        devices.SelectedItem = retained ?? list.FirstOrDefault(d => d.Usb && d.State == "device") ?? list.FirstOrDefault();
        if (!quiet || list.Count > 0 || selected is not null)
            storage.Log(list.Count == 0 ? "未发现 ADB 设备。" : "设备：" + string.Join("；", list));
        UpdateDeviceCard();
    }
    private void PrunePreviousTransports(Profile? profile)
    {
        ApplyDeviceSnapshot(devices.Items.Cast<Device>().Where(d => d.Usb || profile is not null &&
            (d.Serial == profile.Endpoint || profile.ServiceName.Length > 0 && d.Serial == profile.ServiceName + "._adb-tls-connect._tcp")).ToArray(), true);
        RequestDeviceRefresh();
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var filter = new UsbNotificationFilter
        {
            Size = Marshal.SizeOf<UsbNotificationFilter>(), DeviceType = 5,
            ClassGuid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED")
        };
        deviceNotification = RegisterDeviceNotification(Handle, ref filter, 0);
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (deviceNotification != 0) { UnregisterDeviceNotification(deviceNotification); deviceNotification = 0; }
        base.OnHandleDestroyed(e);
    }
    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg is 0x1A or 0x31A or 0x31E or 0x218 or 0x320) RequestAppearanceUpdate();
        if (message.Msg == 0x219 && (long)message.WParam is 7 or 0x8000 or 0x8004) RequestDeviceRefresh(interruptMonitor: true);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct UsbNotificationFilter { public int Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }
    [DllImport("user32.dll", EntryPoint = "RegisterDeviceNotificationW", SetLastError = true)]
    private static extern nint RegisterDeviceNotification(nint recipient, ref UsbNotificationFilter filter, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterDeviceNotification(nint handle);
}
