using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Reminders.Windows.Services;
using Windows.System;
using Windows.UI;

namespace Reminders.Windows;

internal sealed class DesktopWidgetWindow : Window
{
    private readonly Grid _root = new();
    private readonly Border _surface = new();
    private readonly InfoBar _notice = new() { IsClosable = true, Severity = InfoBarSeverity.Error };
    private readonly ComboBox _lists = new() { DisplayMemberPath = nameof(NavEntry.Label), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _quickAdd = new() { PlaceholderText = L10n.Get("AddReminder") };
    private readonly StackPanel _tasks = new() { Spacing = 4 };
    private readonly ProgressRing _loading = new()
    {
        Width = 20, Height = 20, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private string? _loadedSelection;
    private readonly Thumb _drag = new() { MinWidth = 32 };
    private readonly Thumb _resize = new() { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button _more = new() { Content = new FontIcon { Glyph = "\uE712", FontSize = 15 } };
    private readonly HashSet<ReminderSectionId> _collapsed = [];
    private readonly HashSet<string> _writes = [];
    private readonly DesktopWidgetPlacement _placement;
    private readonly Func<string, Task> _add;
    private readonly Func<ReminderItem, Dictionary<string, object?>, Task> _update;
    private bool _loadingLists;
    private bool _teardown;
    private ContentDialog? _editor;
    private readonly Dictionary<string, FrameworkElement> _rowElements = [];
    private bool _editing;
    private bool _adding;
    private bool _compact;
    private double _fontSize = 14;
    private bool _showShadow = true;
    private readonly ThemeShadow _shadow = new();
    private readonly UIElement _shadowReceiver = new Grid();
    private IReadOnlyList<ReminderItem> _rows = [];

    public event Action<string>? SelectionChanged;
    public event Action<ReminderItem>? OpenRequested;
    public event Action? ToggleModeRequested;
    public event Action? SettingsRequested;
    public event Action? HideRequested;
    public event Action<(int X, int Y, int Width, int Height)>? GeometryChanged;

    public DesktopWidgetWindow(FlowDirection flowDirection,
        Func<string, Task> add, Func<ReminderItem, Dictionary<string, object?>, Task> update)
    {
        _add = add;
        _update = update;
        Title = L10n.Get("DesktopWidget");
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _placement = new(handle);
        TransparentWidgetBackdrop.Configure(handle);
        SystemBackdrop = new TransparentWidgetBackdrop(handle);
        _root.FlowDirection = flowDirection;
        _root.ActualThemeChanged += (_, _) => PaintSurface();
        var layout = new Grid { RowSpacing = 8 };
        for (var i = 0; i < 3; i++) layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());

        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(header, _lists, 0, 0);
        AddAt(header, _drag, 0, 1);
        AddAt(header, _more, 0, 2);
        AddAt(layout, header, 0, 0);
        AddAt(layout, _quickAdd, 1, 0);
        AddAt(layout, _notice, 2, 0);
        AddAt(layout, new ScrollViewer
        {
            Content = _tasks, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        }, 3, 0);
        AddAt(layout, _loading, 3, 0);
        _surface.Child = layout;
        _root.Children.Add(_shadowReceiver);
        _root.Children.Add(_surface);
        _root.Children.Add(_resize);
        Content = _root;

        AutomationProperties.SetName(_lists, L10n.Get("List"));
        AutomationProperties.SetName(_loading, L10n.Get("Reminders"));
        AutomationProperties.SetName(_quickAdd, L10n.Get("AddReminder"));
        AutomationProperties.SetName(_more, L10n.Get("DesktopWidgetActions"));
        _lists.SelectionChanged += (_, _) =>
        {
            if (!_loadingLists && _lists.SelectedItem is NavEntry item)
                SelectionChanged?.Invoke(item.Kind == NavKind.List ? "list:" + item.Key : item.Key);
        };
        _quickAdd.KeyDown += QuickAdd_KeyDown;
        _drag.Background = new SolidColorBrush(Colors.Transparent);
        _resize.Template = (ControlTemplate)XamlReader.Load("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb">
              <Grid Background="Transparent">
                <Path Data="M 8,16 L 16,8 M 12,16 L 16,12" Stroke="{ThemeResource TextFillColorSecondaryBrush}" StrokeThickness="1"/>
              </Grid>
            </ControlTemplate>
            """);
        _drag.DragCompleted += (_, _) => SaveGeometry();
        _resize.DragCompleted += (_, _) => SaveGeometry();
        _drag.DragStarted += (_, _) => BeginGeometryChange();
        _resize.DragStarted += (_, _) => BeginGeometryChange();
        _drag.DragDelta += (_, args) => ChangeGeometry(args.HorizontalChange, args.VerticalChange, resize: false);
        _resize.DragDelta += (_, args) => ChangeGeometry(args.HorizontalChange, args.VerticalChange, resize: true);
        _root.PointerEntered += (_, _) => _more.Opacity = 1;
        _root.PointerExited += (_, _) => { if (_more.FocusState == FocusState.Unfocused) _more.Opacity = 0; };
        _more.GotFocus += (_, _) => _more.Opacity = 1;
        _more.Flyout = BuildActions(alwaysOnTop: false);
        AppWindow.Closing += (_, args) =>
        {
            if (_teardown) return;
            args.Cancel = true;
            HideRequested?.Invoke();
        };
    }

    public bool IsAlive => _placement.IsAlive;

    public void SetLists(IReadOnlyList<NavEntry> lists, string selection)
    {
        var selected = lists.FirstOrDefault(item => (item.Kind == NavKind.List ? "list:" + item.Key : item.Key) == selection) ?? lists[0];
        if (_lists.ItemsSource is IReadOnlyList<NavEntry> previous && previous.SequenceEqual(lists) && Equals(_lists.SelectedItem, selected))
            return;
        _loadingLists = true;
        try
        {
            _lists.ItemsSource = lists;
            _lists.SelectedItem = selected;
        }
        finally { _loadingLists = false; }
    }

    private DesktopWidgetPreferences _appearance = new();

    public bool Apply(DesktopWidgetPreferences preferences)
    {
        if (_appearance.AlwaysOnTop != preferences.AlwaysOnTop)
            _more.Flyout = BuildActions(preferences.AlwaysOnTop);
        var rebuild = _compact != (preferences.Style == "minimal") || _fontSize != Math.Clamp(preferences.FontSize, 10, 24);
        _appearance = preferences with { };
        _compact = preferences.Style == "minimal";
        _fontSize = Math.Clamp(preferences.FontSize, 10, 24);
        _showShadow = preferences.Shadow;
        _root.RequestedTheme = preferences.Theme switch
        {
            "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default
        };
        _root.Padding = new Thickness(_showShadow ? 8 : 0);
        _surface.Padding = new Thickness(_compact ? 8 : 12);
        _surface.CornerRadius = new CornerRadius(_compact ? 0 : 16);
        _surface.BorderThickness = new Thickness(preferences.Border ? 1 : 0);
        _quickAdd.FontSize = _fontSize;
        _lists.FontSize = _fontSize + 1;
        _drag.Visibility = _resize.Visibility = preferences.LockMode == "none" ? Visibility.Visible : Visibility.Collapsed;
        if (_showShadow && _shadow.Receivers.Count == 0) _shadow.Receivers.Add(_shadowReceiver);
        _surface.Shadow = _showShadow ? _shadow : null;
        _surface.Translation = new(0, 0, _showShadow ? 12 : 0);
        PaintSurface();
        if (rebuild) RenderRows();
        return RefreshPlacement();
    }

    public bool RefreshPlacement() => _placement.Apply(_appearance);
    public void Hide()
    {
        _editor?.Hide();
        _placement.Hide();
    }

    public void CloseForTeardown()
    {
        _teardown = true;
        _editor?.Hide();
        Close();
    }

    private void PaintSurface()
    {
        var dark = _root.ActualTheme == ElementTheme.Dark;
        var alpha = (byte)Math.Round(Math.Clamp(_appearance.Opacity, 0, 100) * 2.55);
        _surface.Background = new SolidColorBrush(dark
            ? ColorHelper.FromArgb(alpha, 28, 28, 30) : ColorHelper.FromArgb(alpha, 250, 250, 252));
        _surface.BorderBrush = new SolidColorBrush(dark ? ColorHelper.FromArgb(72, 255, 255, 255) : ColorHelper.FromArgb(48, 0, 0, 0));
    }

    private MenuFlyout BuildActions(bool alwaysOnTop)
    {
        var flyout = new MenuFlyout();
        Add(alwaysOnTop ? "DesktopEmbed" : "DesktopAlwaysOnTop", () => ToggleModeRequested?.Invoke());
        Add("Settings", () => SettingsRequested?.Invoke());
        Add("DesktopHideWidget", () => HideRequested?.Invoke());
        return flyout;

        void Add(string key, Action invoke)
        {
            var item = new MenuFlyoutItem { Text = L10n.Get(key) };
            item.Click += (_, _) => invoke();
            flyout.Items.Add(item);
        }
    }

    private (int X, int Y, int Width, int Height) _dragStart;
    private double _dragX, _dragY;

    private void BeginGeometryChange()
    {
        _dragStart = _placement.Bounds;
        _dragX = _dragY = 0;
    }

    private void ChangeGeometry(double x, double y, bool resize)
    {
        if (_appearance.LockMode != "none") return;
        var scale = _root.XamlRoot?.RasterizationScale ?? 1;
        _dragX += x * scale;
        _dragY += y * scale;
        var dx = (int)Math.Round(_dragX);
        var dy = (int)Math.Round(_dragY);
        if (resize)
        {
            _appearance.Width = Math.Clamp((int)Math.Round((_dragStart.Width + dx) / scale), 240, 2400);
            _appearance.Height = Math.Clamp((int)Math.Round((_dragStart.Height + dy) / scale), 220, 2400);
        }
        else
        {
            _appearance.X = _dragStart.X + dx;
            _appearance.Y = _dragStart.Y + dy;
        }
        RefreshPlacement();
    }

    private void SaveGeometry()
    {
        var bounds = _placement.Bounds;
        var scale = _root.XamlRoot?.RasterizationScale ?? 1;
        if (bounds.Width > 0 && bounds.Height > 0)
            GeometryChanged?.Invoke((bounds.X, bounds.Y, (int)Math.Round(bounds.Width / scale), (int)Math.Round(bounds.Height / scale)));
    }

    public void BeginLoad(string selection)
    {
        if (_loadedSelection == selection) return;
        _loadedSelection = selection;
        _rows = [];
        _tasks.Children.Clear();
        _rowElements.Clear();
        _notice.IsOpen = false;
        SetLoading(true);
    }

    private void SetLoading(bool loading)
    {
        _loading.IsActive = loading;
        _loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetRows(IReadOnlyList<ReminderItem> rows)
    {
        SetLoading(false);
        _rows = rows;
        if (!_editing) RenderRows();
    }

    public void SetReady(bool ready, bool canAdd)
    {
        _lists.IsEnabled = ready;
        _quickAdd.IsEnabled = ready && canAdd;
        if (!ready)
        {
            _quickAdd.Text = "";
            _notice.IsOpen = false;
            _loadedSelection = null;
            SetRows([]);
        }
    }

    public void ShowError(string key, Exception error)
    {
        if (key == "CouldntLoadReminders") SetLoading(false);
        _notice.Title = L10n.Get(key);
        _notice.Message = L10n.Error(error);
        _notice.IsOpen = true;
    }

    private async void QuickAdd_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Enter || _adding || string.IsNullOrWhiteSpace(_quickAdd.Text)) return;
        args.Handled = true;
        _adding = true;
        _quickAdd.IsReadOnly = true;
        try
        {
            _notice.IsOpen = false;
            await _add(_quickAdd.Text.Trim());
            _quickAdd.Text = "";
        }
        catch (Exception error) { ShowError("CouldntAddReminder", error); }
        finally { _adding = false; _quickAdd.IsReadOnly = false; }
    }

    private void RenderRows()
    {
        _tasks.Children.Clear();
        _rowElements.Clear();
        if (_loading.IsActive) return;
        if (_rows.Count == 0)
        {
            _tasks.Children.Add(new TextBlock { Text = L10n.Get("NoRemindersHere"), Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap });
            return;
        }

        foreach (var section in ReminderGrouping.Group(_rows, "upcoming", "due", DateTimeOffset.Now))
        {
            var expanded = !_collapsed.Contains(section.Section);
            var label = L10n.Get($"ReminderSection{section.Section}");
            var heading = new ToggleButton
            {
                Content = new TextBlock { Text = (expanded ? "⌄  " : "›  ") + label, TextWrapping = TextWrapping.Wrap },
                IsChecked = expanded, Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0), Padding = new Thickness(4)
            };
            var rows = new StackPanel();
            rows.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            heading.Click += (_, _) =>
            {
                if (heading.IsChecked == true) _collapsed.Remove(section.Section);
                else _collapsed.Add(section.Section);
                rows.Visibility = heading.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                ((TextBlock)heading.Content).Text = (heading.IsChecked == true ? "⌄  " : "›  ") + label;
            };
            foreach (var reminder in section.Items)
            {
                var row = CreateRow(reminder);
                _rowElements[reminder.Id] = row;
                rows.Children.Add(row);
            }
            _tasks.Children.Add(heading);
            _tasks.Children.Add(rows);
        }
    }

    private Grid CreateRow(ReminderItem reminder)
    {
        var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, _compact ? 1 : 4, 0, _compact ? 1 : 4) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var complete = new Button
        {
            Content = new FontIcon { Glyph = "\uEA3A", FontSize = _fontSize + 2 },
            IsEnabled = !_writes.Contains(reminder.Id), Padding = new Thickness(4),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(complete, L10n.Get("MarkReminderCompleteCheckBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name") + " " + reminder.DisplayTitle);
        complete.Click += async (_, _) =>
        {
            if (!_writes.Add(reminder.Id)) return;
            complete.IsEnabled = false;
            try
            {
                _notice.IsOpen = false;
                await _update(reminder, new() { ["completed"] = true });
            }
            catch (Exception error) { ShowError("CouldntUpdateReminder", error); }
            finally { _writes.Remove(reminder.Id); complete.IsEnabled = true; }
        };
        var title = new TextBlock
        {
            Text = reminder.DisplayTitle, FontSize = _fontSize, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTipService.SetToolTip(title, reminder.DisplayTitle);
        var schedule = "";
        if (DateTimeOffset.TryParse(reminder.DueDate, out var value))
        {
            var due = value.LocalDateTime;
            if (due.Date < DateTime.Today || due.Date > DateTime.Today.AddDays(1)) schedule = reminder.DueText;
            else if (!reminder.AllDay) schedule = due.ToString("t");
        }
        var detail = new TextBlock
        {
            Text = string.Join("  ", new[] { reminder.PriorityMarks, schedule }.Where(value => value.Length > 0)),
            FontSize = Math.Max(10, _fontSize - 2), VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 112, TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (reminder.IsOverdue) detail.Foreground = reminder.AppleDueBrush;
        if (schedule.Length > 0) ToolTipService.SetToolTip(detail, reminder.DueText);
        AddAt(row, complete, 0, 0);
        AddAt(row, title, 0, 1);
        AddAt(row, detail, 0, 2);
        row.Background = new SolidColorBrush(Colors.Transparent);
        row.DoubleTapped += (_, args) => { args.Handled = true; OpenRequested?.Invoke(reminder); };
        var menu = new MenuFlyout();
        var edit = new MenuFlyoutItem { Text = L10n.Get("DesktopEditReminder") };
        edit.Click += async (_, _) => await EditAsync(reminder);
        var open = new MenuFlyoutItem { Text = L10n.Get("DesktopOpenReminder") };
        open.Click += (_, _) => OpenRequested?.Invoke(reminder);
        menu.Items.Add(edit);
        menu.Items.Add(open);
        row.ContextFlyout = menu;
        return row;
    }

    private async Task EditAsync(ReminderItem reminder)
    {
        if (_editing || _root.XamlRoot is null) return;
        _editing = true;
        try
        {
            var title = new TextBox { Header = L10n.Get("ReminderTitle"), Text = reminder.Title };
            var hasDate = DateTimeOffset.TryParse(reminder.DueDate, out var due);
            var date = new CalendarDatePicker { Header = L10n.Get("DueDate"), Date = hasDate ? due.ToLocalTime() : null };
            var allDay = new CheckBox { Content = L10n.Get("AllDay"), IsChecked = !hasDate || reminder.AllDay };
            var time = new TimePicker { Header = L10n.Get("Time"), Time = hasDate ? due.LocalDateTime.TimeOfDay : TimeSpan.Zero };
            long[] priorities = [0, 9, 5, 1];
            var priority = new ComboBox
            {
                Header = L10n.Get("Priority"), ItemsSource = priorities.Select(ReminderItem.DescribePriority).ToArray(),
                SelectedIndex = Math.Max(0, Array.IndexOf(priorities, reminder.Priority))
            };
            var panel = new StackPanel { Spacing = 8, Children = { title, date, allDay, time, priority } };
            var dialog = new ContentDialog
            {
                XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, FlowDirection = _root.FlowDirection,
                Title = L10n.Get("DesktopEditReminder"),
                Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(60, _root.ActualHeight - 120) },
                PrimaryButtonText = L10n.Get("SaveChanges"),
                CloseButtonText = L10n.Get("Cancel"), DefaultButton = ContentDialogButton.Primary
            };
            var initialAllDay = allDay.IsChecked;
            var initialTime = time.Time;
            var initialPriority = priority.SelectedIndex;
            void UpdateControls()
            {
                allDay.IsEnabled = date.Date is not null;
                time.IsEnabled = date.Date is not null && allDay.IsChecked != true;
                dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(title.Text);
            }
            date.DateChanged += (_, _) => UpdateControls();
            allDay.Click += (_, _) => UpdateControls();
            title.TextChanged += (_, _) => UpdateControls();
            UpdateControls();
            _editor = dialog;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var patch = new Dictionary<string, object?>();
            if (title.Text.Trim() != reminder.Title) patch["title"] = title.Text.Trim();
            var originalDate = hasDate ? due.LocalDateTime.Date : (DateTime?)null;
            if (date.Date?.Date != originalDate || allDay.IsChecked != initialAllDay || time.Time != initialTime)
            {
                var isAllDay = date.Date is not null && allDay.IsChecked == true;
                patch["due_date"] = MainWindow.FormatDueDate(date.Date, isAllDay, time.Time);
                patch["all_day"] = isAllDay;
            }
            if (priority.SelectedIndex != initialPriority) patch["priority"] = priorities[priority.SelectedIndex];
            if (patch.Count > 0) await _update(reminder, patch);
        }
        catch (Exception error) { ShowError("CouldntUpdateReminder", error); }
        finally { _editor = null; _editing = false; RenderRows(); }
    }

    public async Task AnimateCompletionAsync(string id)
    {
        if (!_rowElements.TryGetValue(id, out var row) || !_placement.IsAlive ||
            !new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;

        var visual = ElementCompositionPreview.GetElementVisual(row);
        using var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = TimeSpan.FromMilliseconds(180);
        fade.InsertKeyFrame(1, 0.2f);
        try
        {
            visual.StartAnimation(nameof(visual.Opacity), fade);
            await Task.Delay(fade.Duration);
        }
        finally { visual.StopAnimation(nameof(visual.Opacity)); }
    }

    private static void AddAt(Grid grid, FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
}
