using Reminders.Core;

namespace Reminders.Windows.Services;

internal static class DemoData
{
    public static List<SampleNote> CreateNotes()
    {
        var now = DateTimeOffset.Now;
        SampleNote Example(string id, string folder, string key, DateTimeOffset date)
        {
            var text = L10n.Get(key).ReplaceLineEndings("\n");
            return new(id, folder, text, date.ToUnixTimeMilliseconds(),
                [new(0, text.IndexOf('\n') + 1, NoteStyle.Title | NoteStyle.Bold)]);
        }
        return
        [
            Example("plan", "work", "SampleNotePlan", now),
            Example("weekend", "personal", "SampleNoteWeekend", now.Date.AddTicks(now.TimeOfDay.Ticks / 2)),
            Example("book", "personal", "SampleNoteBook", now.AddDays(-2))
        ];
    }

    public static List<ReminderList> CreateLists() =>
    [
        new() { Id = "inbox", Title = L10n.Get("Inbox"), ColorHex = "#3575CC" },
        new() { Id = "work", Title = L10n.Get("Work"), ColorHex = "#9450C5" },
        new() { Id = "personal", Title = L10n.Get("Home"), ColorHex = "#16846B" }
    ];

    public static List<ReminderItem> CreateReminders() =>
    [
        new() { Id = "1", ListId = "work", Title = L10n.Get("SampleReview"), Description = L10n.Get("SampleReviewNotes"),
            DueDate = DateTimeOffset.Now.AddHours(2).ToString("O"), Priority = 1 },
        new() { Id = "plan-checklist", ParentId = "1", ListId = "work", Title = L10n.Get("SampleChecklist"), Description = L10n.Get("SampleChecklistNotes") },
        new() { Id = "plan-estimates", ParentId = "1", ListId = "work", Title = L10n.Get("SampleEstimates") },
        new() { Id = "2", ListId = "personal", Title = L10n.Get("SampleGroceries"), DueDate = DateTimeOffset.Now.AddDays(1).ToString("O"), Tags = [L10n.Get("Shopping")] },
        new() { Id = "overdue", ListId = "inbox", Title = L10n.Get("SampleLibrary"), DueDate = DateTimeOffset.Now.AddDays(-2).ToString("O"), AllDay = true },
        new() { Id = "3", ListId = "work", Title = L10n.Get("SampleMockups"), Dirty = 1 }
    ];
}
