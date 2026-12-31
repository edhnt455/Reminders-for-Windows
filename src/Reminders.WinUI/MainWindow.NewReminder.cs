using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private Grid EditorPair(FrameworkElement first, FrameworkElement second, double? minimumPairWidth = null)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(second, 1);
        grid.Children.Add(first); grid.Children.Add(second);
        grid.SizeChanged += (_, _) => ArrangeDetailPair(grid, second, minimumPairWidth);
        return grid;
    }

    // Both entry points use the same fields, smart fills, validation and save path.
    private sealed class NewReminderForm
    {
        public TextBox Title { get; } = new() { PlaceholderText = L10n.Get("NewReminderTitlePlaceholder"),
            Style = (Style)Application.Current.Resources["TaskTitleEditorStyle"] };
        public TextBox Notes { get; } = new() { Header = L10n.Get("DetailNotes/Header"), PlaceholderText = L10n.Get("DetailNotes/PlaceholderText"),
            Style = (Style)Application.Current.Resources["TaskNotesEditorStyle"] };
        public ComboBox List { get; } = new() { Header = L10n.Get("List"), DisplayMemberPath = "Title",
            SelectedValuePath = "Id", HorizontalAlignment = HorizontalAlignment.Stretch };
        public ComboBox Priority { get; } = new() { Header = L10n.Get("Priority"), HorizontalAlignment = HorizontalAlignment.Stretch };
        public ToggleSwitch Flagged { get; } = new() { Header = L10n.Get("Flagged") };
        public CalendarDatePicker Date { get; } = new() { Header = L10n.Get("DueDate"), HorizontalAlignment = HorizontalAlignment.Stretch };
        public TimePicker Time { get; } = new() { Header = L10n.Get("Time"), Time = new TimeSpan(9, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        public ToggleSwitch Scheduled { get; } = new() { OnContent = "", OffContent = "", MinWidth = 0 };
        public ToggleSwitch AllDay { get; } = new() { IsOn = true, OnContent = "", OffContent = "", MinWidth = 0 };
        public ComboBox Repeat { get; } = new() { Header = L10n.Get("Repeat"), ItemsSource = new[] { L10n.Get("Never"),
            L10n.Get("Daily"), L10n.Get("Weekly"), L10n.Get("Monthly"), L10n.Get("Yearly") }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        public NumberBox Interval { get; } = new() { Header = L10n.Get("Every"), Minimum = 1, Maximum = 999, Value = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        public StackPanel Schedule { get; } = new() { Spacing = 10 };
        public CheckBox Suggestion { get; } = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch };
        public event Action? Changed;
        public string SavedTitle => _active?.Title ?? Title.Text.Trim();
        public bool IsValid => !string.IsNullOrWhiteSpace(SavedTitle) && List.SelectedValue is string
            && (!Scheduled.IsOn || Date.Date is not null)
            && (Repeat.SelectedIndex == 0 || double.IsFinite(Interval.Value) && Interval.Value is >= 1 and <= 999
                && Interval.Value == Math.Truncate(Interval.Value));
        private bool _applying;
        private ReminderTitle? _active;
        private (bool Scheduled, DateTimeOffset? Day, bool AllDay, TimeSpan Time) _before;
        private int _beforePriority;

        public NewReminderForm(MainWindow owner, bool quick, ReminderItem? parent = null, string? initialTitle = null)
        {
            AutomationProperties.SetName(Title, L10n.Get("TaskTitle"));
            AutomationProperties.SetName(List, L10n.Get("List"));
            AutomationProperties.SetName(Priority, L10n.Get("Priority"));
            AutomationProperties.SetName(Scheduled, L10n.Get("SetDueDate"));
            AutomationProperties.SetName(AllDay, L10n.Get("AllDay"));
            ToolTipService.SetToolTip(Scheduled, L10n.Get("SetADueDate"));
            PopulatePriorityChoices(Priority);
            List.ItemsSource = owner.OrderedLists();
            List.SelectedValue = parent?.ListId ?? (!quick && owner._view.Kind == NavKind.List
                ? owner._view.Key : owner._settings.Text("default_list_id"));
            List.IsEnabled = parent is null;
            if (List.SelectedIndex < 0) List.SelectedIndex = 0;
            if (!quick && owner._view.Kind == NavKind.Smart && (owner._view.Key == "today" || (owner.IsCalendar && parent is null)))
            {
                Date.Date = owner.IsCalendar ? owner._calendarDay : DateTimeOffset.Now;
                Scheduled.IsOn = true;
            }

            var dateTimePair = owner.EditorPair(Date, Time);
            var repeatPair = owner.EditorPair(Repeat, Interval);
            var allDayRow = SettingsRow(L10n.Get("AllDay"), null, AllDay, 48);
            Schedule.Children.Add(SettingsRow(L10n.Get("Schedule"), null, Scheduled, 48));
            Schedule.Children.Add(dateTimePair);
            Schedule.Children.Add(allDayRow);
            Schedule.Children.Add(repeatPair);
            void Refresh()
            {
                dateTimePair.Visibility = allDayRow.Visibility = repeatPair.Visibility = Scheduled.IsOn ? Visibility.Visible : Visibility.Collapsed;
                Time.Visibility = Scheduled.IsOn && !AllDay.IsOn ? Visibility.Visible : Visibility.Collapsed;
                Interval.Visibility = Repeat.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
                Interval.Header = L10n.Get(Repeat.SelectedIndex switch { 1 => "EveryDays", 2 => "EveryWeeks", 3 => "EveryMonths", 4 => "EveryYears", _ => "Every" });
                owner.ArrangeDetailPair(dateTimePair, Time);
                owner.ArrangeDetailPair(repeatPair, Interval);
                Changed?.Invoke();
            }

            Scheduled.Toggled += (_, _) =>
            {
                if (Scheduled.IsOn && Date.Date is null) Date.Date = DateTimeOffset.Now;
                if (!Scheduled.IsOn) Repeat.SelectedIndex = 0;
                CommitManualEdit(schedule: true);
                Refresh();
            };
            Date.DateChanged += (_, _) => { CommitManualEdit(schedule: true); Refresh(); };
            Time.TimeChanged += (_, _) => { CommitManualEdit(schedule: true); Refresh(); };
            AllDay.Toggled += (_, _) => { CommitManualEdit(schedule: true); Refresh(); };
            Priority.SelectionChanged += (_, _) => CommitManualEdit(schedule: false);
            Repeat.SelectionChanged += (_, _) =>
            {
                if (Repeat.SelectedIndex > 0) Scheduled.IsOn = true;
                Refresh();
            };
            List.SelectionChanged += (_, _) => Changed?.Invoke();
            Interval.ValueChanged += (_, _) => Changed?.Invoke();
            // A note title is literal. Only parse scheduling tokens after a user edit.
            if (initialTitle is not null) Title.Text = initialTitle;
            Title.TextChanged += (_, _) =>
            {
                if (initialTitle != null && Title.Text == initialTitle) return;
                initialTitle = null;
                UpdateSuggestion();
            };
            Suggestion.Click += (_, _) => ApplySuggestion(Suggestion.IsChecked == true ? (ReminderTitle?)Suggestion.Tag : null);
            Refresh();
        }

        private void UpdateSuggestion()
        {
            var parsed = ReminderTitle.Parse(Title.Text, DateTime.Today);
            var detected = parsed.Schedule is not null || parsed.Priority.HasValue;
            var labels = new List<string>();
            if (parsed.Schedule is { } schedule) labels.Add(schedule.Preview);
            if (parsed.Priority is { } priority) labels.Add(ReminderItem.DescribePriority(priority));
            Suggestion.Content = new TextBlock { Text = string.Join("  ·  ", labels), TextWrapping = TextWrapping.Wrap };
            Suggestion.Visibility = detected ? Visibility.Visible : Visibility.Collapsed;
            Suggestion.IsChecked = detected;
            Suggestion.Tag = parsed;
            ApplySuggestion(detected ? parsed : null);
        }

        private void ApplySuggestion(ReminderTitle? parsed)
        {
            _applying = true;
            try
            {
                // Removing a token restores the manual choice (including Today's default).
                if (_active?.Schedule is null)
                    _before = (Scheduled.IsOn, Date.Date, AllDay.IsOn, Time.Time);
                else if (parsed?.Schedule is null)
                {
                    if (Repeat.SelectedIndex == 0) Scheduled.IsOn = _before.Scheduled;
                    Date.Date = _before.Day ?? (Scheduled.IsOn ? DateTimeOffset.Now : null);
                    AllDay.IsOn = _before.AllDay;
                    Time.Time = _before.Time;
                }
                if (_active?.Priority is null) _beforePriority = Priority.SelectedIndex;
                else if (parsed?.Priority is null) Priority.SelectedIndex = _beforePriority;
                _active = parsed;
                if (parsed?.Schedule is { } schedule)
                {
                    Date.Date = new DateTimeOffset(schedule.Day);
                    Scheduled.IsOn = true;
                    AllDay.IsOn = schedule.Time is null;
                    if (schedule.Time is { } time) Time.Time = time;
                }
                if (parsed?.Priority is { } priority)
                    Priority.SelectedItem = Priority.Items.Cast<ComboBoxItem>().First(item => (long)item.Tag == priority);
            }
            finally { _applying = false; }
            Changed?.Invoke();
        }

        private void CommitManualEdit(bool schedule)
        {
            if (_applying || _active is null || (schedule ? _active.Schedule is null : !_active.Priority.HasValue)) return;
            // Picker events can arrive after the smart fill has finished.
            if (schedule && _active.Schedule is { } expected && Scheduled.IsOn && Date.Date?.Date == expected.Day
                && AllDay.IsOn == (expected.Time is null) && (expected.Time is null || Time.Time == expected.Time)) return;
            if (!schedule && (Priority.SelectedItem as ComboBoxItem)?.Tag is long value && value == _active.Priority) return;
            // Keep the edited controls authoritative even when the user continues typing.
            var clean = _active.Title;
            _active = null;
            Title.Text = clean;
            Title.SelectionStart = clean.Length;
        }
    }

    private async Task SaveNewReminderAsync(NewReminderForm form, ReminderItem? parent = null)
    {
        if (!form.IsValid || form.List.SelectedValue is not string listId) throw new InvalidOperationException(L10n.Get("ErrorReminderListUnavailable"));
        var allDay = form.AllDay.IsOn;
        var due = FormatDueDate(form.Scheduled.IsOn ? form.Date.Date : null, allDay, form.Time.Time);
        var priority = (form.Priority.SelectedItem as ComboBoxItem)?.Tag is long value ? value : 0;
        var recurrence = form.Repeat.SelectedIndex <= 0 ? null : new RepeatSchedule
            { Frequency = form.Repeat.SelectedIndex, Interval = (long)form.Interval.Value };
        if (_demo)
        {
            if (parent is not null && (parent.Completed || parent.Deleted || parent.ListId != listId))
                throw new InvalidOperationException(L10n.Get("AddSubtaskParentChanged"));
            _demoRows.Add(new() { Id = Guid.NewGuid().ToString(), ListId = listId, ParentId = parent?.Id, Title = form.SavedTitle,
                Description = form.Notes.Text, DueDate = due, AllDay = allDay, Priority = priority, Flagged = form.Flagged.IsOn, Recurrence = recurrence });
        }
        else await _sync.CallAsync("create_reminder", new { list_id = listId, parent_id = parent?.Id, title = form.SavedTitle,
            description = form.Notes.Text, due_date = due, all_day = allDay, priority, flagged = form.Flagged.IsOn, recurrence });
        if (parent is not null) _collapsedSubtasks.Remove(parent.Id);
    }

    private async Task ShowNewReminderAsync(ReminderItem? parent = null, string? initialTitle = null)
    {
        if (_dialogOpen || _savingDetail || AppTourActive || AuthGate.Visibility != Visibility.Collapsed || SetupGuide.Visibility == Visibility.Visible || WelcomeScreen.Visibility == Visibility.Visible) return;
        _dialogOpen = true;
        SizeChangedEventHandler? resize = null;
        try
        {
            var form = new NewReminderForm(this, quick: false, parent, initialTitle);
            var more = new Expander { Header = L10n.Get("MoreOptions"), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = IsAppleStyle ? form.Flagged : EditorPair(form.Priority, form.Flagged) };
            var panel = new StackPanel { Spacing = 14 };
            if (parent is not null) panel.Children.Add(new TextBlock { Text = L10n.Format("SubtaskOf", parent.DisplayTitle), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(form.Title);
            panel.Children.Add(form.Suggestion);
            panel.Children.Add(form.Notes);
            if (!IsAppleStyle) panel.Children.Add(form.List);
            if (IsAppleStyle)
            {
                panel.Children.Add(EditorPair(form.List, form.Priority, minimumPairWidth: 360));
                panel.Children.Add(form.Schedule);
                form.Title.Header = L10n.Get("ReminderTitle");
                var headerTemplate = (DataTemplate)Root.Resources["AppleFieldHeaderTemplate"];
                form.Title.HeaderTemplate = form.Notes.HeaderTemplate = form.List.HeaderTemplate = form.Priority.HeaderTemplate = headerTemplate;
                StyleAppleFields(AppleBrush("AppleSidebarBrush"), form.Title, form.Notes, form.List, form.Priority,
                    form.Date, form.Time, form.Repeat, form.Interval);
                form.Date.HeaderTemplate = form.Time.HeaderTemplate = form.Repeat.HeaderTemplate = form.Interval.HeaderTemplate = headerTemplate;
            }
            else panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["EditorSectionStyle"], Child = form.Schedule });
            panel.Children.Add(more);
            var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 0, 8, 0) };
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                Title = parent is null ? L10n.Get("NewReminder") : L10n.Get("NewSubtask"), Content = scroll, PrimaryButtonText = parent is null ? L10n.Get("AddReminder") : L10n.Get("AddSubtask"), CloseButtonText = L10n.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = form.IsValid };
            if (IsAppleStyle)
            {
                dialog.CornerRadius = new CornerRadius(18);
                dialog.Background = AppleBrush("AppleCanvasBrush");
            }
            dialog.Resources["ContentDialogMinWidth"] = 0d;
            dialog.Resources["ContentDialogMaxWidth"] = 680d;
            void Resize()
            {
                scroll.Width = Math.Clamp(Root.ActualWidth - 100, 240, IsAppleStyle ? 460 : 600);
                scroll.MaxHeight = Math.Clamp(Root.ActualHeight - 240, 100, 600);
            }
            resize = (_, _) => Resize(); Root.SizeChanged += resize; Resize();

            form.Changed += () => dialog.IsPrimaryButtonEnabled = form.IsValid;
            dialog.Opened += (_, _) => form.Title.Focus(FocusState.Programmatic);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await SaveNewReminderAsync(form, parent);
            await RefreshAllAsync();
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntAddReminder"), L10n.Error(error), InfoBarSeverity.Error); }
        finally { if (resize is not null) Root.SizeChanged -= resize; _dialogOpen = false; }
    }
}
