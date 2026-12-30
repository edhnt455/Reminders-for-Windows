using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using Reminders.Core;
using Reminders.Windows.Services;

internal static class DesktopChangesChecks
{
    private static void CheckShortcuts(Action<bool, string> check)
    {
        var original = QuickAddShortcut.Default;
        check(original.ToString() == "Ctrl+Alt+R" && original.Flags == 0x4003 && original.VirtualKey == 'R',
            "existing hotkey remains the default and ignores key repeat");
        foreach (var invalid in new[] { "", "X", "Win+R", "Ctrl+Alt+", "Ctrl+Shift+F12", "Alt+F0", "Ctrl+Ctrl+X" })
            check(QuickAddShortcut.FromSetting(invalid) == original, "invalid saved shortcut falls back safely");
        var combinations = new HashSet<(uint, uint)>();
        foreach (var modifiers in QuickAddShortcut.ModifierChoices)
        foreach (var key in QuickAddShortcut.KeyChoices)
        {
            var choice = new QuickAddShortcut(modifiers, key);
            check(QuickAddShortcut.FromSetting(choice.ToString()) == choice && combinations.Add((choice.Flags, choice.VirtualKey)),
                "each shortcut round-trips with distinct Windows keys");
        }
        var replacement = QuickAddShortcut.FromSetting("Ctrl+Shift+F11");
        var taken = QuickAddShortcut.FromSetting("Alt+Shift+Space");
        check(replacement.Flags == 0x4006 && replacement.VirtualKey == 0x7A && taken.VirtualKey == 0x20, "function key and space codes");

        var registered = new Dictionary<int, QuickAddShortcut>();
        var binding = new ShortcutRegistration((id, keys) => keys != taken && registered.TryAdd(id, keys),
            id => check(registered.Remove(id), "only release registered shortcuts"));
        check(binding.Apply(original) && binding.Apply(original) && registered.Count == 1, "reapplying a shortcut is idempotent");
        var first = (nuint)registered.Keys.Single();
        check(!binding.TryReserve(taken) && binding.Handles(first) && registered.Values.Single() == original,
            "collision keeps current shortcut active");
        check(binding.TryReserve(replacement) && registered.Count == 2 && binding.Handles(first)
            && registered.Keys.Count(id => binding.Handles((nuint)id)) == 1, "only old shortcut handles messages until saved");
        binding.CancelReservation();
        check(registered.Values.Single() == original && binding.Handles(first), "failed save releases only the new shortcut");
        check(binding.TryReserve(replacement) && binding.Apply(replacement) && registered.Values.Single() == replacement
            && !binding.Handles(first) && binding.Handles((nuint)registered.Keys.Single()), "remap releases the old key and ignores stale messages");
        check(binding.Apply(original) && registered.Values.Single() == original, "reset restores default binding");
        check(binding.TryReserve(replacement) && binding.Apply(null) && registered.Count == 0 && !binding.Handles(first),
            "disabling quick add or closing the app releases both keys");
    }

