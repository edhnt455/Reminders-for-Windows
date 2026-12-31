namespace Reminders.Windows.Services;

internal static class NoteDates
{
    // Missing and legacy timestamps still belong in All notes, never on a fabricated day.
    public static DateTime? LocalTime(long milliseconds) => milliseconds is > 0 and < 253402300800000
        ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).LocalDateTime
        : null;
}
