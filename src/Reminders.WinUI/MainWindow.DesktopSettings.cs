using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private StackPanel CreateDesktopSettings((bool Enabled, bool CanChange) startupState, out Func<Task> save)
    {
        var settings = WidgetSettings;
        var startup = Toggle(startupState.Enabled);
        startup.IsEnabled = startupState.CanChange;
        var closeToTray = Toggle(_uiPreferences.CloseToTray);
        var show = Toggle(settings.Visible);
        var mode = Choice(settings.AlwaysOnTop ? 1 : 0, "DesktopEmbed", "DesktopAlwaysOnTop");
        var lockMode = Choice(settings.LockMode switch { "position" => 1, "transparent" => 2, _ => 0 },
            "DesktopUnlocked", "DesktopLockPosition", "DesktopClickThrough");
        var style = Choice(settings.Style == "minimal" ? 1 : 0, "DesktopAppleCard", "DesktopMinimal");
        var theme = Choice(settings.Theme switch { "light" => 1, "dark" => 2, _ => 0 }, "MatchWindows", "Light", "Dark");
        var opacity = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = Math.Clamp(settings.Opacity, 0, 100) };
        var textSize = new Slider { Minimum = 10, Maximum = 24, StepFrequency = 1, Value = Math.Clamp(settings.FontSize, 10, 24) };
        var border = Toggle(settings.Border);
        var shadow = Toggle(settings.Shadow);

        var page = new StackPanel { Spacing = 12 };
        page.Children.Add(SettingsCard(L10n.Get("DesktopRunInTray"),
            SettingsRow(L10n.Get("DesktopCloseToTray"), null, closeToTray, 80),
            SettingsRow(L10n.Get("DesktopStartup"), startupState.CanChange ? null : L10n.Get("DesktopStartupUnavailable"), startup, 80)));
        page.Children.Add(SettingsCard(L10n.Get("DesktopWidget"),
            SettingsRow(L10n.Get("DesktopShowWidget"), null, show, 80),
            SettingsRow(L10n.Get("DesktopDisplayMode"), null, mode),
            SettingsRow(L10n.Get("DesktopLockMode"), L10n.Get("DesktopUnlockFromTray"), lockMode)));
        page.Children.Add(SettingsCard(L10n.Get("Appearance"),
            SettingsRow(L10n.Get("DesktopAppearance"), null, style),
            SettingsRow(L10n.Get("Theme"), null, theme),
            SettingsRow(L10n.Get("DesktopOpacity"), null, opacity),
            SettingsRow(L10n.Get("DesktopTextSize"), null, textSize),
            SettingsRow(L10n.Get("DesktopBorder"), null, border, 80),
            SettingsRow(L10n.Get("DesktopShadow"), null, shadow, 80)));

        save = async () =>
        {
            _uiPreferences.CloseToTray = closeToTray.IsOn;
            settings.Visible = show.IsOn;
            settings.AlwaysOnTop = mode.SelectedIndex == 1;
            settings.LockMode = lockMode.SelectedIndex switch { 1 => "position", 2 => "transparent", _ => "none" };
            settings.Style = style.SelectedIndex == 1 ? "minimal" : "apple";
            settings.Theme = theme.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
            settings.Opacity = (int)opacity.Value;
            settings.FontSize = (int)textSize.Value;
            settings.Border = border.IsOn;
            settings.Shadow = shadow.IsOn;
            if (startup.IsOn != startupState.Enabled) await WindowsStartup.SetEnabledAsync(startup.IsOn);
        };
        return page;
    }

    private static ToggleSwitch Toggle(bool value) => new() { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };

    private static ComboBox Choice(int selectedIndex, params string[] keys) => new()
    {
        Style = (Style)Application.Current.Resources["SettingsChoiceStyle"],
        ItemsSource = keys.Select(L10n.Get).ToArray(), SelectedIndex = selectedIndex
    };
}
