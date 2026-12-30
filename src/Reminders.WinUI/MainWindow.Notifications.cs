using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Reminders.Windows.Services;
using System.Security.Principal;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private int? _registrationError;
    private string? _lastReminderResult;
    private string? _lastTestResult;
    private string? _lastNotificationLog;

    private static (AppNotificationSetting? Setting, string Description) ReadPermission()
    {
        try
        {
            var setting = AppNotificationManager.Default.Setting;
            var key = setting switch
            {
                AppNotificationSetting.Enabled => "NotifyAllowed",
                AppNotificationSetting.DisabledForApplication => "NotifyAppBlocked",
                AppNotificationSetting.DisabledForUser => "NotifyUserBlocked",
                AppNotificationSetting.DisabledByGroupPolicy => "NotifyPolicyBlocked",
                AppNotificationSetting.DisabledByManifest => "NotifyManifestBlocked",
                AppNotificationSetting.Unsupported => "NotifyUnsupported",
                _ => "NotifyUnknown"
            };
            return (setting, L10n.Get(key));
        }
        catch (Exception error) { return (null, $"{L10n.Get("NotifyUnknown")} (0x{error.HResult:X8})"); }
    }

    private bool TryShowNotification(string title, string body, bool test = false, JsonElement tokens = default)
    {
        var permission = ReadPermission();
        var availability = permission.Setting switch
        {
            AppNotificationSetting.Enabled => NotificationAvailability.WindowsAndTray,
            AppNotificationSetting.Unsupported => NotificationAvailability.TrayOnly,
            _ => NotificationAvailability.Blocked
        };
        var delivery = NotificationDelivery.Send(availability, () =>
        {
            var builder = new AppNotificationBuilder().AddText(title).AddText(body);
            switch (_settings.Number("sound"))
            {
                case 1: builder.SetAudioEvent(AppNotificationSoundEvent.Reminder); break;
                case 2: builder.SetAudioEvent(AppNotificationSoundEvent.IM); break;
                case 3: builder.MuteAudio(); break;
                case 4 when DesktopIntegration.Packaged:
                    builder.SetAudioUri(new Uri("ms-appx:///Assets/Chime.wav"));
                    break;
            }
            if (tokens.ValueKind == JsonValueKind.Array && tokens.GetArrayLength() == 1)
            {
                var token = tokens[0].GetString()!;
                void Add(string label, string action) => builder.AddButton(new AppNotificationButton(L10n.Get(label))
                    .AddArgument("action", action).AddArgument("token", token));
                Add("CompleteAction", "complete");
                Add("SnoozeAction", "snooze");
                Add("ReminderSectionTomorrow", "tomorrow");
            }
            var notification = builder.BuildNotification();
            AppNotificationManager.Default.Show(notification);
            return notification.Id;
        }, () => _tray?.TryNotify(title, body) == true);
        var status = delivery.Route switch
        {
            NotificationRoute.Windows => L10n.Get("NotifyAccepted"),
            NotificationRoute.Tray => L10n.Get("NotifyTrayAccepted"),
            NotificationRoute.Failed => L10n.Get("NotifyFailed"),
            _ => permission.Description
        };
        var details = availability == NotificationAvailability.TrayOnly
            ? $"{permission.Description} {delivery.Details}".TrimEnd()
            : delivery.Details;
        var result = $"{DateTime.Now:G} · {status} {details}".TrimEnd();
        if (test) _lastTestResult = result;
        else _lastReminderResult = result;

        // Do not log reminder titles, notes, or identifiers. Suppress repeated blocked checks.
        var log = $"Notification {(test ? "test" : "reminder")} setting={permission.Setting?.ToString() ?? permission.Description} route={delivery.Route} {delivery.Details}";
        if (test || delivery.Accepted || log != _lastNotificationLog) AppLog.Info(log);
        _lastNotificationLog = log;
        return delivery.Accepted;
    }

    private Border NotificationDiagnosticsCard()
    {
        var test = SettingsAction(L10n.Get("NotifyTest"));
        var report = SettingsDescription("");
        report.IsTextSelectionEnabled = true;
        report.TextWrapping = TextWrapping.Wrap;
        void Refresh()
        {
            string elevation;
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                elevation = L10n.Get(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
                    ? "NotifyElevated" : "NotifyStandard");
            }
            catch (Exception error) { elevation = $"{L10n.Get("NotifyUnknown")} (0x{error.HResult:X8})"; }
            var registration = _notificationsRegistered ? L10n.Get("NotifyRegistered")
                : _registrationError is int code ? $"{L10n.Get("NotifyRegistrationFailed")} (0x{code:X8})" : L10n.Get("NotifyUnknown");
            var lines = new List<string>
            {
                ReadPermission().Description, registration, elevation,
                L10n.Get("NotifyLast") + " · " + (_lastReminderResult ?? "—")
            };
            if (_lastTestResult is not null) lines.Add(L10n.Get("NotifyTestTitle") + " · " + _lastTestResult);
            report.Text = string.Join(Environment.NewLine, lines);
        }
        test.Click += (_, _) =>
        {
            _nextRegistrationAttempt = default;
            TryRegisterNotifications();
            TryShowNotification(L10n.Get("NotifyTestTitle"), L10n.Get("NotifyTestBody"), test: true);
            Refresh();
        };
        Refresh();
        return SettingsCard(L10n.Get("NotifyDiagnostics"), report, test);
    }
}
