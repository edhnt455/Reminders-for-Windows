using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed class ReminderList
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("color_hex")] public string? ColorHex { get; set; }
    [JsonPropertyName("count")] public long Count { get; set; }
    [JsonPropertyName("is_group")] public bool IsGroup { get; set; }
}

public sealed class ReminderItem : INotifyPropertyChanged, Services.IHierarchicalReminder
{
    private string _title = "";
    private string _description = "";
    private bool _completed;
    private long _priority;
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("list_id")] public string ListId { get; set; } = "";
    [JsonPropertyName("parent_id")] public string? ParentId { get; set; }
    [JsonPropertyName("context_only")] public bool ContextOnly { get; set; }
    [JsonPropertyName("title")] public string Title { get => _title; set => Set(ref _title, value); }
    [JsonPropertyName("description")] public string Description { get => _description; set => Set(ref _description, value); }
    [JsonPropertyName("due_date")] public string? DueDate { get; set; }
    [JsonPropertyName("priority")] public long Priority { get => _priority; set => Set(ref _priority, value); }
    [JsonPropertyName("completed")] public bool Completed { get => _completed; set => Set(ref _completed, value); }
    [JsonPropertyName("flagged")] public bool Flagged { get; set; }
    [JsonPropertyName("all_day")] public bool AllDay { get; set; }
    [JsonPropertyName("deleted")] public bool Deleted { get; set; }
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = [];
    [JsonPropertyName("dirty")] public long Dirty { get; set; }
    [JsonPropertyName("recurrence")] public RepeatSchedule? Recurrence { get; set; }

    [JsonPropertyName("child_total")] public long ChildTotal { get; set; }
    [JsonPropertyName("child_done")] public long ChildDone { get; set; }
    [JsonIgnore] public string SubtaskProgress => $"{ChildDone}/{ChildTotal}";
    [JsonIgnore] public string RowTitle => ChildTotal == 0 ? DisplayTitle : $"{DisplayTitle}   {SubtaskProgress}";
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility ProgressVisibility => ChildTotal > 0
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    [JsonIgnore] public string DeselectLabel => L10n.Format("DeselectReminder", DisplayTitle);
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility BulkDueVisibility => DueText.Length == 0
        ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    private int _depth;
    private bool _hasChildren;
    private bool _expanded = true;
    [JsonIgnore] public Microsoft.UI.Xaml.Thickness HierarchyIndent => new(Math.Min(_depth, 4) * 24, 0, 0, 0);
    [JsonIgnore] public Microsoft.UI.Xaml.Thickness RowPadding => new(8, _depth > 0 ? 4 : 10, 8, _depth > 0 ? 4 : 10);
    [JsonIgnore] public double RowTitleSize => _depth > 0 ? 14 : 16;
    [JsonIgnore] public global::Windows.UI.Text.FontWeight RowTitleWeight => _depth > 0 ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility SubtaskToggleVisibility => _hasChildren ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    [JsonIgnore] public string SubtaskGlyph => _expanded ? "\uE70D" : "\uE76C";
    [JsonIgnore] public string SubtaskToggleLabel => L10n.Format(_expanded ? "CollapseSubtasksOf" : "ExpandSubtasksOf", DisplayTitle);
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility CompletionVisibility { get; private set; } = Microsoft.UI.Xaml.Visibility.Visible;
    public void ConfigureHierarchy(int depth, bool hasChildren, bool expanded, bool selecting)
    {
        _depth = depth; _hasChildren = hasChildren; _expanded = expanded;
        CompletionVisibility = selecting ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        foreach (var name in new[] { nameof(CompletionVisibility), nameof(HierarchyIndent), nameof(RowPadding), nameof(RowTitleWeight), nameof(RowTitleSize),
            nameof(SubtaskProgress), nameof(ProgressVisibility),
            nameof(SubtaskToggleVisibility), nameof(SubtaskGlyph), nameof(SubtaskToggleLabel), nameof(DescriptionVisibility) })
            PropertyChanged?.Invoke(this, new(name));
    }

    [JsonIgnore] public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? L10n.Get("UntitledReminder") : Title;
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility MetadataVisibility => IsOverdue || string.IsNullOrWhiteSpace(Metadata)
        ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility OverdueMetadataVisibility => IsOverdue
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    [JsonIgnore] public Microsoft.UI.Xaml.Visibility DescriptionVisibility => _depth > 0 || string.IsNullOrWhiteSpace(Description)
        ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    [JsonIgnore] public bool IsOverdue => !Completed && !Deleted && DateTimeOffset.TryParse(DueDate, out var due)
        && (AllDay ? due.LocalDateTime.Date < DateTime.Today : due < DateTimeOffset.Now);
    [JsonIgnore] public string DueText
    {
        get
        {
            if (!DateTimeOffset.TryParse(DueDate, out var value)) return "";
            var due = value.LocalDateTime;
            if (AllDay) return due.Date == DateTime.Today ? L10n.Get("Today") : L10n.FormatDueDate("DueDateAllDay", due);
            if (due.Date == DateTime.Today) return L10n.FormatDueDate("DueTodayAt", due);
            if (due.Date == DateTime.Today.AddDays(1)) return L10n.FormatDueDate("DueTomorrowAt", due);
            return L10n.FormatDueDate("DueDateAndTime", due);
        }
    }
    [JsonIgnore] public string PriorityMarks => FormatPriority(Priority);
    [JsonIgnore] public string PriorityLabel => DescribePriority(Priority);

    internal static string FormatPriority(long value) => value switch { 9 => "!", 5 => "!!", 1 => "!!!", _ => "" };
    internal static string DescribePriority(long value) => L10n.Get(value switch
    {
        9 => "LowPriority",
        5 => "MediumPriority",
        1 => "HighPriority",
        _ => "NoPriority"
    });

    [JsonIgnore] public Microsoft.UI.Xaml.Media.Brush AppleDueBrush => new Microsoft.UI.Xaml.Media.SolidColorBrush(
        IsOverdue ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 59, 48)
        : !Completed && DateTimeOffset.TryParse(DueDate, out var due) && due.LocalDateTime.Date <= DateTime.Today.AddDays(1)
            ? Microsoft.UI.ColorHelper.FromArgb(255, 224, 122, 0)
            : Microsoft.UI.ColorHelper.FromArgb(255, 128, 128, 134));
    [JsonIgnore] public string Metadata
    {
        get
        {
            var parts = new List<string>();
            if (IsOverdue) parts.Add(L10n.Get("Overdue"));
            if (DueText.Length > 0) parts.Add(DueText);
            if (Recurrence is not null) parts.Add(Recurrence.Label);
            if (PriorityMarks.Length > 0) parts.Add(PriorityMarks);
            if (Tags.Count > 0) parts.Add(string.Join("  ", Tags.Select(t => "#" + t)));
            if (Dirty != 0) parts.Add(L10n.Get("WaitingToSync"));
            return string.Join(L10n.Get("ReminderMetadataSeparator"), parts);
        }
    }
    public void RefreshTimeMetadata()
    {
        PropertyChanged?.Invoke(this, new(nameof(Metadata)));
        PropertyChanged?.Invoke(this, new(nameof(MetadataVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(OverdueMetadataVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(AppleDueBrush)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value; PropertyChanged?.Invoke(this, new(name)); PropertyChanged?.Invoke(this, new(nameof(DisplayTitle)));
        RefreshTimeMetadata();
        PropertyChanged?.Invoke(this, new(nameof(DescriptionVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(PriorityMarks)));
        PropertyChanged?.Invoke(this, new(nameof(PriorityLabel)));
    }
}

public sealed class RepeatSchedule
{
    public long Frequency { get; set; }
    public long Interval { get; set; } = 1;
    public bool Supported { get; set; } = true;
    [JsonIgnore] public string Label => !Supported ? L10n.Get("CustomRepeat") : Interval == 1
        ? Frequency switch { 1 => L10n.Get("Daily"), 2 => L10n.Get("Weekly"), 3 => L10n.Get("Monthly"), 4 => L10n.Get("Yearly"), _ => L10n.Get("Repeats") }
        : L10n.Format(Frequency switch
        {
            1 => "RepeatEveryDays", 2 => "RepeatEveryWeeks", 3 => "RepeatEveryMonths",
            4 => "RepeatEveryYears", _ => "RepeatEveryIntervals"
        }, Interval);
}

public sealed class ConflictItem
{
    [JsonPropertyName("local")] public ReminderItem? Local { get; set; }
    [JsonPropertyName("remote")] public ReminderItem? Remote { get; set; }
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("reminder_id")] public string ReminderId { get; set; } = "";
}

public sealed class ReminderTag
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("n")] public long Count { get; set; }
}

public sealed class UnsyncedReminder
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("pending_changes")] public long PendingChanges { get; set; }
    [JsonPropertyName("conflicts")] public long Conflicts { get; set; }
    [JsonPropertyName("is_new")] public bool IsNew { get; set; }
    [JsonIgnore] public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? L10n.Get("UntitledReminder") : Title;
    [JsonIgnore] public string Summary => string.Join(L10n.Get("UnsyncedSummarySeparator"), new[]
    {
        IsNew ? L10n.Get("NewTask") : null,
        PendingChanges > 0 ? L10n.Format(PendingChanges == 1 ? "QueuedChangeCountOne" : "QueuedChangeCountMany", PendingChanges) : null,
        Conflicts > 0 ? L10n.Format(Conflicts == 1 ? "ConflictCountOne" : "ConflictCountMany", Conflicts) : null
    }.OfType<string>());
}

