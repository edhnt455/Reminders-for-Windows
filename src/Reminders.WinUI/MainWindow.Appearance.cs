using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Reminders.Windows.Services;
using Windows.UI.ViewManagement;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private DataTemplate? _windowsReminderTemplate;
    private Style? _windowsReminderRowStyle;
    private readonly Dictionary<string, long> _appleSmartCounts = [];
    private bool _restoringAppleNavigation;
    private bool _appleSidebarOpen = true;
    private bool _appleSearchOpen;
    private bool IsAppleStyle => _uiPreferences.InterfaceStyle == "apple";

    private readonly AccessibilitySettings _accessibility = new();

    private Brush AppleBrush(string name)
    {
        var palette = (ResourceDictionary)Root.Resources.MergedDictionaries[0].ThemeDictionaries[
            _accessibility.HighContrast ? "HighContrast" : Root.ActualTheme == ElementTheme.Dark ? "Dark" : "Default"];
        return (Brush)palette[name];
    }

    private void ReminderList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not ReminderItem reminder) return;
        AutomationProperties.SetName(args.ItemContainer, reminder.DisplayTitle);
        AutomationProperties.SetHelpText(args.ItemContainer, reminder.PriorityLabel);
    }
    private void UpdateReminderRowStyle() =>
        ReminderList.ItemContainerStyle = _bulkEditing ? (Style)Root.Resources["BulkRowStyle"]
            : IsAppleStyle ? (Style)Root.Resources["AppleRowStyle"] : _windowsReminderRowStyle;

    private void ApplyInterfaceStyle()
    {
        var apple = IsAppleStyle;
        Navigation.IsPaneVisible = !apple;
        Navigation.IsPaneToggleButtonVisible = !apple;
        ReminderList.ItemTemplate = apple ? (DataTemplate)Root.Resources["AppleReminderTemplate"] : _windowsReminderTemplate;
        UpdateReminderRowStyle();
        ApplyCalendarStyle(apple);
        _notesView?.ApplyAppearance(apple);
        ReminderList.Padding = apple ? new Thickness(18, 0, 22, 0) : new Thickness(12, 0, 12, 0);
        if (apple)
        {
            CalendarTitle.FontSize = ViewTitle.FontSize = 32;
            CalendarTitle.FontWeight = ViewTitle.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        }
        else
        {
            foreach (var title in new[] { ViewTitle, CalendarTitle })
            {
                title.ClearValue(TextBlock.FontSizeProperty);
                title.ClearValue(TextBlock.FontWeightProperty);
                title.ClearValue(TextBlock.ForegroundProperty);
            }
        }
        ReminderHeader.Margin = apple ? new Thickness(24, 12, 24, 0) : new Thickness(24, 0, 24, 8);
        ReminderHeader.MinHeight = apple ? 52 : 76;
        AppleSummary.Visibility = apple ? Visibility.Visible : Visibility.Collapsed;
        ReminderFooter.Visibility = apple ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new[] { ApplePaneButton, CalendarSidebarToggle, AppleSearchButton, AppleSortButton })
            button.Visibility = apple ? Visibility.Visible : Visibility.Collapsed;
        SortButton.Visibility = apple ? Visibility.Collapsed : Visibility.Visible;
        UpdateCompletedControls();
        ApplyDetailStyle(apple);
        SaveButton.Content = L10n.Get(apple ? "Save" : "SaveChanges");
        SaveButton.HorizontalAlignment = apple ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        SaveButton.MinWidth = apple ? 0 : 140;
        AddButton.Height = apple ? 40 : 36;
        if (apple)
        {
            AddButton.Width = 40;
            AddButton.CornerRadius = new CornerRadius(20);
            AddButton.Padding = new Thickness(0);
            DetailNotes.MinHeight = 80;
            DetailTitle.Header = L10n.Get("ReminderTitle");
            SaveButton.CornerRadius = new CornerRadius(10);
        }
        else
        {
            foreach (var property in new[] { FrameworkElement.WidthProperty, Control.PaddingProperty })
                AddButton.ClearValue(property);
            AddButton.CornerRadius = new CornerRadius(8);
            DetailNotes.ClearValue(FrameworkElement.MinHeightProperty);
            SaveButton.ClearValue(Control.CornerRadiusProperty);
            DetailTitle.ClearValue(TextBox.HeaderProperty);
        }
        var headerTemplate = apple ? (DataTemplate)Root.Resources["AppleFieldHeaderTemplate"] : null;
        DetailTitle.HeaderTemplate = headerTemplate;
        DetailNotes.HeaderTemplate = headerTemplate;
        DetailPriority.HeaderTemplate = headerTemplate;
        DetailList.HeaderTemplate = headerTemplate;
        DetailDate.HeaderTemplate = headerTemplate;
        DetailTime.HeaderTemplate = headerTemplate;
        DetailRepeatChoice.HeaderTemplate = headerTemplate;
        DetailRepeatInterval.HeaderTemplate = headerTemplate;
        if (!apple)
            foreach (var control in new Control[] { DetailTitle, DetailNotes, DetailPriority, DetailList, DetailDate, DetailTime, DetailRepeatChoice, DetailRepeatInterval })
                foreach (var property in new[] { Control.CornerRadiusProperty, Control.BackgroundProperty, Control.ForegroundProperty, Control.BorderBrushProperty, Control.BorderThicknessProperty })
                    control.ClearValue(property);
        if (apple) ApplyAppleColors();
        else
        {
            ReminderHost.ClearValue(Panel.BackgroundProperty);
            DetailsHost.ClearValue(Panel.BackgroundProperty);
            DetailFooter.ClearValue(Border.BackgroundProperty);
            foreach (var button in new[] { AddButton, SaveButton })
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
            }
        }
        UpdateAppleDetailVisibility();
        UpdateSidebarLayout();
        UpdateSearchVisibility();
        RebuildAppleNavigation();
        UpdateViewAccent();
        UpdatePaneLayout();
    }

    private void ApplyDetailStyle(bool apple)
    {
        DetailHeader.MinHeight = apple ? 60 : 64;
        DetailHeader.Padding = apple ? new Thickness(20, 14, 20, 6) : new Thickness(20, 12, 20, 12);
        DetailActions.Visibility = apple ? Visibility.Collapsed : Visibility.Visible;
        DetailFields.Padding = apple ? new Thickness(20, 12, 20, 12) : new Thickness(20, 0, 20, 20);
        DetailFields.Spacing = apple ? 14 : 16;
        DetailScheduleHeading.Visibility = apple ? Visibility.Collapsed : Visibility.Visible;
        AppleDeleteButton.Visibility = apple ? Visibility.Visible : Visibility.Collapsed;
        AppleDeleteColumn.Width = apple ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (apple)
        {
            DetailScheduleCard.Padding = new Thickness(0);
            DetailScheduleCard.BorderThickness = new Thickness(0);
            DetailScheduleCard.Background = null;
            if (DetailMore.Content is not null)
            {
                DetailMore.Content = null;
                DetailFields.Children.Remove(DetailMore);
                DetailFields.Children.Remove(AddSubtaskButton);
                DetailFields.Children.Insert(4, DetailMoreFields);
                DetailFields.Children.Insert(5, AddSubtaskButton);
            }
        }
        else
        {
            DetailScheduleCard.ClearValue(Border.PaddingProperty);
            DetailScheduleCard.ClearValue(Border.BorderThicknessProperty);
            DetailScheduleCard.ClearValue(Border.BackgroundProperty);
            if (DetailMore.Content is null)
            {
                DetailFields.Children.Remove(DetailMoreFields);
                DetailFields.Children.Remove(AddSubtaskButton);
                DetailMore.Content = DetailMoreFields;
                DetailFields.Children.Insert(3, AddSubtaskButton);
                DetailFields.Children.Insert(5, DetailMore);
            }
        }
    }

    private static void PopulatePriorityChoices(ComboBox combo)
    {
        foreach (var value in new long[] { 0, 9, 5, 1 })
        {
            var label = ReminderItem.DescribePriority(value);
            var item = new ComboBoxItem { Content = value == 0 ? L10n.Get("None") : ReminderItem.FormatPriority(value), Tag = value };
            AutomationProperties.SetName(item, label);
            ToolTipService.SetToolTip(item, label);
            combo.Items.Add(item);
        }
        combo.SelectedIndex = 0;
    }

    private void ApplyAppleColors()
    {
        ReminderHost.Background = AppleBrush("AppleCanvasBrush");
        CalendarTitle.Foreground = AppleBrush("AppleTextBrush");
        DetailsHost.Background = AppleBrush("AppleSidebarBrush");
        DetailFooter.Background = AppleBrush("AppleSidebarBrush");
        StyleAppleFields(AppleBrush("AppleFieldBrush"), DetailTitle, DetailNotes, DetailPriority, DetailList, DetailDate,
            DetailTime, DetailRepeatChoice, DetailRepeatInterval);
        AddButton.Background = SaveButton.Background = AppleBrush("AppleAccentFillBrush");
        AddButton.Foreground = SaveButton.Foreground = AppleBrush("AppleOnAccentBrush");
        UpdateViewAccent();
    }

    private void StyleAppleFields(Brush fill, params Control[] controls)
    {
        var foreground = AppleBrush("AppleTextBrush");
        var outline = AppleBrush("AppleDividerBrush");
        foreach (var control in controls)
        {
            control.Background = fill;
            control.Foreground = foreground;
            control.CornerRadius = new CornerRadius(10);
            control.BorderBrush = outline;
            control.BorderThickness = new Thickness(1);
        }
    }

    private void UpdateViewAccent()
    {
        UpdateViewSubtitle();
        if (!IsAppleStyle) return;
        var accent = _view.Kind == NavKind.Smart ? _view.Key switch
        {
            "today" => "AppleBlueBrush",
            "upcoming" => "AppleRedBrush",
            _ => "AppleTextBrush"
        } : "AppleBlueBrush";
        ViewTitle.Foreground = AppleBrush(accent);
        if (_view.Kind == NavKind.List && !_accessibility.HighContrast)
        {
            var color = ListColor(_lists.FirstOrDefault(list => list.Id == _view.Key));
            if (ColorBrush(color) is SolidColorBrush brush && ContrastRatio(brush.Color, ((SolidColorBrush)AppleBrush("AppleCanvasBrush")).Color) >= 3)
                ViewTitle.Foreground = brush;
        }
    }

    private void UpdateViewSubtitle()
    {
        ViewSubtitle.Text = _view.Kind == NavKind.Tag ? L10n.Get("FilteredByTag")
            : _view is { Kind: NavKind.Smart, Key: "today" } && !IsAppleStyle
                ? L10n.FormatDueDate("DueDateAllDay", DateTime.Today) : "";
        ViewSubtitle.Visibility = ViewSubtitle.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static double ContrastRatio(global::Windows.UI.Color foreground, global::Windows.UI.Color background)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(global::Windows.UI.Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        var a = Luminance(foreground);
        var b = Luminance(background);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private string ListColor(ReminderList? list)
    {
        if (list is null) return "#AF52DE";
        _uiPreferences.Lists.TryGetValue(list.Id, out var appearance);
        return appearance?.Color ?? list.ColorHex ?? "#AF52DE";
    }

    private void UpdateSidebarLayout()
    {
        if (Root.ActualWidth <= 0) return;
        var compact = Root.ActualWidth < 600;
        if (_compactNavigation != compact)
        {
            _compactNavigation = compact;
            SetPanePinned(_panePinnedOpen, persist: false);
        }
        var mode = compact ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
        var modeChanged = AppleSplit.DisplayMode != mode;
        AppleSplit.DisplayMode = mode;
        AppleSplit.OpenPaneLength = compact ? Math.Min(268, Root.ActualWidth) : Root.ActualWidth < 900 ? 224 : 248;
        if (!compact || modeChanged || !IsAppleStyle)
            AppleSplit.IsPaneOpen = IsAppleStyle && !compact && _appleSidebarOpen;
    }

    private void DismissCompactSidebar()
    {
        if (AppleSplit.DisplayMode == SplitViewDisplayMode.Overlay) AppleSplit.IsPaneOpen = false;
    }

    private async void AppleSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Content: NavEntry entry }) await SelectViewAsync(entry);
    }

    private void RebuildAppleNavigation()
    {
        if (!IsAppleStyle) return;
        _restoringAppleNavigation = true;
        try
        {
            AppleSmartLists.Items.Clear(); AppleLists.Items.Clear(); AppleTags.Items.Clear();
            AppleTagsSection.Visibility = _tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (scope, color) in new[]
            {
                ("today", ""), ("upcoming", ""), ("calendar", "#4275D1"), ("notes", "#F6BB39"), ("all", "#566579"),
                ("completed", "#16854B"), ("deleted", "#74747D")
            })
            {
                var item = Navigation.MenuItems.OfType<NavigationViewItem>().First(item => Equals(item.Tag, $"smart:{scope}"));
                if (item.Visibility == Visibility.Collapsed) continue;
                var glyph = ((FontIcon)item.Icon).Glyph;
                var entry = new NavEntry(item.Content.ToString()!, glyph, NavKind.Smart, scope, _appleSmartCounts.GetValueOrDefault(scope), color);
                if (scope is "today" or "upcoming")
                {
                    var tile = scope == "today" ? AppleToday : AppleUpcoming;
                    tile.Content = entry;
                    var label = NavigationLabel(entry);
                    AutomationProperties.SetName(tile, label);
                    ToolTipService.SetToolTip(tile, label);
                }
                else AppleSmartLists.Items.Add(AppleNavigationRow(entry));
            }
            foreach (var list in OrderedLists())
            {
                _uiPreferences.Lists.TryGetValue(list.Id, out var appearance);
                var row = AppleNavigationRow(new(list.Title, appearance?.Glyph ?? "\uE8FD", NavKind.List, list.Id, list.Count, ListColor(list)));
                row.ContextFlyout = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => item.Tag?.ToString() == $"list:{list.Id}")?.ContextFlyout;
                AppleLists.Items.Add(row);
            }
            foreach (var tag in _tags)
            {
                var button = new ToggleButton
                {
                    Content = "#" + tag, Tag = tag, FontSize = 13,
                    BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                button.Click += async (_, _) => await SelectViewAsync(new("#" + tag, "\uE8EC", NavKind.Tag, tag));
                AppleTags.Items.Add(button);
            }
            RestoreAppleSelection();
        }
        finally { _restoringAppleNavigation = false; }
    }

    private ListViewItem AppleNavigationRow(NavEntry entry)
    {
        var hideCount = entry.Kind == NavKind.Smart && entry.Key is "completed" or "calendar" or "notes";
        var grid = new Grid { MinHeight = 36, Padding = new Thickness(8, 0, 10, 0), ColumnSpacing = 9 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var iconSize = entry.Kind == NavKind.Smart ? 24 : 22;
        var iconFill = _accessibility.HighContrast ? AppleBrush("AppleAccentFillBrush") : ColorBrush(entry.Color);
        var iconInk = _accessibility.HighContrast ? AppleBrush("AppleOnAccentBrush")
            : new SolidColorBrush(iconFill is SolidColorBrush fill && ContrastRatio(fill.Color, Microsoft.UI.Colors.White) < 3
                ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        var icon = new Border
        {
            Width = iconSize, Height = iconSize, CornerRadius = new CornerRadius(iconSize / 2d),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = iconFill,
            Child = new FontIcon { Glyph = entry.Glyph, FontSize = 12, Foreground = iconInk }
        };
        var title = new TextBlock
        {
            Text = entry.Label, FontSize = 14, Foreground = AppleBrush("AppleTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(title, entry.Label);
        Grid.SetColumn(title, 1);
        grid.Children.Add(icon);
        grid.Children.Add(title);
        if (!hideCount && entry.Count > 0)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var count = new TextBlock
            {
                Text = entry.Count.ToString("N0"), FontSize = 12,
                Foreground = AppleBrush("AppleSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(count, 2);
            grid.Children.Add(count);
        }
        var row = new ListViewItem { Content = grid, Tag = entry, Style = (Style)Root.Resources["AppleRowStyle"] };
        if (entry.Kind == NavKind.List)
        {
            row.AllowDrop = true;
            row.DragOver += ListDropTarget_DragOver;
            row.Drop += ListDropTarget_Drop;
        }
        AutomationProperties.SetName(row, hideCount ? entry.Label : NavigationLabel(entry));
        return row;
    }

    private static string NavigationLabel(NavEntry entry) => L10n.Format("SidebarListAccessibleName", entry.Label,
        L10n.Format(entry.Count == 1 ? "ReminderCountOne" : "ReminderCountMany", entry.Count));

    private void RestoreAppleSelection()
    {
        var restoring = _restoringAppleNavigation;
        _restoringAppleNavigation = true;
        AppleToday.IsChecked = _view.Kind == NavKind.Smart && _view.Key == "today";
        AppleUpcoming.IsChecked = _view.Kind == NavKind.Smart && _view.Key == "upcoming";
        foreach (var tag in AppleTags.Items.OfType<ToggleButton>())
            tag.IsChecked = _view.Kind == NavKind.Tag && Equals(tag.Tag, _view.Key);
        foreach (var selector in new[] { AppleSmartLists, AppleLists })
            selector.SelectedItem = selector.Items.OfType<ListViewItem>().FirstOrDefault(item => item.Tag is NavEntry entry && entry.Kind == _view.Kind && entry.Key == _view.Key);
        _restoringAppleNavigation = restoring;
    }

    private async void AppleNavigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringAppleNavigation || !IsAppleStyle) return;
        if (((ListView)sender).SelectedItem is ListViewItem { Tag: NavEntry entry }) await SelectViewAsync(entry);
    }

    private void UpdateDemoAppleCounts()
    {
        var active = _demoRows.Where(row => !row.Deleted && !row.Completed).ToList();
        _appleSmartCounts["today"] = active.Count(row => DateTimeOffset.TryParse(row.DueDate, out var due) && due.LocalDateTime.Date <= DateTime.Today);
        _appleSmartCounts["upcoming"] = active.Count(row => row.DueDate is not null);
        _appleSmartCounts["all"] = active.Count;
        _appleSmartCounts["completed"] = _demoRows.Count(row => row.Completed && !row.Deleted);
        _appleSmartCounts["deleted"] = _demoRows.Count(row => row.Deleted);
        foreach (var list in _lists) list.Count = active.Count(row => row.ListId == list.Id);
        RebuildAppleNavigation();
    }

    private void UpdateSearchVisibility()
    {
        SearchRow.Visibility = !IsAppleStyle || _appleSearchOpen || !string.IsNullOrWhiteSpace(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }
    private void RevealSearch()
    {
        if (IsAppleStyle)
        {
            DismissCompactSidebar();
            _appleSearchOpen = true;
            UpdateSearchVisibility();
        }
        // On first reveal the text box is created during layout.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (SearchRow.Visibility == Visibility.Visible && !_dialogOpen && !AppTourActive)
                SearchBox.Focus(FocusState.Programmatic);
        });
    }
    private void AppleSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_appleSearchOpen && string.IsNullOrWhiteSpace(SearchBox.Text)) { _appleSearchOpen = false; UpdateSearchVisibility(); }
        else RevealSearch();
    }
    private void AppleSort_Click(object sender, RoutedEventArgs e) => SortButton.Flyout?.ShowAt(AppleSortButton);
    private void ApplePane_Click(object sender, RoutedEventArgs e)
    {
        AppleSplit.IsPaneOpen = !AppleSplit.IsPaneOpen;
        if (AppleSplit.DisplayMode == SplitViewDisplayMode.Inline) _appleSidebarOpen = AppleSplit.IsPaneOpen;
    }
    private void UpdateCompletedControls()
    {
        var available = !_bulkEditing && (_view.Kind != NavKind.Smart || _view.Key != "completed");
        ShowCompleted.Visibility = !IsAppleStyle && available ? Visibility.Visible : Visibility.Collapsed;
        AppleShowCompleted.Visibility = IsAppleStyle && available ? Visibility.Visible : Visibility.Collapsed;
        AppleShowCompleted.IsChecked = ShowCompleted.IsOn;
    }

    private void UpdateAppleDetailVisibility()
    {
        AppleClearDue.Visibility = DetailDate.Date is not null ? Visibility.Visible : Visibility.Collapsed;
        AppleDetailStatus.Visibility = IsAppleStyle && !string.IsNullOrEmpty(AppleDetailStatus.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AppleShowCompleted_Click(object sender, RoutedEventArgs e) => ShowCompleted.IsOn = AppleShowCompleted.IsChecked == true;
    private void AppleClearDue_Click(object sender, RoutedEventArgs e) => DetailDate.Date = null;
    private async void AppleSettings_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();
    private async void AppleSync_Click(object sender, RoutedEventArgs e) => await RequestManualSyncAsync();

    private async Task RequestManualSyncAsync()
    {
        if (_demo || _sync.IsLocalDemo)
            ShowInfo(L10n.Get("LocalStorage"), L10n.Get(_demo ? "DemoModeDescription" : "LocalAccountSyncDisabled"), InfoBarSeverity.Informational);
        else await RequestSyncAsync(automatic: false);
    }

    private async void AppleConflicts_Click(object sender, RoutedEventArgs e)
    {
        if (await ConfirmLeaveDetailAsync()) await ResolveConflictsAsync();
    }
}