    internal static async Task RunAsync(string directory, Action<bool, string> check)
    {
        CheckShortcuts(check);
        var today = new DateTime(2026, 12, 18);
        var us = CultureInfo.GetCultureInfo("en-US");
        var example = ReminderTitle.Parse("Call the Doctor on 12/3 @ 4PM", today, us);
        check(example.Title == "Call the Doctor" && example.Schedule == new QuickSchedule("Call the Doctor",
            new DateTime(2027, 12, 3), TimeSpan.FromHours(16)), "US date with on, @ and year rollover");
        check(ReminderTitle.Parse("Visit 12/3 @4:15pm", today, CultureInfo.GetCultureInfo("en-GB")).Schedule
            == new QuickSchedule("Visit", new DateTime(2027, 3, 12), new TimeSpan(16, 15, 0)), "regional date order");
        check(ReminderTitle.Parse("Visit on 12/3/2025 at 09:30", today, us).Schedule?.Day == new DateTime(2025, 12, 3),
            "explicit year is preserved");
        check(ReminderTitle.Parse("Pay on 2/29", today, us).Schedule?.Day == new DateTime(2028, 2, 29), "next leap day");
        check(ReminderTitle.Parse("Call 12/18", today, us).Schedule?.Day == today, "today does not roll over");
        foreach (var (marker, expected) in new[] { ("!", 9L), ("!!", 5L), ("!!!", 1L) })
        {
            foreach (var raw in new[] { $"{marker} Call the Doctor on 12/3 @ 4PM", $"Call the Doctor {marker} on 12/3 @ 4PM", $"Call the Doctor on 12/3 @ 4PM {marker}" })
                check(ReminderTitle.Parse(raw, today, us) == example with { Priority = expected }, "priority and date together");
            check(ReminderTitle.Parse($"Get groceries {marker}", today) == new ReminderTitle("Get groceries", null, expected),
                "priority without date");
        }
        foreach (var raw in new[] { "Great news!", "Wow!!!", "!!!", "What !!!!", "What ! !!", "Call on 2/30 @ 4PM", "Meet 12/3 @ 25:45" })
            check(ReminderTitle.Parse(raw, today, us) == new ReminderTitle(raw, null, null), "literal or invalid title preserved");
        var parsed = QuickSchedule.Parse("Physics homework tomorrow at 8pm", today);
        check(parsed == new QuickSchedule("Physics homework", today.AddDays(1), new TimeSpan(20, 0, 0)), "quick add title and PM");
        check(QuickSchedule.Parse("Water plants Friday", today)?.Day == today.AddDays(7), "next weekday");
        check(QuickSchedule.Parse("Travel 2027-01-02 00:15", today)?.Time == TimeSpan.FromMinutes(15), "ISO and 24 hour");
        check(QuickSchedule.Parse("Submit today at 12am", today)?.Time == TimeSpan.Zero, "midnight suffix");
        foreach (var literal in new[] { "tomorrow", "Call today at 9:60", "Finish today at 13pm", "Meet tomorrow morning", "Trip 2026-02-29" })
            check(QuickSchedule.Parse(literal, today) is null, "ambiguous or invalid input stays intact");

        await using var service = new ReminderService(directory, new MemorySecrets());
        await service.StartAsync();
        async Task<JsonNode> Call(string method, object? args = null) =>
            JsonNode.Parse((await service.CallAsync(method, JsonSerializer.SerializeToElement(args ?? new { }))).GetRawText())!;
        async Task Reject(string method, object args)
        {
            try { await Call(method, args); check(false, "expected refusal"); }
            catch (CoreException) { check(true, "invalid or stale batch rejected"); }
        }
        async Task<string> Create(string title, string? parent = null, string? due = null, bool allDay = false) =>
            (await Call("create_reminder", new { title, list_id = "one", parent_id = parent, due_date = due, all_day = allDay })).Required("id");
        Task<JsonNode> Row(string id) => Call("reminder", new { id });
        Task<JsonNode> Plan(string now) => Call("due_notifications", new { now });
        var defaults = await Call("settings");
        check(!defaults.Flag("quick_add") && defaults.Text("quick_add_shortcut") == QuickAddShortcut.Default.ToString(),
            "older profiles get opt-in quick add with the original combination");
        await Call("set_settings", new { quick_add = true, quick_add_shortcut = "Ctrl+Shift+8" });
        await Call("set_settings", new { quick_add = false });
        check((await Call("settings")).Text("quick_add_shortcut") == "Ctrl+Shift+8", "disabling quick add preserves the chosen keys");
        var id = await Create("Alert", due: "2026-01-05", allDay: true);
        await Call("set_settings", new { all_day_minutes = 450 });
        check((await Plan("2026-01-05T07:29")).Array("toasts").Count == 0, "all-day custom alert waits");
        var toast = (await Plan("2026-01-05T07:30")).Array("toasts")[0]!;
        var token = toast.Array("tokens")[0]!.ToString();
        await Call("update_reminder", new { id, due_date = "2026-01-06" });
        await Call("ack_notification", new { tokens = new[] { token } });
        check(!(await Call("notification_action", new { action = "complete", token })).Flag("applied"), "stale button cannot complete rescheduled task");
        var next = (await Plan("2026-01-06T07:30")).Array("toasts").Single()!.Array("tokens")[0]!.ToString();
        check(token != next, "stale acknowledgment cannot swallow new occurrence");
        var dueDate = (await Row(id)).Text("due_date");
        var pending = (await Call("sync_status")).Number("pending_pushes");
        check((await Call("notification_action", new { action = "snooze", token = next })).Flag("applied"), "snooze applied");
        check((await Row(id)).Text("due_date") == dueDate && pending == (await Call("sync_status")).Number("pending_pushes"),
            "snooze preserves due date and outbox");
        var snoozed = (await Row(id)).Required("snooze_until");
        check((await Plan(TimeUtil.Iso(TimeUtil.Parse(snoozed).AddSeconds(-1)))).Array("toasts").Count == 0, "no early snooze");
        var active = (await Plan(snoozed)).Array("toasts").Single()!.Array("tokens")[0]!.ToString();
        check((await Call("notification_action", new { action = "tomorrow", token = active })).Flag("applied"), "tomorrow applied");
        var tomorrow = (await Row(id)).Required("snooze_until");
        check(TimeUtil.Parse(tomorrow).LocalDateTime.Date == DateTime.Today.AddDays(1), "tomorrow uses local day");
        active = (await Plan(tomorrow)).Array("toasts").Single()!.Array("tokens")[0]!.ToString();
        await Call("notification_action", new { action = "complete", token = active });
        check((await Row(id)).Flag("completed"), "toast completion uses normal edit");
        check(!(await Call("notification_action", new { action = "complete", token = active })).Flag("applied"), "double click ignored");

        var parent = await Create("Parent", due: "2020-02-01T16:30");
        var first = await Create("Already done", parent);
        var second = await Create("Open", parent);
        await Call("update_reminder", new { id = first, completed = true });
        var progress = (await Call("reminders", new { scope = "all", include_parents = true })).AsArray().First(row => row.Text("id") == parent);
        check(progress.Number("child_total") == 2 && progress.Number("child_done") == 1, "progress counts hidden children");
        foreach (var action in new[] { "complete", "delete" })
        {
            var result = await Call("batch_edit", new { action, ids = new[] { second, parent } });
            check((await Row(second)).Flag(action == "complete" ? "completed" : "deleted"), "family action");
            var undo = new { token = result.Required("undo") };
            await Call("undo_action", undo);
            check(!(await Row(second)).Flag("completed") && (await Row(first)).Flag("completed") && !(await Row(first)).Flag("deleted")
                && (await Row(first)).Text("parent_id") == parent, "exact family state restored");
            await Reject("undo_action", undo);
        }
        await Call("batch_edit", new { action = "schedule", ids = new[] { parent, second }, date = "2020-03-01" });
        check(TimeUtil.Parse((await Row(parent)).Required("due_date")).LocalDateTime.TimeOfDay == new TimeSpan(16, 30, 0)
            && (await Row(second)).Flag("all_day"), "bulk scheduling preserves time");
        check((await Call("overdue_count")).Number("count") == 2, "badge excludes completed");
        await Call("batch_edit", new { action = "flag", ids = new[] { parent, second } });
        check((await Row(parent)).Flag("flagged") && (await Row(second)).Flag("flagged"), "batch flag");
        await Reject("batch_edit", new { action = "move", ids = new[] { parent }, list_id = "missing" });
        check(!WidgetSnapshot.Read(directory).Enabled, "widget data is opt-in");
        await Call("set_settings", new { widget = true });
        check(WidgetSnapshot.Read(directory).Titles.SequenceEqual(new[] { "Open", "Parent" }), "widget reads only pending titles");
        var repeated = (await Call("create_reminder", new { title = "Repeated", list_id = "one",
            due_date = "2027-01-01", recurrence = new { frequency = 1, interval = 1 } })).Required("id");
        await Create("Child of repeat", repeated);
        var queueSize = (await Call("sync_status")).Number("pending_pushes");
        await Reject("batch_edit", new { action = "complete", ids = new[] { parent, repeated } });
        check(!(await Row(parent)).Flag("completed") && !(await Row(second)).Flag("completed")
            && (await Call("sync_status")).Number("pending_pushes") == queueSize, "invalid final family rolls back the whole batch and queue");

        using (var cache = new Cache(Path.Combine(directory, "cache.db")))
            cache.ReplaceLists(new JsonArray(J.Node(new { id = "one", title = "One" }), J.Node(new { id = "two", title = "Two" })));
        await Call("batch_edit", new { action = "move", ids = new[] { second, parent }, list_id = "two" });
        check((await Row(second)).Text("list_id") == "two" && (await Row(second)).Text("parent_id") == parent
            && (await Row(first)).Text("list_id") == "two", "overlapping bulk move preserves links and hidden children");
        var completed = await Call("batch_edit", new { action = "complete", ids = new[] { parent } });
        await Call("update_reminder", new { id = second, due_date = "2028-04-01" });
        await Reject("undo_action", new { token = completed.Required("undo") });
        check((await Row(parent)).Flag("completed"), "stale undo leaves earlier family members unchanged");
        await Call("sign_out");
        check(!WidgetSnapshot.Read(directory).Enabled, "signed-out widget is blank");
    }
}