public sealed record NavEntry(string Label, string Glyph, NavKind Kind, string Key, long Count = 0, string? Color = null);
public sealed record AgendaItem(ReminderItem Reminder, string Subtitle, Microsoft.UI.Xaml.Media.Brush ListBrush)
{
    public override string ToString() => Reminder.DisplayTitle + " " + Subtitle;
}

public sealed record NoteIndexEntry(string Id, string Title, long Modified, string Snippet = "")
{
    public DateTime? LocalTime => NoteDates.LocalTime(Modified);
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? L10n.Get("NotesUntitled") : Title;
    public string When => LocalTime is { } date ? L10n.DateLabel(date, date.Date == DateTime.Today ? "t" : "d") : "";
    public override string ToString() => DisplayTitle + " " + When + " " + Snippet;
}

internal sealed record SampleNote(string Id, string Folder, string Text, long Modified, Reminders.Core.NoteSpan[] Spans)
{
    public NoteIndexEntry Summary
    {
        get
        {
            var lines = Text.Split('\n', 2);
            return new(Id, lines[0], Modified, lines.Length > 1 ? lines[1].Replace('\n', ' ').Trim() : "");
        }
    }
}
public sealed record CalendarDayVisual(Microsoft.UI.Xaml.Visibility AppleHighlights, Microsoft.UI.Xaml.Visibility AppleToday,
    Microsoft.UI.Xaml.Visibility AppleSelection, IReadOnlyList<Microsoft.UI.Xaml.Media.Brush> Dots, Microsoft.UI.Xaml.Visibility NoteMark);
public enum NavKind { Smart, List, Tag }

public sealed class ReminderSection(ReminderSectionId section, IEnumerable<ReminderItem> items)
    : System.Collections.ObjectModel.ObservableCollection<ReminderItem>(items)
{
    public string Title { get; } = L10n.Get($"ReminderSection{section}");
    public string Glyph { get; } = section switch
    {
        ReminderSectionId.Morning => "\uE706",
        ReminderSectionId.Afternoon => "\uE823",
        ReminderSectionId.Evening => "\uE708",
        ReminderSectionId.Overdue => "\uE7BA",
        ReminderSectionId.NoDate => "\uE8FD",
        _ => "\uE787"
    };
}
