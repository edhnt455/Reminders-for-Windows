namespace Reminders.Windows.Services;

internal enum NotificationRoute { Blocked, Windows, Tray, Failed }

internal readonly record struct NotificationDelivery(NotificationRoute Route, string Details)
{
    public bool Accepted => Route is NotificationRoute.Windows or NotificationRoute.Tray;

    // Never use a second route when permission is denied or cannot be verified.
    public static NotificationDelivery Send(bool allowed, Func<uint> show, Func<bool> tray)
    {
        if (!allowed) return new(NotificationRoute.Blocked, "");
        string reason;
        try
        {
            var id = show();
            if (id != 0) return new(NotificationRoute.Windows, $"ID {id}");
            reason = "ID 0";
        }
        catch (Exception error) { reason = $"0x{error.HResult:X8}"; }
        try
        {
            if (tray()) return new(NotificationRoute.Tray, reason);
        }
        catch (Exception error) { reason += $" / 0x{error.HResult:X8}"; }
        return new(NotificationRoute.Failed, reason);
    }
}
