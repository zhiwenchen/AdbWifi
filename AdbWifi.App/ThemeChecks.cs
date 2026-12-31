namespace AdbWifi.App;

internal sealed partial class MainForm
{
    internal Task VerifyThemes(string reportPath)
    {
        static void CheckSecondaryButton(ModernButton button)
        {
            if (Theme.Contrast) return;
            using var image = new Bitmap(button.Width, button.Height);
            button.DrawToBitmap(image, button.ClientRectangle);
            int x = image.Width / 2;
            Color fill = image.GetPixel(x, 4);
            if (fill.ToArgb() != (button.Parent is Surface ? Theme.Raised : Theme.Surface).ToArgb() ||
                image.GetPixel(x, 0).ToArgb() == fill.ToArgb())
                throw new InvalidOperationException($"Missing button fill or border: {button.Text}");
        }

        settings.ThemeMode = "Dark"; ApplyAppearance();
        Color darkBackground = BackColor;
        using (var dialog = BuildSettings())
        {
            ModernButton Choice(string name) => (ModernButton)dialog.Controls.Find("Choice" + name, true).Single();
            dialog.Opacity = 0; dialog.Show(this);
            Choice("Light").PerformClick();
            CheckSecondaryButton(settingsButton);
            CheckSecondaryButton(switchDevice);
            CheckSecondaryButton((ModernButton)dialog.Controls.Find("ResetAppearance", true).Single());
            if (!storage.Load().LightTheme || BackColor != Theme.Background || dialog.BackColor != Theme.Background ||
                card.Fill != Theme.Surface || logs.BackColor != Theme.Background)
                throw new InvalidOperationException("Day theme did not apply to the main window, settings, or saved preference");
            if (Theme.Background.GetBrightness() <= .8 || Theme.Text.GetBrightness() >= .3)
                throw new InvalidOperationException("Day theme does not have a light background and dark text");
            using var reload = new MainForm(storage.DirectoryPath, true);
            if (reload.BackColor != Theme.Background || !reload.settings.LightTheme)
                throw new InvalidOperationException("Saved day theme did not survive application recreation");
            Choice("Dark").PerformClick();
            CheckSecondaryButton(settingsButton);
            CheckSecondaryButton(switchDevice);
            CheckSecondaryButton((ModernButton)dialog.Controls.Find("ResetAppearance", true).Single());
            if (storage.Load().LightTheme || BackColor != darkBackground || dialog.BackColor != darkBackground)
                throw new InvalidOperationException("Night theme did not restore or save correctly");
            Choice("MicaAlt").PerformClick();
            if (Theme.Material == 4)
            {
                Choice("Clear").PerformClick();
                if (storage.Load().Tint != "Clear") throw new InvalidOperationException("Tint not saved");
            }
            var motion = (ModernToggle)dialog.Controls.Find("Animations", true).Single();
            motion.Checked = false;
            if (storage.Load().Animations || Theme.Animations) throw new InvalidOperationException("Animation preference not honored");
            Choice("Solid").PerformClick();
            Choice("Teal").PerformClick();
            if (dialog is ModernWindow { Glass: true } || storage.Load().Material != "Solid" || storage.Load().Accent != "Teal")
                throw new InvalidOperationException("Solid material or accent did not apply");
            ((ModernButton)dialog.Controls.Find("ResetAppearance", true).Single()).PerformClick();
            if (settings.ThemeMode != "System" || settings.Accent != "Blue" || settings.Material != "Acrylic" || settings.Tint != "Balanced" || !settings.Animations)
                throw new InvalidOperationException("Appearance reset failed");
            Choice("Light").PerformClick();
        }
        if (Theme.ResolveMaterial("Acrylic", true, true, false, false) != 3 ||
            Theme.ResolveMaterial("Mica", true, true, false, false) != 2 ||
            Theme.ResolveMaterial("MicaAlt", true, true, false, false) != 4 ||
            Theme.ResolveMaterial("Acrylic", false, true, false, false) != 1 ||
            Theme.ResolveMaterial("Acrylic", true, false, false, false) != 1 ||
            Theme.ResolveMaterial("Mica", true, true, true, false) != 1 ||
            Theme.ResolveMaterial("MicaAlt", true, true, false, true) != 1)
            throw new InvalidOperationException("Backdrop policy failed");
        File.WriteAllLines(reportPath, [
            "PASS material policy for old OS, disabled transparency, high contrast and battery saver",
            "PASS stored material, accent, animation and appearance reset",
            "PASS secondary button backgrounds and borders in light and dark themes",
            "PASS day theme updates main window, settings, controls, and saved preference",
            "PASS day theme survives application recreation and can switch back to night theme"]);
        return Task.CompletedTask;
    }
}
