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

internal sealed partial class DesktopWidgetWindow : Window
{
    private readonly Grid _root = new();
    private readonly Border _surface = new();
    private readonly InfoBar _notice = new() { IsClosable = true, Severity = InfoBarSeverity.Error };
    private readonly Button _lists = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _caption = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _header = new();
    private readonly Grid _quickAddContainer = new();
    private bool _hovered;
    private readonly TextBox _quickAdd = new() { PlaceholderText = L10n.Get("AddReminder") };
    private readonly StackPanel _tasks = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Top };
    private readonly ProgressRing _loading = new()
    {
        Width = 20, Height = 20, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private string? _loadedSelection;
    private readonly Thumb _drag = new() { MinWidth = 32 };
    private readonly Thumb _resize = new() { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Button _more = new() { Content = new FontIcon { Glyph = "\uE712", FontSize = 15 } };
    private readonly HashSet<ReminderSectionId> _collapsed = [];
    private readonly HashSet<string> _writes = [];
    private readonly DesktopWidgetPlacement _placement;
    private readonly Func<string, Task> _add;
    private readonly Func<ReminderItem, Dictionary<string, object?>, Task> _update;
    private bool _teardown;
    private Window? _editor;
    private bool _requestingSync;
    private readonly Dictionary<string, FrameworkElement> _rowElements = [];
    private bool _editing;
    private bool _adding;
    private bool _compact;
    private double _fontSize = 14;
    private readonly SolidColorBrush _highPriority = new();
    private readonly SolidColorBrush _mediumPriority = new();
    private readonly SolidColorBrush _lowPriority = new();
    private readonly ThemeShadow _shadow = new();
    private readonly UIElement _shadowReceiver = new Grid();
    private IReadOnlyList<ReminderItem> _rows = [];

    public event Action<string>? SelectionChanged;
    public event Action<ReminderItem>? OpenRequested;
    public event Action? ToggleModeRequested;
    public event Action? SettingsRequested;
    public event Func<Task>? SyncRequested;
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
        // Keep the grip on the physical left even with a mirrored layout.
        if (flowDirection == FlowDirection.RightToLeft)
        {
            _resize.HorizontalAlignment = HorizontalAlignment.Right;
            _resize.FlowDirection = FlowDirection.LeftToRight;
        }
        _root.ActualThemeChanged += (_, _) => PaintSurface();
        var layout = new Grid { RowSpacing = 4 };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());

        var title = new Grid { ColumnSpacing = 8 };
        title.ColumnDefinitions.Add(new());
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(title, _caption, 0, 0);
        AddAt(title, new FontIcon { Glyph = "\uE70D", FontSize = 10, Opacity = 0.65 }, 0, 1);
        _lists.Content = title;
        foreach (var button in new[] { _lists, _more })
        {
            button.Background = new SolidColorBrush(Colors.Transparent);
            button.BorderThickness = new Thickness(0);
            button.Padding = new Thickness(6, 3, 6, 3);
        }
        _header.ColumnDefinitions.Add(new());
        _header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(_header, _drag, 0, 0);
        AddAt(_header, _lists, 0, 0);
        _lists.HorizontalAlignment = HorizontalAlignment.Left;
        _header.SizeChanged += (_, _) => _lists.MaxWidth = Math.Max(0, _header.ActualWidth - _more.ActualWidth - 32);
        AddAt(_header, _more, 0, 1);
        AddAt(layout, _header, 0, 0);

        var body = new StackPanel { Margin = new Thickness(8, 0, 0, 0), Children = { _notice, _tasks }, VerticalAlignment = VerticalAlignment.Top };
        AddAt(layout, _scroll = new ScrollViewer
        {
            IsTabStop = true,
            Margin = new Thickness(-8, 0, 0, 0), Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        }, 2, 0);
        AddAt(layout, _insertion, 2, 0);
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.Escape || _reorder is null) return;
            e.Handled = true;
            FinishReorder(false);
        }), true);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) FinishReorder(false);
        };
        _scroll.ViewChanged += (_, _) => UpdateReorder();
        _edgeScroll.Tick += (_, _) => ScrollDuringReorder();
        AddAt(layout, _loading, 2, 0);
        _quickAddContainer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _quickAddContainer.ColumnDefinitions.Add(new());
        _quickAddContainer.CornerRadius = new CornerRadius(9);
        _quickAddContainer.BorderThickness = new Thickness(1);
        _quickAddContainer.Margin = new Thickness(0, 6, 0, 6);
        AddAt(_quickAddContainer, new FontIcon { Glyph = "\uE710", FontSize = 14, Margin = new Thickness(10, 0, 0, 0), Opacity = 0.75 }, 0, 0);
        // Keep the native text editor transparent in every visual state.
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            _quickAdd.Resources["TextControlBackground" + state] = new SolidColorBrush(Colors.Transparent);
            _quickAdd.Resources["TextControlBorderBrush" + state] = new SolidColorBrush(Colors.Transparent);
        }
        _quickAdd.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        _quickAdd.Background = new SolidColorBrush(Colors.Transparent);
        _quickAdd.BorderThickness = new Thickness(0);
        _quickAdd.MinHeight = 36;
        _quickAdd.GotFocus += (_, _) => PaintQuickAddBorder();
        _quickAdd.LostFocus += (_, _) => PaintQuickAddBorder();
        AddAt(_quickAddContainer, _quickAdd, 0, 1);
        _quickAddContainer.Tapped += (_, _) => _quickAdd.Focus(FocusState.Pointer);
        AddAt(layout, _quickAddContainer, 1, 0);
        _surface.Child = layout;
        _root.Children.Add(_shadowReceiver);
        _root.Children.Add(_surface);
        _root.Children.Add(_resize);
        Content = _root;

        AutomationProperties.SetName(_lists, L10n.Get("List"));
        AutomationProperties.SetName(_loading, L10n.Get("Reminders"));
        AutomationProperties.SetName(_quickAdd, L10n.Get("AddReminder"));
        AutomationProperties.SetName(_more, L10n.Get("DesktopWidgetActions"));
        _quickAdd.KeyDown += QuickAdd_KeyDown;
        _drag.Template = (ControlTemplate)XamlReader.Load("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb">
              <Grid Background="Transparent"/>
            </ControlTemplate>
            """);
        _resize.Template = (ControlTemplate)XamlReader.Load("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb">
              <Grid Background="Transparent">
                <Path Data="M 4,8 L 12,16 M 4,12 L 8,16" Stroke="{ThemeResource TextFillColorSecondaryBrush}" StrokeThickness="1"/>
              </Grid>
            </ControlTemplate>
            """);
        _drag.DragCompleted += (_, _) => SaveGeometry();
        _resize.DragCompleted += (_, _) => SaveGeometry();
        _drag.DragStarted += (_, _) => BeginGeometryChange();
        _resize.DragStarted += (_, _) => BeginGeometryChange();
        _drag.DragDelta += (_, args) => ChangeGeometry(args.HorizontalChange, args.VerticalChange, resize: false);
        _resize.DragDelta += (_, args) => ChangeGeometry(args.HorizontalChange, args.VerticalChange, resize: true);
        _root.PointerEntered += (_, _) => { _hovered = true; UpdateAffordances(); };
        _root.PointerExited += (_, _) => { _hovered = false; UpdateAffordances(); };
        _root.GotFocus += (_, _) => UpdateAffordances();
        _root.LostFocus += (_, _) => UpdateAffordances();
        UpdateAffordances();
        _more.Flyout = BuildActions(alwaysOnTop: false);
        AppWindow.Closing += (_, args) =>
        {
            if (_teardown) return;
            args.Cancel = true;
            HideRequested?.Invoke();
        };
    }

    public bool IsAlive => _placement.IsAlive;

    private void UpdateAffordances()
    {
        var visible = _hovered || _root.XamlRoot is { } root &&
            FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard };
        _more.Opacity = _resize.Opacity = visible ? 1 : 0;
    }

    private IReadOnlyList<NavEntry> _choices = [];
    private string? _selection;

    public void SetLists(IReadOnlyList<NavEntry> lists, string selection)
    {
        if (_selection == selection && _choices.SequenceEqual(lists)) return;
        _choices = lists;
        _selection = selection;
        var menu = new MenuFlyout();
        _caption.Text = lists[0].Label;
        foreach (var entry in lists)
        {
            var key = entry.Kind == NavKind.List ? "list:" + entry.Key : entry.Key;
            if (key == selection) _caption.Text = entry.Label;
            var item = new MenuFlyoutItem { Text = entry.Label };
            if (key == selection) item.Icon = new FontIcon { Glyph = "\uE73E" };
            item.Click += (_, _) => SelectionChanged?.Invoke(key);
            menu.Items.Add(item);
        }
        _lists.Flyout = menu;
        AutomationProperties.SetName(_lists, L10n.Get("List") + " " + _caption.Text);
        ToolTipService.SetToolTip(_lists, _caption.Text);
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
        var showSurface = preferences.Opacity > 0;
        var showShadow = showSurface && preferences.Shadow;
        _root.RequestedTheme = preferences.Theme switch
        {
            "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default
        };
        _root.Padding = new Thickness(showShadow ? 4 : 0);
        _surface.Padding = new Thickness(_compact ? 8 : 12);
        _surface.CornerRadius = new CornerRadius(_compact ? 0 : 16);
        _surface.BorderThickness = new Thickness(showSurface && preferences.Border ? 1 : 0);
        _quickAdd.FontSize = _fontSize;
        _caption.FontSize = _fontSize + 4;
        _drag.Visibility = _resize.Visibility = preferences.LockMode == "none" ? Visibility.Visible : Visibility.Collapsed;
        if (showShadow && _shadow.Receivers.Count == 0) _shadow.Receivers.Add(_shadowReceiver);
        _surface.Shadow = showShadow ? _shadow : null;
        _surface.Translation = new(0, 0, showShadow ? 12 : 0);
        PaintSurface();
        if (rebuild) RenderRows();
        return RefreshPlacement();
    }

    public bool RefreshPlacement() => _placement.Apply(_appearance);

    public void Hide()
    {
        FinishReorder(false);
        _editor?.Close();
        _placement.Hide();
    }

    public void CloseForTeardown()
    {
        FinishReorder(false);
        _teardown = true;
        _editor?.Close();
        Close();
    }

    private void PaintSurface()
    {
        PaintQuickAddBorder();
        var dark = _root.ActualTheme == ElementTheme.Dark;
        _quickAddContainer.Background = new SolidColorBrush(dark
            ? ColorHelper.FromArgb(12, 255, 255, 255) : ColorHelper.FromArgb(8, 0, 0, 0));
        _highPriority.Color = dark ? ColorHelper.FromArgb(255, 255, 129, 130) : ColorHelper.FromArgb(255, 190, 31, 48);
        _mediumPriority.Color = dark ? ColorHelper.FromArgb(255, 255, 184, 86) : ColorHelper.FromArgb(255, 161, 79, 0);
        _lowPriority.Color = dark ? ColorHelper.FromArgb(255, 114, 186, 255) : ColorHelper.FromArgb(255, 0, 98, 185);
        var alpha = (byte)Math.Round(Math.Clamp(_appearance.Opacity, 0, 100) * 2.55);
        _surface.Background = new SolidColorBrush(dark
            ? ColorHelper.FromArgb(alpha, 28, 28, 30) : ColorHelper.FromArgb(alpha, 250, 250, 252));
        _surface.BorderBrush = new SolidColorBrush(dark ? ColorHelper.FromArgb(40, 255, 255, 255) : ColorHelper.FromArgb(28, 0, 0, 0));
    }

    private void PaintQuickAddBorder()
    {
        var dark = _root.ActualTheme == ElementTheme.Dark;
        _quickAddContainer.BorderBrush = _quickAdd.FocusState != FocusState.Unfocused
            ? new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 139, 153, 255) : ColorHelper.FromArgb(255, 83, 103, 232))
            : new SolidColorBrush(Colors.Transparent);
    }

    private MenuFlyout BuildActions(bool alwaysOnTop)
    {
        var flyout = new MenuFlyout();
        var sync = new MenuFlyoutItem { Text = L10n.Get("SyncNow") };
        sync.Click += async (_, _) =>
        {
            if (_requestingSync || SyncRequested is not { } request) return;
            _requestingSync = true;
            sync.IsEnabled = false;
            try { await request(); }
            catch (Exception error) { if (!_teardown) ShowError("SyncFailed", error); }
            finally { _requestingSync = false; sync.IsEnabled = true; }
        };
        flyout.Items.Add(sync);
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
            _appearance.ResizeFromBottomLeft(_dragStart, dx, dy, scale);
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
        FinishReorder(false, redraw: false);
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

    public void SetRows(IReadOnlyList<ReminderItem> rows, List<string>? order = null)
    {
        _order = order ?? [];
        _rows = rows;
        SetLoading(false);
        if (!_editing && (_reorder is null || rows.Count == 0)) RenderRows();
        else if (_reorder != null) _reorder.RefreshPending = true;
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
        FinishReorder(false, redraw: false);
        _tasks.Children.Clear();
        _rowElements.Clear();
        if (_loading.IsActive) return;
        if (_rows.Count == 0) return;

        var sections = ReminderGrouping.Group(_rows, "upcoming", "widget", DateTimeOffset.Now);
        foreach (var section in sections)
        {
            var items = WidgetOrder.Apply(section.Items, _order, item => item.Id);
            if (sections.Count == 1)
            {
                foreach (var reminder in items) AddReminderRow(_tasks, reminder, items.Count > 1);
                continue;
            }

            var expanded = !_collapsed.Contains(section.Section);
            var label = L10n.Get($"ReminderSection{section.Section}");
            var heading = new ToggleButton
            {
                Template = (ControlTemplate)Application.Current.Resources["WidgetSectionHeadingTemplate"],
                Content = new TextBlock { Text = (expanded ? "⌄  " : "›  ") + label, FontSize = _fontSize, TextWrapping = TextWrapping.Wrap },
                IsChecked = expanded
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
            foreach (var reminder in items) AddReminderRow(rows, reminder, items.Count > 1);
            _tasks.Children.Add(heading);
            _tasks.Children.Add(rows);
        }
    }

    private void AddReminderRow(StackPanel panel, ReminderItem reminder, bool sortable)
    {
        var row = CreateRow(reminder, sortable);
        _rowElements[reminder.Id] = row;
        panel.Children.Add(row);
    }

    private Grid CreateRow(ReminderItem reminder, bool sortable)
    {
        var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, _compact ? 1 : 4, 0, _compact ? 1 : 4) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        var complete = new RowButton
        {
            Content = new FontIcon { Glyph = "\uEA3A", FontSize = _fontSize + 2 },
            IsEnabled = !_writes.Contains(reminder.Id), Padding = new Thickness(4),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(complete, L10n.Get("DesktopMarkComplete") + " " + reminder.DisplayTitle);
        complete.InvokeClick = async () =>
        {
            if (!_writes.Add(reminder.Id)) return;
            // Keep focus in the list when disabling the button and rebuilding the rows.
            if (complete.FocusState != FocusState.Unfocused)
                _scroll.Focus(complete.FocusState);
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
        var priorityBrush = PriorityBrush(reminder.Priority);
        if (priorityBrush is not null) title.Foreground = priorityBrush;
        var titleWithPriority = priorityBrush is null
            ? reminder.DisplayTitle
            : $"{reminder.DisplayTitle} ({reminder.PriorityLabel})";
        ToolTipService.SetToolTip(title, titleWithPriority);
        var schedule = "";
        if (DateTimeOffset.TryParse(reminder.DueDate, out var value))
        {
            var due = value.LocalDateTime;
            if (due.Date < DateTime.Today || due.Date > DateTime.Today.AddDays(1)) schedule = reminder.DueText;
            else if (!reminder.AllDay) schedule = due.ToString("t");
        }
        var detail = new TextBlock
        {
            Text = schedule, Visibility = schedule.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            FontSize = Math.Max(10, _fontSize - 2), VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 112, TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (reminder.IsOverdue) detail.Foreground = reminder.AppleDueBrush;
        if (schedule.Length > 0) ToolTipService.SetToolTip(detail, reminder.DueText);
        AddAt(row, complete, 0, 0);
        var content = new Grid { ColumnSpacing = 6 };
        content.ColumnDefinitions.Add(new());
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(content, title, 0, 0);
        AddAt(content, detail, 0, 1);
        var editReminder = new RowButton
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(0), MinHeight = 0, MinWidth = 0
        };
        AutomationProperties.SetName(editReminder, L10n.Get("DesktopEditReminder") + " " + titleWithPriority);
        editReminder.InvokeClick = async () => await EditAsync(reminder, row);
        AddAt(row, editReminder, 0, 1);
        row.Background = new SolidColorBrush(Colors.Transparent);
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = L10n.Get("DesktopOpenReminder") };
        open.Click += (_, _) => OpenRequested?.Invoke(reminder);
        menu.Items.Add(open);
        row.ContextFlyout = menu;
        if (sortable) EnableReorder(row, reminder.Id, complete, editReminder);
        return row;
    }

    private SolidColorBrush? PriorityBrush(long priority) => priority switch
    {
        1 => _highPriority,
        5 => _mediumPriority,
        9 => _lowPriority,
        _ => null
    };

    private sealed class ScheduleButton : Button
    {
        private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly CalendarView _calendar = new() { SelectionMode = CalendarViewSelectionMode.Single, Height = 286 };
        private readonly TimePickerFlyout _picker = new() { ShouldConstrainToRootBounds = false };
        private readonly Button _timeButton = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly Button _allDay = new() { Content = L10n.Get("AllDay") };
        public DateTimeOffset? Date => _calendar.SelectedDates.Count == 0 ? null : _calendar.SelectedDates[0];
        public TimeSpan? Time { get; private set; }

        public ScheduleButton(DateTimeOffset? date, TimeSpan? time)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Background = new SolidColorBrush(Colors.Transparent);
            BorderThickness = new Thickness(0);
            Padding = new Thickness(4);
            var caption = new Grid { ColumnSpacing = 6 };
            caption.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            caption.ColumnDefinitions.Add(new());
            AddAt(caption, new FontIcon { Glyph = "\uE787", FontSize = 15 }, 0, 0);
            AddAt(caption, _label, 0, 1);
            Content = caption;

            var shortcuts = new Grid { ColumnSpacing = 4 };
            void Shortcut(string key, Func<DateTimeOffset?> getDate)
            {
                var button = new Button
                {
                    Content = new TextBlock { Text = L10n.Get(key), TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 5, 4, 5)
                };
                ToolTipService.SetToolTip(button, L10n.Get(key));
                button.Click += (_, _) => SelectDate(getDate());
                shortcuts.ColumnDefinitions.Add(new());
                AddAt(shortcuts, button, 0, shortcuts.ColumnDefinitions.Count - 1);
            }
            Shortcut("Today", () => DateTimeOffset.Now);
            Shortcut("ReminderSectionTomorrow", () => DateTimeOffset.Now.AddDays(1));
            Shortcut("ReminderSectionNoDate", () => null);

            var timeRow = new Grid { ColumnSpacing = 6 };
            timeRow.ColumnDefinitions.Add(new());
            timeRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            AddAt(timeRow, _timeButton, 0, 0);
            AddAt(timeRow, _allDay, 0, 1);
            _timeButton.Flyout = _picker;
            _picker.Time = time ?? TimeSpan.FromHours(9);
            _picker.TimePicked += (_, args) =>
            {
                if (Date is null) SelectDate(DateTimeOffset.Now);
                Time = args.NewTime;
                UpdateLabel();
            };
            _allDay.Click += (_, _) =>
            {
                Time = null;
                UpdateLabel();
            };
            Flyout = new Flyout
            {
                ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.Bottom,
                Content = new StackPanel { Width = 296, Spacing = 8, Children = { shortcuts, _calendar, timeRow } }
            };
            Time = time;
            SelectDate(date);
            _calendar.SelectedDatesChanged += (_, _) => UpdateLabel();
        }

        private void SelectDate(DateTimeOffset? date)
        {
            var previousTime = Time;
            _calendar.SelectedDates.Clear();
            if (date is { } value) _calendar.SelectedDates.Add(value);
            Time = date is null ? null : previousTime;
            _calendar.SetDisplayDate(date ?? DateTimeOffset.Now);
            UpdateLabel();
        }

        private void UpdateLabel()
        {
            if (Date is null) Time = null;
            var fullDate = L10n.Get("SetDueDate");
            if (Date is { } date)
            {
                var scheduled = date.Date.Add(Time.GetValueOrDefault());
                fullDate = scheduled.ToString(Time is null ? "d" : "g");
                _label.Text = date.Year == DateTime.Today.Year
                    ? L10n.Format(Time is null ? "DueDateAllDay" : "DueDateAndTime", scheduled)
                    : fullDate;
            }
            else _label.Text = fullDate;
            AutomationProperties.SetName(this, fullDate);
            ToolTipService.SetToolTip(this, fullDate);
            _timeButton.Content = Time is { } time
                ? L10n.Get("Time") + "   " + DateTime.Today.Add(time).ToString("t")
                : L10n.Get("Time");
            _allDay.Visibility = Time is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void PositionEditor(Window editor, FrameworkElement row)
    {
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var scale = _root.XamlRoot.RasterizationScale;
        int Pixels(double value) => (int)Math.Round(value * scale);
        var bounds = _placement.Bounds;
        var gap = Pixels(12);
        var width = Math.Min(Pixels(460), work.Width);
        var height = Math.Min(Pixels(390), work.Height);
        var spaceLeft = bounds.X - work.X - gap;
        var spaceRight = work.X + work.Width - (bounds.X + bounds.Width) - gap;
        var useLeft = spaceLeft >= width || spaceLeft >= spaceRight;
        var x = useLeft ? bounds.X - gap - width : bounds.X + bounds.Width + gap;
        var y = bounds.Y + Pixels(row.TransformToVisual(_root).TransformPoint(default).Y);
        editor.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
            Math.Clamp(x, work.X, work.X + work.Width - width),
            Math.Clamp(y, work.Y, work.Y + work.Height - height), width, height));
    }

    private async Task<bool> ShowEditorAsync(Grid header, TextBox title, TextBox notes, FrameworkElement row)
    {
        var panel = new Grid
        {
            RequestedTheme = _root.RequestedTheme, FlowDirection = _root.FlowDirection,
            Padding = new Thickness(22, 16, 22, 18), RowSpacing = 10
        };
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new());
        AddAt(panel, header, 0, 0);
        AddAt(panel, title, 1, 0);
        AddAt(panel, notes, 2, 0);
        void PaintEditor() => panel.Background = new SolidColorBrush(panel.ActualTheme == ElementTheme.Dark
            ? ColorHelper.FromArgb(255, 36, 36, 36) : ColorHelper.FromArgb(255, 250, 250, 252));
        panel.ActualThemeChanged += (_, _) => PaintEditor();
        panel.Loaded += (_, _) =>
        {
            PaintEditor();
            title.Focus(FocusState.Programmatic);
        };

        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = new Window { Title = L10n.Get("DesktopEditReminder"), Content = panel };
        _editor = editor;
        editor.Closed += (_, _) =>
        {
            _editor = null;
            result.TrySetResult(false);
        };
        var active = false;
        editor.Activated += (_, args) =>
        {
            active = args.WindowActivationState != WindowActivationState.Deactivated;
            if (active) return;
            // Let the current input finish, then read the controls before closing the window.
            editor.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!active && !_teardown && ReferenceEquals(_editor, editor)) result.TrySetResult(true);
            });
        };
        panel.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Escape) return;
            args.Handled = true;
            editor.Close();
        };
        editor.AppWindow.IsShownInSwitchers = false;
        if (editor.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = _appearance.AlwaysOnTop;
        }
        PositionEditor(editor, row);
        editor.Activate();
        return await result.Task;
    }

    private async Task EditAsync(ReminderItem reminder, FrameworkElement row)
    {
        if (_editor is not null) { _editor.Activate(); return; }
        if (_editing || _writes.Contains(reminder.Id) || _root.XamlRoot is null) return;
        _editing = true;
        try
        {
            var transparent = new SolidColorBrush(Colors.Transparent);
            var title = new TextBox
            {
                Text = reminder.Title, PlaceholderText = L10n.Get("ReminderTitle"),
                TextWrapping = TextWrapping.Wrap, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxHeight = 90,
                Background = transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 6, 4, 4)
            };
            var notes = new TextBox
            {
                Style = (Style)Application.Current.Resources["TaskNotesEditorStyle"],
                Text = reminder.Description ?? "", PlaceholderText = L10n.Get("DetailNotes/PlaceholderText"),
                Background = transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4),
                FontSize = 16, MinHeight = 0, MaxHeight = double.PositiveInfinity,
                VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(title, L10n.Get("ReminderTitle"));
            AutomationProperties.SetName(notes, L10n.Get("DetailNotes/Header"));
            var initialNotes = notes.Text;
            var complete = new CheckBox { MinWidth = 0, Padding = new Thickness(0) };
            AutomationProperties.SetName(complete, L10n.Get("DesktopMarkComplete"));
            ToolTipService.SetToolTip(complete, L10n.Get("DesktopMarkComplete"));
            var hasDate = DateTimeOffset.TryParse(reminder.DueDate, out var due);
            DateTimeOffset? originalDate = hasDate ? due.ToLocalTime() : null;
            TimeSpan? originalTime = hasDate && !reminder.AllDay ? due.LocalDateTime.TimeOfDay : null;
            var schedule = new ScheduleButton(originalDate, originalTime);
            var priority = reminder.Priority;
            var flag = new FontIcon { Glyph = "\uE7C1", FontSize = 16 };
            var menu = new MenuFlyout { ShouldConstrainToRootBounds = false };
            var priorityButton = new Button
            {
                Content = flag, Flyout = menu, Background = transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(8)
            };
            void SetPriority(long value)
            {
                priority = value;
                if (PriorityBrush(value) is { } brush) flag.Foreground = brush;
                else flag.ClearValue(IconElement.ForegroundProperty);
                var label = ReminderItem.DescribePriority(value);
                ToolTipService.SetToolTip(priorityButton, label);
                AutomationProperties.SetName(priorityButton, L10n.Get("Priority") + " " + label);
            }
            foreach (var value in new long[] { 1, 5, 9, 0 })
            {
                var icon = new FontIcon { Glyph = "\uE7C1" };
                if (PriorityBrush(value) is { } brush) icon.Foreground = brush;
                var item = new MenuFlyoutItem { Text = ReminderItem.DescribePriority(value), Icon = icon };
                item.Click += (_, _) => SetPriority(value);
                menu.Items.Add(item);
            }
            SetPriority(priority);
            var header = new Grid
            {
                BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 6),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(48, 128, 128, 128))
            };
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new());
            header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            AddAt(header, complete, 0, 0);
            AddAt(header, schedule, 0, 1);
            AddAt(header, priorityButton, 0, 2);
            if (!await ShowEditorAsync(header, title, notes, row) || _teardown || _editor is null) return;

            var patch = new Dictionary<string, object?>();
            // A blank title cannot be saved; retain the original while saving other edits.
            var editedTitle = title.Text.Trim();
            if (editedTitle.Length > 0 && editedTitle != reminder.Title) patch["title"] = editedTitle;
            if (notes.Text != initialNotes) patch["description"] = notes.Text;
            if (complete.IsChecked == true) patch["completed"] = true;
            if (schedule.Date?.Date != originalDate?.Date || schedule.Time != originalTime)
            {
                var isAllDay = schedule.Date is not null && schedule.Time is null;
                patch["due_date"] = MainWindow.FormatDueDate(schedule.Date, isAllDay, schedule.Time.GetValueOrDefault());
                patch["all_day"] = isAllDay;
            }
            if (priority != reminder.Priority) patch["priority"] = priority;
            _editor.Close();
            if (patch.Count > 0) await _update(reminder, patch);
        }
        catch (Exception error) { ShowError("CouldntUpdateReminder", error); }
        finally
        {
            _editor?.Close();
            _editing = false;
            if (!_teardown) RenderRows();
        }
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
