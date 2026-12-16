using System.Text.Json;
using Reminders.Windows.Services;

internal static class OnboardingChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var fresh = new UiPreferenceData();
        check(fresh.ShouldShowWelcome && !fresh.ICloudSetupCompleted, "New installs see the welcome before iCloud setup");
        check(!fresh.ShouldOfferAppTour(authenticated: false), "Cached or signed-out sessions do not start the first-login tour");
        check(fresh.ShouldOfferAppTour(authenticated: true), "A successful first login offers the app tour");

        fresh.WelcomeCompleted = true;
        var continued = RoundTrip(fresh);
        check(!continued.ShouldShowWelcome && !continued.ICloudSetupCompleted,
            "Continuing the welcome persists without claiming that iCloud setup is complete");
        check(continued.ShouldOfferAppTour(authenticated: true), "Completing the welcome does not consume the login tour");

        continued.AppTourCompleted = true;
        var finished = RoundTrip(continued);
        check(finished.AppTourCompleted && !finished.ShouldOfferAppTour(authenticated: true),
            "Finishing or skipping the tour is remembered across launches");
        check(!finished.ShouldOfferAppTour(authenticated: false), "Signing out does not reenable a completed tour");

        var upgraded = JsonSerializer.Deserialize<UiPreferenceData>("""
            {"ICloudSetupCompleted":true,"InterfaceStyle":"apple","DetailPaneFraction":0.4,"navigation_pane_open":false}
            """)!;
        check(!upgraded.ShouldShowWelcome, "Existing users bypass the new welcome when upgrading");
        check(upgraded.ShouldOfferAppTour(authenticated: true), "Existing users can discover the tour after an authenticated launch");
        var preserved = RoundTrip(upgraded);
        check(preserved.InterfaceStyle == "apple" && preserved.DetailPaneFraction == 0.4 && !preserved.NavigationPaneOpen,
            "Saving onboarding progress preserves appearance and layout preferences");
        check(!JsonSerializer.Serialize(preserved).Contains("ShouldShowWelcome", StringComparison.Ordinal),
            "Derived onboarding decisions are not stored as preferences");
        check(JsonSerializer.Deserialize<UiPreferenceData>("{}")!.ShouldShowWelcome,
            "Older preferences without completed setup still enter the welcome");

        check(upgraded.CloseToTray && !upgraded.DesktopWidget.Visible && !upgraded.DesktopWidget.AlwaysOnTop
            && upgraded.DesktopWidget.Selection == "today",
            "Existing preferences default to tray close, with the widget hidden until enabled");
        upgraded.CloseToTray = false;
        upgraded.DesktopWidget = new()
        {
            Visible = true, AlwaysOnTop = true, Selection = "list:work", X = -610, Y = 120, Width = 420, Height = 520,
            Style = "minimal", Theme = "dark", LockMode = "transparent", Opacity = 42, FontSize = 17, Border = false, Shadow = false
        };
        var restoredDesktop = RoundTrip(upgraded);
        check(!restoredDesktop.CloseToTray && restoredDesktop.DesktopWidget == upgraded.DesktopWidget,
            "The next launch restores the widget configuration including secondary-monitor coordinates");
        check(RoundTrip(fresh).DesktopWidget == new DesktopWidgetPreferences(),
            "Widget settings are isolated from welcome and app tour progress");

        const int whatsNewRevision = 1;
        var newInstall = new UiPreferenceData();
        check(!newInstall.ShouldOfferWhatsNew(whatsNewRevision), "Fresh profiles go straight to the welcome");
        check(upgraded.ShouldOfferWhatsNew(whatsNewRevision), "An existing profile sees the first update highlights");
        upgraded.LastSeenWhatsNewRevision = whatsNewRevision;
        var acknowledged = RoundTrip(upgraded);
        check(!acknowledged.ShouldOfferWhatsNew(whatsNewRevision), "Acknowledgement prevents the same highlights after restart");
        check(!acknowledged.ShouldOfferWhatsNew(whatsNewRevision - 1), "Downgrading does not replay older highlights");
        check(acknowledged.ShouldOfferWhatsNew(whatsNewRevision + 1), "The next highlight revision shows once");
        newInstall.LastSeenWhatsNewRevision = whatsNewRevision;
        newInstall.WelcomeCompleted = true;
        check(!RoundTrip(newInstall).ShouldOfferWhatsNew(whatsNewRevision), "Completing welcome does not replay the installed revision");
    }

    private static UiPreferenceData RoundTrip(UiPreferenceData value) =>
        JsonSerializer.Deserialize<UiPreferenceData>(JsonSerializer.Serialize(value))!;
}
