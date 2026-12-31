using AdbWifi.Core;

namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal void VerifyDeviceMenus(string reportPath)
    {
        var lines = new List<string>();
        var usb = new Device("test-usb", "device", "USB test", true);
        var wifi = new Device("192.0.2.10:5555", "device", "Wireless test", false);
        var locked = new Device("test-locked", "unauthorized", "Authorization test", true);
        devices.Items.Clear(); devices.Items.AddRange([usb, wifi, locked]); devices.SelectedItem = usb;
        deviceMenu.Opacity = 0; trayMenu.Opacity = 0;
        for (int n = 0; n < 120; n++)
        {
            ShowDevices();
            if (deviceMenu.IsDisposed || !deviceMenu.Visible) throw new InvalidOperationException("Device menu could not reopen");
            if (deviceMenu.Items.Cast<ToolStripItem>().Single(i => Equals(i.Tag, locked)).Enabled)
                throw new InvalidOperationException("Unauthorized device must stay disabled");
            switch (n % 4)
            {
                case 0:
                    deviceMenu.Close(ToolStripDropDownCloseReason.Keyboard);
                    break;
                case 1:
                    // Run the same WinForms modal filter path as a click outside the menu.
                    // This is an in-process message, with no mouse/keyboard input injection.
                    FilterOutsideMenuClick(this);
                    break;
                case 2:
                    deviceMenu.Close(ToolStripDropDownCloseReason.AppFocusChange);
                    break;
                default:
                    var selected = n % 8 == 3 ? wifi : usb;
                    deviceMenu.Items.Cast<ToolStripItem>().Single(i => Equals(i.Tag, selected)).PerformClick();
                    if (!Equals(devices.SelectedItem, selected)) throw new InvalidOperationException("Selected wrong device");
                    if (deviceMenu.Visible) deviceMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                    break;
            }
            Application.DoEvents();
            if (deviceMenu.Visible || deviceMenu.IsDisposed || deviceMenu.Handle == 0)
                throw new InvalidOperationException("Menu was disposed during native close processing");
        }
        lines.Add("PASS 120 device-menu cycles: keyboard close, outside-click filter, focus change, item selection");
        devices.Items.Clear();
        for (int n = 0; n < 16; n++)
            devices.Items.Add(new Device($"USB-{n:D2}", "device", new string('A', 90), true));
        ShowDevices(); Application.DoEvents();
        var final = deviceMenu.Items[^1];
        if (deviceMenu.Items.Count != 16 || deviceMenu.Height > Screen.FromControl(this).WorkingArea.Height ||
            final.ToolTipText?.Contains("USB-15") != true)
            throw new InvalidOperationException("Long device list lost entries or exceeded the screen");
        final.PerformClick(); deviceMenu.Close(); Application.DoEvents();
        if (devices.SelectedItem is not Device { Serial: "USB-15" })
            throw new InvalidOperationException("Could not select the final device");
        lines.Add("PASS bounded list with 16 long device names and explicit USB identifiers");
        devices.Items.Clear();
        for (int n = 0; n < 20; n++)
        {
            ShowDevices();
            if (deviceMenu.Items[0].Enabled) throw new InvalidOperationException("Empty-device placeholder must stay disabled");
            FilterOutsideMenuClick(this); Application.DoEvents();
            if (deviceMenu.IsDisposed || deviceMenu.Handle == 0) throw new InvalidOperationException("Empty-device menu lost its handle");
        }
        lines.Add("PASS 20 empty-device menu reopen/close cycles");
        for (int n = 0; n < 20; n++)
        {
            trayMenu.Show(this, new Point(20, 20));
            trayMenu.Close(ToolStripDropDownCloseReason.Keyboard); Application.DoEvents();
            if (trayMenu.IsDisposed || trayMenu.Handle == 0) throw new InvalidOperationException("Tray menu lost its handle");
        }
        lines.Add("PASS 20 tray-menu reopen/close cycles");
        using (var quitHost = new MainForm(Path.Combine(Path.GetDirectoryName(reportPath)!, "quit-test-state"), true) { Opacity = 0, ShowInTaskbar = false })
        {
            quitHost.Show(); quitHost.trayMenu.Opacity = 0;
            quitHost.trayMenu.Show(quitHost, new Point(20, 20));
            quitHost.trayMenu.Items[^1].PerformClick();
            // Exit must be queued until native menu processing has returned.
            if (quitHost.IsDisposed || quitHost.trayMenu.IsDisposed) throw new InvalidOperationException("Tray exit disposed its menu inside the click handler");
            quitHost.trayMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
            Application.DoEvents();
            if (!quitHost.IsDisposed) throw new InvalidOperationException("Queued tray exit did not close its owner");
        }
        lines.Add("PASS deferred tray exit and owner cleanup");
        lines.Add("All menu lifecycle checks passed; no physical mouse or keyboard input used");
        File.WriteAllLines(reportPath, lines);
    }

    internal void ReproducePreviousMenuFailure()
    {
        using var previous = new ContextMenuStrip { Opacity = 0 };
        previous.Items.Add("Previous menu lifetime");
        previous.Closed += (_, _) => previous.Dispose();
        previous.Show(this, new Point(650, 230));
        FilterOutsideMenuClick(this);
        // A regression reproduction must fail even on framework versions that only
        // surface the invalid lifetime on the next handle request.
        _ = previous.Handle;
        throw new InvalidOperationException("Previous failure did not reproduce");
    }

    private static void FilterOutsideMenuClick(Control owner)
    {
        var message = Message.Create(owner.Handle, 0x0201, 1, (nint)(40 | (120 << 16)));
        Application.FilterMessage(ref message);
    }
}
