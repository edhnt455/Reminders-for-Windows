using System.Globalization;
using System.Text.Json.Nodes;

namespace Reminders.Core;

internal static class TimeUtil
{
    public static TimeZoneInfo Zone(string? name = null)
    {
        if (name is not null) { try { return TimeZoneInfo.FindSystemTimeZoneById(name); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { } }
        return TimeZoneInfo.Local;
    }
    public static DateTimeOffset Anchor(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        for (var i = 0; i < 180 && zone.IsInvalidTime(wall); i++) wall = wall.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset).ToUniversalTime();
    }
    public static DateTimeOffset Parse(string value)
    {
        var explicitZone = value.EndsWith('Z') || (value.Length > 10 && (value[10..].Contains('+') || value[10..].Contains('-')));
        if (explicitZone && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)) return instant.ToUniversalTime();
        if (DateTime.TryParseExact(value, ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall)) return Anchor(wall, Zone());
        throw CoreException.Bad("invalid due date").WithPresentation("ErrorInvalidDueDate");
    }
    public static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
    public static string Now => Iso(DateTimeOffset.UtcNow);
    public static string Tomorrow => Iso(Anchor(TimeZoneInfo.ConvertTime(DateTimeOffset.Now, Zone()).Date.AddDays(1), Zone()));
    public static DateTimeOffset FromCloudTimestamp(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    public static long ToCloudTimestamp(DateTimeOffset instant) => instant.ToUnixTimeMilliseconds();
    public static DateTimeOffset CloudDate(DateTime date) => new(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero);
    // Floating due times store local clock components in a UTC timestamp.
    public static DateTimeOffset CloudWallTime(DateTimeOffset instant, TimeZoneInfo zone) =>
        new(TimeZoneInfo.ConvertTime(instant, zone).DateTime, TimeSpan.Zero);
    public static string? Normalize(JsonNode? value, bool allDay)
    {
        if (value is null || value.ToString() == "") return null;
        DateTimeOffset instant;
        if (value is JsonValue v && v.TryGetValue<long>(out var ms))
        {
            try { instant = DateTimeOffset.FromUnixTimeMilliseconds(ms); }
            catch (ArgumentOutOfRangeException) { throw CoreException.Bad("due date is outside the supported range").WithPresentation("ErrorDueDateOutsideRange"); }
        }
        else if (value is JsonValue text && text.TryGetValue<string>(out var raw)) instant = Parse(raw);
        else throw CoreException.Bad("due date must be ISO-8601 or epoch millis").WithPresentation("ErrorInvalidDueDateFormat");
        if (allDay) instant = Anchor(TimeZoneInfo.ConvertTime(instant, Zone()).Date, Zone());
        return Iso(instant);
    }
    public static DateTimeOffset NotifyAt(string due, bool allDay, int minutes = 540) => allDay ? Anchor(TimeZoneInfo.ConvertTime(Parse(due), Zone()).Date.AddMinutes(Math.Clamp(minutes, 0, 1439)), Zone()) : Parse(due);
}
