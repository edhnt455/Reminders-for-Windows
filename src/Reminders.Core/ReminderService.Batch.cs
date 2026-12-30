using System.Text.Json.Nodes;

namespace Reminders.Core;

public sealed partial class ReminderService
{
    // Keep one reversible action in this service instance only. Never undo an
    // advanced repeat or overwrite a schedule changed by another device.
    private sealed record Reversal(string Id, string? Due, string List, string? Parent, bool Completed);
    private sealed record UndoEntry(string Token, string Action, List<Reversal> Rows);
    private UndoEntry? lastAction;

    private JsonNode BatchEdit(JsonObject p)
    {
        var action = p.Required("action");
        var ids = p.Array("ids").Select(item => item?.GetValue<string>()).OfType<string>().Distinct().ToArray();
        if (ids.Length == 0 || action is not ("complete" or "delete" or "flag" or "unflag" or "move" or "schedule"))
            throw CoreException.Bad("Invalid selection").WithPresentation("ErrorReminderUnavailable");

        var result = cache.Transaction(() =>
        {
            var reverse = new List<Reversal>();
            var reversible = action is "complete" or "delete";
            var covered = new HashSet<string>();
            var selected = ids.Select(id => cache.Reminder(cache.ResolveId(id)))
                .Select(row => row is null || row.Flag("deleted") ? throw Unavailable() : row).ToArray();
            // Reduce overlapping selections to their roots before changing any list or parent link.
            var selectedIds = selected.Select(row => row.Required("id")).ToHashSet();
            foreach (var row in selected)
            {
                var id = row.Required("id");
                if (action is "move" or "complete" or "delete")
                {
                    var seen = new HashSet<string> { id };
                    var ancestorSelected = false;
                    for (var parent = row.Text("parent_id"); parent is not null && seen.Add(parent);)
                    {
                        var owner = cache.Reminder(parent);
                        if (owner is null || owner.Flag("deleted") || owner.Text("list_id") != row.Text("list_id")) break;
                        if (selectedIds.Contains(parent)) { ancestorSelected = true; break; }
                        parent = owner.Text("parent_id");
                    }
                    if (ancestorSelected) continue;
                }

                if (!covered.Add(id)) continue;
                IReadOnlyList<JsonObject>? family = null;
                var patch = new JsonObject { ["id"] = id };
                switch (action)
                {
                    case "complete":
                    case "delete":
                        if (action == "complete") patch["completed"] = true;
                        family = cache.Descendants(id, sameFamilyOnly: true);
                        foreach (var member in family.Prepend(row))
                        {
                            if (action == "complete" && member.Flag("completed")) continue;
                            if (action == "complete" && member["recurrence"] is not null) reversible = false;
                            reverse.Add(new(member.Required("id"), member.Text("due_date"), member.Required("list_id"),
                                member.Text("parent_id"), member.Flag("completed")));
                        }
                        break;
                    case "move": patch["list_id"] = p.Required("list_id"); break;
                    case "flag": case "unflag": patch["flagged"] = action == "flag"; break;
                    case "schedule":
                        var date = TimeUtil.Parse(p.Required("date")).LocalDateTime.Date;
                        var allDay = row.Flag("all_day") || row.Text("due_date") is null;
                        if (!allDay) date += TimeUtil.Parse(row.Required("due_date")).LocalDateTime.TimeOfDay;
                        patch["due_date"] = TimeUtil.Iso(TimeUtil.Anchor(date, TimeUtil.Zone()));
                        patch["all_day"] = allDay;
                        break;
                }
                if (action is "flag" or "unflag" or "schedule") LocalChangeOne(patch, "update");
                else ChangeFamily(patch, action == "delete" ? "delete" : "update", family);
            }
            if (covered.Count == 0) throw Unavailable();
            lastAction = reversible && reverse.Count > 0 ? new(Guid.NewGuid().ToString("N"), action, reverse) : null;
            return J.Node(new { undo = lastAction?.Token });
        });
        QueueSync();
        return result;
    }

    private static CoreException Unavailable() =>
        CoreException.Bad("This task is no longer available.").WithPresentation("ErrorReminderUnavailable");

    private JsonNode UndoAction(JsonObject p)
    {
        cache.Transaction(() =>
        {
            if (lastAction is not { } entry || entry.Token != p.Required("token")) throw Unavailable();
            var deleting = entry.Action == "delete";
            foreach (var before in entry.Rows)
            {
                var id = cache.ResolveId(before.Id);
                var row = cache.Reminder(id);
                if (row is null || row.Flag("deleted") != deleting || row.Flag("completed") != (!deleting || before.Completed)
                    || row.Text("due_date") != before.Due || row.Text("list_id") != before.List
                    || row.Text("parent_id") != (before.Parent is null ? null : cache.ResolveId(before.Parent))
                    || (!deleting && row["recurrence"] is not null)) throw Unavailable();
                var patch = new JsonObject { ["id"] = id };
                if (!deleting) patch["completed"] = false;
                LocalChangeOne(patch, deleting ? "restore" : "update");
            }
            lastAction = null;
            return true;
        });
        QueueSync();
        return J.Node(new { ok = true });
    }
}
