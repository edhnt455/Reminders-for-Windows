namespace Reminders.Windows.Services;

internal enum NotificationRoute { Blocked, Windows, Tray, Failed }
internal enum NotificationAvailability { Blocked, WindowsAndTray, TrayOnly }

internal readonly record struct NotificationDelivery(NotificationRoute Route, string Details)
{
    public bool Accepted => Route is NotificationRoute.Windows or NotificationRoute.Tray;

    public static NotificationDelivery Send(NotificationAvailability availability, Func<uint> show, Func<bool> tray)
    {
        if (availability == NotificationAvailability.Blocked) return new(NotificationRoute.Blocked, "");
        var reason = "";
        if (availability == NotificationAvailability.WindowsAndTray)
        {
            try
            {
                var id = show();
                if (id != 0) return new(NotificationRoute.Windows, $"ID {id}");
                reason = "ID 0";
            }
            catch (Exception error) { reason = $"0x{error.HResult:X8}"; }
        }
        try
        {
            if (tray()) return new(NotificationRoute.Tray, reason);
        }
        catch (Exception error)
        {
            var trayError = $"0x{error.HResult:X8}";
            reason = reason.Length == 0 ? trayError : $"{reason} / {trayError}";
        }
        return new(NotificationRoute.Failed, reason);
    }
}
