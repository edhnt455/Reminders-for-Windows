using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private const int WhatsNewRevision = 18;
    private bool _whatsNewPending;

    private void PrepareWhatsNew()
    {
        _whatsNewPending = _uiPreferences.ShouldOfferWhatsNew(WhatsNewRevision);
        // A fresh profile starts with these features, so establish its baseline before onboarding.
        if (!_whatsNewPending && _uiPreferences.LastSeenWhatsNewRevision < WhatsNewRevision)
            RememberWhatsNew();
    }

    private void RememberWhatsNew()
    {
        _uiPreferences.LastSeenWhatsNewRevision = WhatsNewRevision;
        SaveUiPreferences();
    }

    private async Task ShowWhatsNewAsync()
    {
        if (!_whatsNewPending) return;
        if (_windowClosed || !AppWindow.IsVisible || _dialogOpen || AppTourActive || _accountBusy || _verificationBusy || Root.XamlRoot is null) return;

        _whatsNewPending = false;
        _dialogOpen = true;
        var openSettings = false;
        try
        {
            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(SettingsCard(L10n.Get("CalendarView"), SettingsDescription(L10n.Get("WhatsNewCalendar"))));
            content.Children.Add(SettingsCard(L10n.Get("BulkEdit"), SettingsDescription(L10n.Get("WhatsNewTools"))));
            content.Children.Add(SettingsCard(L10n.Get("SignInToICloud"), SettingsDescription(L10n.Get("WhatsNewSignIn"))));
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                FlowDirection = Root.FlowDirection,
                Title = L10n.Get("WhatsNewTitle"),
                Content = new ScrollViewer { Content = content, MaxHeight = 440 },
                PrimaryButtonText = AuthGate.Visibility == Visibility.Collapsed ? L10n.Get("Settings") : "",
                CloseButtonText = L10n.Get("Done"),
                DefaultButton = ContentDialogButton.Close
            };
            var result = await dialog.ShowAsync();
            if (_windowClosed) return;
            RememberWhatsNew();
            openSettings = result == ContentDialogResult.Primary;
        }
        catch (Exception error)
        {
            AppLog.Error("Could not show or save What's new", error);
            if (!_windowClosed)
            {
                if (AuthGate.Visibility == Visibility.Visible)
                {
                    GateError.Message = L10n.Error(error);
                    GateError.IsOpen = true;
                }
                else ShowInfo(L10n.Get("WhatsNewTitle"), L10n.Error(error), InfoBarSeverity.Error);
            }
        }
        finally { _dialogOpen = false; }

        if (openSettings) await ShowSettingsAsync();
    }
}
