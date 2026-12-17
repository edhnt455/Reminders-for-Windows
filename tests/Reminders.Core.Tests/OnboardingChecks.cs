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

        check(upgraded.CloseToTray && upgraded.DesktopWidget.Visible && !upgraded.DesktopWidget.AlwaysOnTop
            && upgraded.DesktopWidget.Selection == "today",
            "Profiles without widget settings default to showing today's reminders");
        upgraded.CloseToTray = false;
        upgraded.DesktopWidget = new()
        {
            Visible = false, AlwaysOnTop = true, Selection = "list:work", X = -610, Y = 120, Width = 420, Height = 520,
            Style = "minimal", Theme = "dark", LockMode = "transparent", Opacity = 42, FontSize = 17, Border = false, Shadow = false
        };
        var restoredDesktop = RoundTrip(upgraded);
        check(!restoredDesktop.CloseToTray && restoredDesktop.DesktopWidget == upgraded.DesktopWidget,
            "The next launch restores the widget configuration including secondary-monitor coordinates");
        check(fresh.DesktopWidget.Visible && RoundTrip(fresh).DesktopWidget == new DesktopWidgetPreferences(),
            "Widget settings are isolated from welcome and app tour progress");

        var widget = restoredDesktop.DesktopWidget;
        widget.ResizeFromBottomLeft((-610, 120, 525, 650), -50, 125, 1.25);
        check(widget.X == -660 && widget.Width == 460, "Dragging left widens the widget around its fixed right edge at 125% DPI");
        check(widget.Y == 120 && widget.Height == 620 && RoundTrip(restoredDesktop).DesktopWidget == widget,
            "Dragging down keeps the top fixed and persists the chosen size across launches");
        widget.ResizeFromBottomLeft((-610, 120, 525, 650), 400, -600, 1.25);
        check(widget.X == -385 && widget.Width == 240 && widget.Height == 150, "Minimum dimensions preserve the right edge");

        var order = WidgetOrder.Move(["expired", "x", "y"], ["a", "b", "c", "x", "y"], ["a", "b", "c"], 0, 2);
        check(order.SequenceEqual(["x", "y", "b", "c", "a"]), "Moving down preserves other groups and drops stale IDs");
        upgraded.WidgetOrders["today"] = order;
        var saved = RoundTrip(upgraded).WidgetOrders;
        check(!saved.ContainsKey("all") && WidgetOrder.Apply<string>(["a", "new", "b", "c"], saved["today"], id => id)
            .SequenceEqual(["b", "new", "c", "a"]), "Widget order survives restart per view and keeps new reminders in date order");
        check(WidgetOrder.Move(order, order, ["b", "c", "a"], 2, 0).SequenceEqual(["x", "y", "a", "b", "c"]),
            "Moving up restores the original group order");

        const int whatsNewRevision = 10;
        check(new UiPreferenceData { LastSeenWhatsNewRevision = 9 }.ShouldOfferWhatsNew(whatsNewRevision),
            "Returning desktop widget users see the widget reordering highlight");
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
