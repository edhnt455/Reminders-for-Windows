using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private bool IsCalendar => _view is { Kind: NavKind.Smart, Key: "calendar" };
    private DateTimeOffset _calendarDay = DateTimeOffset.Now;
    private Dictionary<DateTime, CalendarEntry<ReminderItem>[]> _calendarDays = [];
    private bool _settingCalendarDate;

    private void InitializeCalendar()
    {
        CalendarTitle.Text = L10n.Get("CalendarView");
        CalendarToday.Content = L10n.Get("Today");
        AgendaEmptyLabel.Text = L10n.Get("NoRemindersHere");
        AutomationProperties.SetName(AgendaList, L10n.Get("Reminders"));
        AutomationProperties.SetName(AgendaAdd, L10n.Get("AddReminder"));
        ToolTipService.SetToolTip(AgendaAdd, L10n.Get("AddReminder"));
    }

    private Style MonthStyle => (Style)Root.Resources[IsAppleStyle ? "AppleCalendarMonthStyle" : "CalendarMonthStyle"];

    private void ApplyCalendarStyle(bool apple)
    {
        CalendarMonth.Style = (Style)Root.Resources[apple ? "AppleCalendarPaneStyle" : "WindowsCalendarPaneStyle"];
        CalendarToday.Style = apple ? (Style)Root.Resources["AppleCalendarTodayStyle"] : null;
        CalendarAgenda.Style = apple ? (Style)Root.Resources["AppleAgendaPaneStyle"] : null;
        AgendaAdd.Style = apple ? (Style)Root.Resources["AppleAgendaAddStyle"] : (Style)Application.Current.Resources["AccentButtonStyle"];
        AgendaList.ItemContainerStyle = (Style)Root.Resources[apple ? "AppleRowStyle" : "AgendaRowStyle"];
        AgendaList.ItemTemplate = (DataTemplate)Root.Resources[apple ? "AppleAgendaTemplate" : "AgendaTemplate"];
        if (MonthFrame.Child is CalendarView month)
        {
            month.Style = MonthStyle;
            RefreshCalendarDays(month);
        }
    }

    private void OpenCalendar()
    {
        var month = new CalendarView
        {
            Style = MonthStyle,
            SelectionMode = CalendarViewSelectionMode.Single,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            MaxWidth = double.PositiveInfinity, MaxHeight = double.PositiveInfinity,
            CalendarViewDayItemStyle = (Style)Root.Resources["AgendaDayStyle"],
            DayItemMargin = new Thickness(0, 0, 0, 8),
            DayItemFontSize = 16
        };
        month.SelectedDates.Add(_calendarDay);
        month.SelectedDatesChanged += CalendarDateChanged;
        month.CalendarViewDayItemChanging += CalendarDayChanging;
        month.SizeChanged += CalendarSizeChanged;
        month.SetDisplayDate(_calendarDay.AddDays(1 - _calendarDay.Day));
        MonthFrame.Child = month;
        AgendaDate.Text = _calendarDay.ToString("D");
        AgendaCount.Text = "";
        AgendaEmpty.Visibility = Visibility.Collapsed;
    }

    private void ClearCalendar()
    {
        if (MonthFrame.Child is not CalendarView month) return;
        month.SelectedDatesChanged -= CalendarDateChanged;
        month.CalendarViewDayItemChanging -= CalendarDayChanging;
        month.SizeChanged -= CalendarSizeChanged;
        MonthFrame.Child = null;
        _calendarDays.Clear();
        AgendaList.ItemsSource = null;
    }

    private void CalendarDayChanging(CalendarView view, CalendarViewDayItemChangingEventArgs args) =>
        MarkCalendarDay(args.Item, args.InRecycleQueue);

    private void CalendarSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.PreviousSize.Height == 0 || args.PreviousSize.Height == args.NewSize.Height) return;
        // CalendarView retains a partial week of scroll offset when its cell height changes.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (MonthFrame.Child is CalendarView { DisplayMode: CalendarViewDisplayMode.Month } month && ReferenceEquals(sender, month))
                month.SetDisplayDate(_calendarDay.AddDays(1 - _calendarDay.Day));
        });
    }

    // The native calendar only raises DayItemChanging as cells are realized or recycled.
    // Update the visible dates in place without resetting the displayed month.
    private void RefreshCalendarDays(DependencyObject parent, DateTime? previousSelection = null)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is CalendarViewDayItem day)
            {
                if (previousSelection is null || day.Date.Date == previousSelection || day.Date.Date == _calendarDay.Date)
                    MarkCalendarDay(day);
            }
            else RefreshCalendarDays(child, previousSelection);
        }
    }

    private void RefreshCalendar()
    {
        var lists = _lists.ToDictionary(list => list.Id);
        _calendarDays = ReminderGrouping.CalendarDays(_reminders, item => ListColor(lists.GetValueOrDefault(item.ListId)));
        if (MonthFrame.Child is CalendarView month) RefreshCalendarDays(month);
        RenderAgenda();
    }

    private void RenderAgenda(bool resetScroll = false)
    {
        var lists = _lists.ToDictionary(list => list.Id);
        var entries = _calendarDays.GetValueOrDefault(_calendarDay.Date, []).Select(entry =>
        {
            var list = lists.GetValueOrDefault(entry.Item.ListId);
            var time = entry.Item.AllDay ? L10n.Get("AllDay") : entry.Due.ToString("t");
            var subtitle = list is null ? time : time + L10n.Get("ReminderMetadataSeparator") + list.Title;
            return new AgendaItem(entry.Item, entry.Item.RowTitle, subtitle, ColorBrush(entry.Color));
        }).ToArray();
        AgendaDate.Text = _calendarDay.ToString("D");
        AgendaCount.Text = L10n.Format(entries.Length == 1 ? "ReminderCountOne" : "ReminderCountMany", entries.Length);
        AgendaList.ItemsSource = entries;
        AgendaList.Visibility = entries.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AgendaEmpty.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (resetScroll && entries.Length > 0) AgendaList.ScrollIntoView(entries[0]);
    }

    private async void CalendarToday_Click(object sender, RoutedEventArgs args)
    {
        if (MonthFrame.Child is CalendarView month)
            await SelectCalendarDayAsync(month, DateTimeOffset.Now, showMonth: true);
    }

    private async void CalendarDateChanged(CalendarView month, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (_settingCalendarDate) return;
        // Re-selecting the active day returns from its editor and keeps the day highlighted.
        var day = args.AddedDates.Count > 0 ? args.AddedDates[0] : _calendarDay;
        await SelectCalendarDayAsync(month, day, showMonth: false);
    }

    private async Task SelectCalendarDayAsync(CalendarView month, DateTimeOffset day, bool showMonth)
    {
        var change = !_dialogOpen && !_savingDetail && !_accountBusy && await ConfirmLeaveDetailAsync();
        if (MonthFrame.Child != month) return;
        if (change)
        {
            var previous = _calendarDay.Date;
            _calendarDay = day;
            if (IsAppleStyle && previous != day.Date) RefreshCalendarDays(month, previous);
            if (_selected is not null) ShowDetail(null);
            if (showMonth)
            {
                month.DisplayMode = CalendarViewDisplayMode.Month;
                month.SetDisplayDate(day.AddDays(1 - day.Day));
            }
            RenderAgenda(resetScroll: true);
        }
        // Defer a canceled change or a re-selection until the native selection event has finished.
        if (month.SelectedDates.Count == 1 && month.SelectedDates[0].Date == _calendarDay.Date) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (MonthFrame.Child != month) return;
            _settingCalendarDate = true;
            try
            {
                month.SelectedDates.Clear();
                month.SelectedDates.Add(_calendarDay);
            }
            finally { _settingCalendarDate = false; }
        });
    }

    private void AgendaList_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (IsCalendar && !_savingDetail && !_accountBusy && !_dialogOpen && args.ClickedItem is AgendaItem entry
            && !_completing.Contains(entry.Reminder.Id)) ShowDetail(entry.Reminder);
    }

    private void MarkCalendarDay(CalendarViewDayItem item, bool recycled = false)
    {
        // Native day containers are recycled when scrolling or switching months.
        var date = item.Date.Date;
        var entries = _calendarDays.GetValueOrDefault(date, []);
        var count = recycled ? 0 : entries.Length;
        item.Tag = recycled ? null : new CalendarDayVisual(
            IsAppleStyle ? Visibility.Visible : Visibility.Collapsed,
            date == DateTime.Today ? Visibility.Visible : Visibility.Collapsed,
            date == _calendarDay.Date ? Visibility.Visible : Visibility.Collapsed,
            count == 0 ? [] : ReminderGrouping.CalendarColors(entries).Select(ColorBrush).ToList());
        var description = count == 0 ? "" : L10n.Format(count == 1 ? "ReminderCountOne" : "ReminderCountMany", count);
        AutomationProperties.SetHelpText(item, description);
        ToolTipService.SetToolTip(item, count == 0 ? null : description);
    }
}
