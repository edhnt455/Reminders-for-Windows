using System.Globalization;
using System.Text.RegularExpressions;

namespace Reminders.Windows.Services;

internal sealed record ReminderTitle(string Title, QuickSchedule? Schedule, long? Priority)
{
    // A space-delimited marker is intentional. Preserve punctuation in "Great news!".
    private static readonly Regex Marker = new(@"(?<!\S)!{1,3}(?!\S)");

    public static ReminderTitle Parse(string input, DateTime today, CultureInfo? culture = null)
    {
        var title = input.Trim();
        var marker = Marker.Match(title);
        long? priority = null;
        if (marker.Success && marker.Length < title.Length && !marker.NextMatch().Success)
        {
            priority = marker.Length switch { 1 => 9, 2 => 5, _ => 1 };
            var before = title[..marker.Index].TrimEnd();
            var after = title[(marker.Index + marker.Length)..].TrimStart();
            title = (before + " " + after).Trim();
        }
        var schedule = QuickSchedule.Parse(title, today, culture);
        return new(schedule?.Title ?? title, schedule, priority);
    }
}

// Only interpret a complete suffix. The user can keep the literal text instead.
internal sealed record QuickSchedule(string Title, DateTime Day, TimeSpan? Time)
{
    private static readonly Regex Suffix = new(
        @"\s+(?:on\s+)?(?<day>today|tomorrow|monday|tuesday|wednesday|thursday|friday|saturday|sunday|" +
        @"\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}(?:/\d{4})?)" +
        @"(?:(?:\s*@\s*|\s+(?:at\s+)?)(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ampm>am|pm)?)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public static QuickSchedule? Parse(string input, DateTime today, CultureInfo? culture = null)
    {
        input = input.Trim();
        var match = Suffix.Match(input);
        if (!match.Success || match.Index == 0) return null;
        var day = match.Groups["day"].Value.ToLowerInvariant();
        var date = today.Date;
        if (day == "tomorrow") date = date.AddDays(1);
        else if (Enum.TryParse<DayOfWeek>(day, true, out var weekday))
            date = date.AddDays(((int)weekday - (int)date.DayOfWeek + 6) % 7 + 1);
        else if (day.Contains('/'))
        {
            var pattern = (culture ?? CultureInfo.CurrentCulture).DateTimeFormat.ShortDatePattern;
            var format = pattern.IndexOf('d') < pattern.IndexOf('M') ? "d/M/yyyy" : "M/d/yyyy";
            var hasYear = day.Count(c => c == '/') == 2;
            // Search for the next valid calendar date, including leap days.
            for (var year = today.Year; ; year++)
            {
                if (year > today.Year + 8) return null;
                var candidate = hasYear ? day : $"{day}/{year}";
                if (DateTime.TryParseExact(candidate, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                    && (hasYear || date >= today.Date)) break;
                if (hasYear) return null;
            }
        }
        else if (day != "today" && !DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date)) return null;
        if (date.Year is < 1900 or > 2100) return null;
        TimeSpan? time = null;
        if (match.Groups["h"].Success)
        {
            if (!int.TryParse(match.Groups["h"].Value, out var hour) || hour > 23) return null;
            var minute = 0;
            if (match.Groups["m"].Success && (!int.TryParse(match.Groups["m"].Value, out minute) || minute > 59)) return null;
            var period = match.Groups["ampm"].Value.ToLowerInvariant();
            if (period.Length > 0)
            {
                if (hour is < 1 or > 12) return null;
                hour = hour % 12 + (period == "pm" ? 12 : 0);
            }
            time = new(hour, minute, 0);
        }
        return new(input[..match.Index].TrimEnd(), date, time);
    }

    public string Preview => Time is { } time ? Day.Add(time).ToString("f") : Day.ToString("D");
}
