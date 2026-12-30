using System.Text.Json.Nodes;

namespace Reminders.Core;

public sealed partial class ReminderService
{
    // Planning is repeatable. Only a successful Windows submission consumes an alert.
    private JsonNode Notifications(JsonObject p)
    {
        var settings = cache.Settings; var toasts = new JsonArray();
        if (cache.Meta("signed_out") == "1" || !settings.Flag("notifications_enabled")) return new JsonObject { ["toasts"] = toasts };
        var now = p.Text("now") is { } raw ? TimeUtil.Parse(raw) : DateTimeOffset.UtcNow;
        var cutoff = now.AddMinutes(-Math.Clamp(p.Number("stale_after_minutes", settings.Number("stale_after_minutes", 60)), 1, 1440));
        var due = cache.Query("SELECT * FROM reminders WHERE deleted=0 AND completed=0 AND notified=0 AND due_date IS NOT NULL AND due_date<=@p0 ORDER BY due_date", TimeUtil.Iso(now)); var missed = new List<JsonNode>(); var fresh = new List<JsonNode>();
        foreach (var r in due.OfType<JsonObject>())
        {
            var alert = r.Text("snooze_until") is { } snooze
                ? TimeUtil.Parse(snooze)
                : TimeUtil.NotifyAt(r.Required("due_date"), r.Flag("all_day"), (int)settings.Number("all_day_minutes", 540));
            if (alert > now) continue;
            if (r.Text("alert_token") is null)
            {
                var token = Guid.NewGuid().ToString("N");
                cache.Execute("UPDATE reminders SET alert_token=@p0 WHERE id=@p1", token, r.Required("id"));
                r["alert_token"] = token;
            }
            (alert < cutoff ? missed : fresh).Add(r);
        }
        static JsonNode Summary(List<JsonNode> reminders, bool missed)
        {
            var names = reminders.Take(3).Select(r => r.Text("title")).Where(s => !string.IsNullOrEmpty(s)).ToArray();
            var count = reminders.Count;
            var title = (missed, count) switch
            {
                (true, 1) => "1 reminder was due while you were away",
                (true, _) => $"{count} reminders were due while you were away",
                _ => $"{count} reminders are due"
            };
            return J.Node(new
            {
                title,
                body = string.Join(", ", names) + (missed && count > 3 ? $", and {count - 3} more" : ""),
                reminder_id = (string?)null, kind = "summary", summary_kind = missed ? "missed" : "due", count, names,
                tokens = reminders.Select(r => r.Required("alert_token")).ToArray()
            });
        }
        if (missed.Count > 0) toasts.Add(Summary(missed, true));
        if (fresh.Count > Math.Clamp(p.Number("max_individual", settings.Number("max_individual_toasts", 3)), 1, 10))
            toasts.Add(Summary(fresh, false));
        else foreach (var reminder in fresh)
        {
            var rawTitle = reminder.Text("title");
            var dueAt = TimeZoneInfo.ConvertTime(TimeUtil.Parse(reminder.Required("due_date")), TimeUtil.Zone());
            var allDay = reminder.Flag("all_day");
            toasts.Add(J.Node(new
            {
                title = string.IsNullOrEmpty(rawTitle) ? "Reminder" : rawTitle,
                body = allDay ? dueAt.ToString("ddd dd MMM") : $"{dueAt:ddd dd MMM}, {dueAt:t}",
                reminder_id = reminder.Text("id"), kind = "reminder", tokens = new[] { reminder.Required("alert_token") }, raw_title = rawTitle, due_at = dueAt, all_day = allDay
            }));
        }
        return J.Node(new { toasts, planned_ids = missed.Concat(fresh).Select(r => r.Required("id")).ToArray() });
    }

    private JsonNode AcknowledgeNotification(JsonObject p) => cache.Transaction(() =>
    {
        foreach (var token in p.Array("tokens"))
            cache.Execute("UPDATE reminders SET notified=1 WHERE alert_token=@p0", token?.GetValue<string>());
        return J.Node(new { ok = true });
    });

    private JsonNode NotificationAction(JsonObject p)
    {
        var action = p.Required("action");
        var applied = cache.Transaction(() =>
        {
            if (cache.Meta("signed_out") == "1" || !cache.Settings.Flag("notifications_enabled")) return false;
            var token = p.Required("token", 32);
            var row = cache.Query("SELECT id FROM reminders WHERE alert_token=@p0 AND completed=0 AND deleted=0", token).FirstOrDefault();
            if (row?.Text("id") is not { } id) return false;
            if (action == "complete")
                ChangeFamily(new JsonObject { ["id"] = id, ["completed"] = true }, "update");
            else if (action is "snooze" or "tomorrow")
            {
                var now = DateTimeOffset.UtcNow;
                var next = action == "snooze" ? now.AddMinutes(10)
                    : TimeUtil.Anchor(now.LocalDateTime.Date.AddDays(1).AddMinutes(cache.Settings.Number("all_day_minutes", 540)), TimeUtil.Zone());
                cache.Execute("UPDATE reminders SET notified=0,snooze_until=@p0,alert_token=NULL WHERE id=@p1", TimeUtil.Iso(next), id);
            }
            else return false;
            return true;
        });
        if (applied && action == "complete") QueueSync();
        return J.Node(new { applied });
    }
}
