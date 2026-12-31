using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private readonly LatestRequest _plannerLoads = new();
    private Dictionary<DateTime, NoteIndexEntry[]>? _noteIndex;
    private bool _overviewLoaded;

    private void ShowOverview()
    {
        if (_windowClosed || _accountBusy || IsNotes || IsCalendar || AuthGate.Visibility != Visibility.Collapsed ||
            (!_demo && !_sync.IsRunning)) return;
        if (OverviewMonth.Child == null)
        {
            var month = CreateMonth(overview: true);
            month.SelectedDatesChanged += OverviewDateChanged;
            month.SetDisplayDate(DateTimeOffset.Now.AddDays(1 - DateTime.Today.Day));
            OverviewMonth.Child = month;
        }
        if (_overviewLoaded) return;
        _overviewLoaded = true;
        _ = LoadPlannerAsync(overview: true);
    }

    private async Task LoadPlannerAsync(bool overview)
    {
        try
        {
            await _plannerLoads.RunAsync(async () =>
            {
                // Summary reads stay local. Only opening the editor starts Notes sync.
                var marks = !overview ? null : _demo ? _demoRows.ToArray()
                    : await _sync.CallAsync<ReminderItem[]>("reminders", new { scope = "calendar", limit = 10000, dates_only = true });
                var notes = NotesAvailable && _noteIndex == null ? await ReadNoteIndexAsync() : null;
                return (marks, notes);
            }, data =>
            {
                if (_windowClosed || _accountBusy || AuthGate.Visibility != Visibility.Collapsed || IsNotes || IsCalendar == overview) return;
                if (data.notes != null)
                {
                    _noteIndex = data.notes.Where(item => item.LocalTime.HasValue)
                        .GroupBy(item => item.LocalTime!.Value.Date)
                        .ToDictionary(group => group.Key, group => group.ToArray());
                    RecentNotePreviews.ItemsSource = data.notes.Take(3).ToArray();
                    NoRecentNotes.Visibility = data.notes.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                if (overview && OverviewMonth.Child is CalendarView small)
                {
                    var lists = _lists.ToDictionary(list => list.Id);
                    _calendarDays = ReminderGrouping.CalendarDays(data.marks!, item => ListColor(lists.GetValueOrDefault(item.ListId)));
                    RecentNotes.Visibility = NotesAvailable && _noteIndex != null ? Visibility.Visible : Visibility.Collapsed;
                    RefreshCalendarDays(small);
                }
                else if (MonthFrame.Child is CalendarView month)
                {
                    RefreshCalendarDays(month);
                    RenderDayNotes();
                }
            });
        }
        catch (Exception error)
        {
            _overviewLoaded = false;
            AppLog.Error("Could not load the calendar overview", error);
        }
    }

    private async Task<NoteIndexEntry[]?> ReadNoteIndexAsync()
    {
        if (_sampleNotes != null) return _sampleNotes.Select(note => note.Summary).ToArray();
        try { return await _sync.CallAsync<NoteIndexEntry[]>("note_index"); }
        catch (Exception error)
        {
            // A missing Notes session must not suppress cached reminder dates.
            AppLog.Error("Could not read cached note dates", error);
            return null;
        }
    }

    private void RenderDayNotes()
    {
        var notes = _noteIndex?.GetValueOrDefault(_calendarDay.Date) ?? [];
        DayNotes.Visibility = NotesAvailable && _noteIndex != null ? Visibility.Visible : Visibility.Collapsed;
        AgendaNotes.Visibility = notes.Length > 0 && NotesAvailable ? Visibility.Visible : Visibility.Collapsed;
        DayNotesCount.Text = notes.Length == 0 ? "" : notes.Length.ToString("N0");
        var label = (DayNotesLabel.Text + " " + DayNotesCount.Text).TrimEnd();
        AutomationProperties.SetName(OpenDayNotes, label);
        AutomationProperties.SetName(AgendaNotes, label);
        ToolTipService.SetToolTip(AgendaNotes, label);
        DayNotePreviews.ItemsSource = notes.Take(4).ToArray();
        NoDayNotes.Visibility = notes.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidateNoteIndex()
    {
        _overviewLoaded = false;
        _noteIndex = null;
        RecentNotePreviews.ItemsSource = DayNotePreviews.ItemsSource = null;
        RecentNotes.Visibility = DayNotes.Visibility = AgendaNotes.Visibility = Visibility.Collapsed;
    }

    private void ResetPlanner()
    {
        ClearCalendar();
        CloseNotes();
        _sampleNotes = null;
        _lastNoteId = null;
        _calendarDays.Clear();
        if (OverviewMonth.Child is CalendarView month)
        {
            month.SelectedDatesChanged -= OverviewDateChanged;
            month.CalendarViewDayItemChanging -= CalendarDayChanging;
            OverviewMonth.Child = null;
        }
        ReminderLayout.Visibility = Visibility.Visible;
    }

    private Task GoToCalendarAsync(DateTimeOffset? date = null) =>
        SelectViewAsync(new(L10n.Get("CalendarView"), "", NavKind.Smart, "calendar"), day: date);

    private async void OpenCalendar_Click(object sender, RoutedEventArgs args) => await GoToCalendarAsync();

    private void OverviewDateChanged(CalendarView month, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (args.AddedDates.Count == 0) return;
        var day = args.AddedDates[0];
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (OverviewMonth.Child != month || _windowClosed) return;
            month.SelectedDates.Clear();
            if (!IsCalendar && !IsNotes && _selected is null) await GoToCalendarAsync(day);
        });
    }
}
