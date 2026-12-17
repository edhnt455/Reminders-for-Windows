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
    private readonly Button _lists = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _caption = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _count = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _header = new();
    private readonly Grid _footer = new();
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
    private ContentDialog? _editor;
    private Flyout? _titleEditor;
    private bool _requestingSync;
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
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var title = new Grid { ColumnSpacing = 8 };
        title.ColumnDefinitions.Add(new());
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(title, _caption, 0, 0);
        AddAt(title, new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(39, 103, 159, 234)),
            CornerRadius = new CornerRadius(12), MinWidth = 23, Padding = new Thickness(6, 1, 6, 2),
            VerticalAlignment = VerticalAlignment.Center, Child = _count
        }, 0, 1);
        AddAt(title, new FontIcon { Glyph = "\uE70D", FontSize = 10, Opacity = 0.65 }, 0, 2);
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

        var body = new StackPanel { Children = { _notice, _tasks }, VerticalAlignment = VerticalAlignment.Top };
        AddAt(layout, new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        }, 1, 0);
        AddAt(layout, _loading, 1, 0);
        _footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _footer.ColumnDefinitions.Add(new());
        _footer.Background = new SolidColorBrush(ColorHelper.FromArgb(15, 128, 128, 128));
        _footer.CornerRadius = new CornerRadius(9);
        AddAt(_footer, new FontIcon { Glyph = "\uE710", FontSize = 14, Margin = new Thickness(10, 0, 0, 0), Opacity = 0.75 }, 0, 0);
        _quickAdd.Background = new SolidColorBrush(Colors.Transparent);
        _quickAdd.BorderThickness = new Thickness(0);
        AddAt(_footer, _quickAdd, 0, 1);
        AddAt(layout, _footer, 2, 0);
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
        _showShadow = preferences.Shadow;
        _root.RequestedTheme = preferences.Theme switch
        {
            "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default
        };
        _root.Padding = new Thickness(_showShadow ? 4 : 0);
        _surface.Padding = new Thickness(_compact ? 8 : 12);
        _surface.CornerRadius = new CornerRadius(_compact ? 0 : 16);
        _surface.BorderThickness = new Thickness(preferences.Border ? 1 : 0);
        _quickAdd.FontSize = _fontSize;
        _caption.FontSize = _fontSize + 4;
        _count.FontSize = Math.Max(11, _fontSize - 1);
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
        _titleEditor?.Hide();
        _editor?.Hide();
        _placement.Hide();
    }

    public void CloseForTeardown()
    {
        _teardown = true;
        _titleEditor?.Hide();
        _editor?.Hide();
        Close();
    }

    private void PaintSurface()
    {
        var dark = _root.ActualTheme == ElementTheme.Dark;
        var alpha = (byte)Math.Round(Math.Clamp(_appearance.Opacity, 0, 100) * 2.55);
        _surface.Background = new SolidColorBrush(dark
            ? ColorHelper.FromArgb(alpha, 28, 28, 30) : ColorHelper.FromArgb(alpha, 250, 250, 252));
        _count.Foreground = new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 173, 209, 255) : ColorHelper.FromArgb(255, 22, 77, 151));
        _surface.BorderBrush = new SolidColorBrush(dark ? ColorHelper.FromArgb(40, 255, 255, 255) : ColorHelper.FromArgb(28, 0, 0, 0));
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
        _loadedSelection = selection;
        _rows = [];
        _tasks.Children.Clear();
        _rowElements.Clear();
        _notice.IsOpen = false;
        SetLoading(true);
    }

    private void SetLoading(bool loading)
    {
        _count.Text = loading ? "…" : _rows.Count.ToString();
        _loading.IsActive = loading;
        _loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetRows(IReadOnlyList<ReminderItem> rows)
    {
        _rows = rows;
        SetLoading(false);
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
        if (_rows.Count == 0) return;

        var sections = ReminderGrouping.Group(_rows, "upcoming", "due", DateTimeOffset.Now);
        foreach (var section in sections)
        {
            if (sections.Count == 1)
            {
                foreach (var reminder in section.Items) AddReminderRow(_tasks, reminder);
                continue;
            }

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
            foreach (var reminder in section.Items) AddReminderRow(rows, reminder);
            _tasks.Children.Add(heading);
            _tasks.Children.Add(rows);
        }
    }

    private void AddReminderRow(StackPanel panel, ReminderItem reminder)
    {
        var row = CreateRow(reminder);
        _rowElements[reminder.Id] = row;
        panel.Children.Add(row);
    }

    private Grid CreateRow(ReminderItem reminder)
    {
        var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, _compact ? 1 : 4, 0, _compact ? 1 : 4) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        var complete = new Button
        {
            Content = new FontIcon { Glyph = "\uEA3A", FontSize = _fontSize + 2 },
            IsEnabled = !_writes.Contains(reminder.Id), Padding = new Thickness(4),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(complete, L10n.Get("DesktopMarkComplete") + " " + reminder.DisplayTitle);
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
        var content = new Grid { ColumnSpacing = 6 };
        content.ColumnDefinitions.Add(new());
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        AddAt(content, title, 0, 0);
        AddAt(content, detail, 0, 1);
        var editTitle = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(0), MinHeight = 0, MinWidth = 0
        };
        AutomationProperties.SetName(editTitle, L10n.Get("DesktopEditReminder") + " " + reminder.DisplayTitle);
        editTitle.Click += (_, _) => EditTitle(editTitle, reminder);
        AddAt(row, editTitle, 0, 1);
        row.Background = new SolidColorBrush(Colors.Transparent);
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

    private void EditTitle(Button anchor, ReminderItem reminder)
    {
        if (_editing || _writes.Contains(reminder.Id)) return;
        var title = new TextBox
        {
            Text = reminder.Title, Header = L10n.Get("ReminderTitle"),
            FontSize = _fontSize, TextWrapping = TextWrapping.Wrap, MaxHeight = 140
        };
        var save = new Button { Content = L10n.Get("SaveChanges"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = L10n.Get("Cancel") };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel, save }
        };
        var error = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        var popup = new Flyout
        {
            ShouldConstrainToRootBounds = false,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel
            {
                Width = 288, RequestedTheme = _root.ActualTheme, FlowDirection = _root.FlowDirection,
                Spacing = 12, Children = { title, error, actions }
            }
        };
        var saving = false;
        void Validate() => save.IsEnabled = !saving && !string.IsNullOrWhiteSpace(title.Text) && title.Text.Trim() != reminder.Title;
        async Task SaveAsync()
        {
            if (!save.IsEnabled || saving) return;
            saving = true;
            title.IsReadOnly = true;
            cancel.IsEnabled = false;
            Validate();
            try
            {
                await _update(reminder, new() { ["title"] = title.Text.Trim() });
                popup.Hide();
            }
            catch (Exception ex)
            {
                error.Text = L10n.Error(ex);
                error.Visibility = Visibility.Visible;
            }
            finally
            {
                saving = false;
                title.IsReadOnly = false;
                cancel.IsEnabled = true;
                Validate();
            }
        }

        title.TextChanged += (_, _) => Validate();
        title.KeyDown += async (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                if (!saving) popup.Hide();
                return;
            }
            if (args.Key != VirtualKey.Enter) return;
            args.Handled = true;
            await SaveAsync();
        };
        save.Click += async (_, _) => await SaveAsync();
        cancel.Click += (_, _) => popup.Hide();
        popup.Opened += (_, _) => { title.Focus(FocusState.Programmatic); title.SelectAll(); };
        popup.Closed += (_, _) =>
        {
            _titleEditor = null;
            _editing = false;
            if (!_teardown) RenderRows();
        };
        Validate();
        _editing = true;
        _titleEditor = popup;
        try { popup.ShowAt(anchor); }
        catch (Exception ex)
        {
            _editing = false;
            _titleEditor = null;
            ShowError("CouldntUpdateReminder", ex);
        }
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
