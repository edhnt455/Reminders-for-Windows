using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private const int DesktopSettingsCategory = 4;
    private TrayIcon? _tray;
    private DesktopWidgetWindow? _widget;
    private DispatcherTimer? _desktopTimer;
    private readonly LatestRequest _widgetLoads = new();
    private bool _widgetAttached;
    private bool _exitPending;
    private bool _widgetWritePending;
    private bool _widgetRefreshAfterWrite;
    private long _widgetAccountEpoch;
    private DateTime _widgetDate = DateTime.Today;

    private DesktopWidgetPreferences WidgetSettings => _uiPreferences.DesktopWidget ??= new();
    private bool CanShowWidget => !_windowClosed && !_accountBusy && !_syncDisposedForUpdate
        && AuthGate.Visibility == Visibility.Collapsed && WelcomeScreen.Visibility == Visibility.Collapsed
        && SetupGuide.Visibility == Visibility.Collapsed && (_demo || _sync.IsRunning);

    internal async Task LaunchAsync(bool background)
    {
        var debugPreview = Environment.GetCommandLineArgs().Any(arg => arg.StartsWith("--preview-", StringComparison.OrdinalIgnoreCase)
            || arg.StartsWith("--test-", StringComparison.OrdinalIgnoreCase));
        if (!debugPreview)
        {
            try
            {
                _tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
                    () => DispatcherQueue.TryEnqueue(ShowMainWindow), TrayMenu);
            }
            catch (Exception error) { AppLog.Error("Could not initialize the tray icon", error); }
        }

        var launchInBackground = background && !debugPreview && _uiPreferences.ICloudSetupCompleted && _tray?.EnsureVisible() == true;
        _desktopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _desktopTimer.Tick += DesktopTimer_Tick;
        if (launchInBackground) await InitializeSessionAsync();
        else Activate();
    }

    internal void ShowMainWindow()
    {
        if (_windowClosed) return;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        AppWindow.Show();
        Activate();
        DesktopForeground.Activate(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private TrayIcon.MenuItem[] TrayMenu()
    {
        var settings = WidgetSettings;
        var items = new List<TrayIcon.MenuItem>
        {
            new(L10n.Get("DesktopOpenApp"), () => Queue(ShowMainWindow)),
            new(L10n.Get(settings.Visible && _widgetAttached ? "DesktopHideWidget" : "DesktopShowWidget"),
                () => Queue(() => SetWidgetVisible(!settings.Visible || !_widgetAttached)))
        };
        if (CanShowWidget && !_demo && !_sync.IsLocalDemo)
            items.Insert(1, new(L10n.Get("NewReminder"), () => Queue(OpenQuickAdd)));
        if (settings.Visible && settings.LockMode != "none")
            items.Add(new(L10n.Get("DesktopUnlock"), () => Queue(() =>
            {
                WidgetSettings.LockMode = "none";
                SaveUiPreferences();
                ApplyWidgetPreferences();
            })));
        items.Add(new(L10n.Get("Settings"), () => Queue(async () => await OpenDesktopSettingsAsync())));
        items.Add(new(L10n.Get("DesktopExit"), () => Queue(async () => await ExitFromTrayAsync())));
        return items.ToArray();

        void Queue(Action action) => DispatcherQueue.TryEnqueue(() => action());
    }

    private async Task ExitFromTrayAsync()
    {
        if (_windowClosed || _exitPending || _syncDisposedForUpdate || _widgetWritePending) return;
        if (_quickWindow is not null) { _quickWindow.ShowAndFocus(); return; }
        _exitPending = true;
        try
        {
            if (_detailDirty || _dialogOpen || _savingDetail || _notesView?.HasPendingChanges == true) ShowMainWindow();
            if (_dialogOpen || _savingDetail || !await ConfirmLeaveDetailAsync() || !await ConfirmLeaveNotesAsync()) return;
            _allowWindowClose = true;
            Close();
        }
        finally { _exitPending = false; }
    }

    private async Task OpenDesktopSettingsAsync()
    {
        ShowMainWindow();
        if (_dialogOpen || !await ConfirmLeaveDetailAsync()) return;
        await ShowSettingsAsync(DesktopSettingsCategory);
    }

    private void SetWidgetVisible(bool visible)
    {
        WidgetSettings.Visible = visible;
        SaveUiPreferences();
        UpdateDesktopWidget();
        if (!visible) return;
        if (!CanShowWidget || !_widgetAttached)
        {
            ShowMainWindow();
            if (CanShowWidget) ShowInfo(L10n.Get("DesktopWidget"), L10n.Get("DesktopAttachFailed"), InfoBarSeverity.Warning);
        }
    }

    private void UpdateDesktopWidget()
    {
        if (!WidgetSettings.Visible || !CanShowWidget)
        {
            _desktopTimer?.Stop();
            _widgetLoads.Invalidate();
            if (_widget is not null)
            {
                _widget.Hide();
                _widget.SetReady(false, false);
            }
            _widgetAttached = false;
            return;
        }

        _desktopTimer?.Start();
        try
        {
            EnsureDesktopWidget();
            ApplyWidgetPreferences();
            _ = RefreshDesktopWidgetAsync();
        }
        catch (Exception error)
        {
            _widgetAttached = false;
            AppLog.Error("Could not start the desktop widget", error);
        }
    }

    private void EnsureDesktopWidget()
    {
        if (_widget is { IsAlive: true }) return;
        CloseDesktopWidget();
        var widget = new DesktopWidgetWindow(Root.FlowDirection, AddWidgetReminderAsync, UpdateWidgetReminderAsync);
        _widget = widget;
        widget.OrderChanged += (selection, ids) =>
        {
            _uiPreferences.WidgetOrders[selection] = ids;
            SaveUiPreferences();
        };
        widget.Closed += DesktopWidget_Closed;
        widget.HideRequested += () => SetWidgetVisible(false);
        widget.ToggleModeRequested += () =>
        {
            WidgetSettings.AlwaysOnTop = !WidgetSettings.AlwaysOnTop;
            SaveUiPreferences();
            ApplyWidgetPreferences();
            if (!_widgetAttached)
            {
                ShowMainWindow();
                ShowInfo(L10n.Get("DesktopWidget"), L10n.Get("DesktopAttachFailed"), InfoBarSeverity.Warning);
            }
        };
        widget.SyncRequested += async () =>
        {
            if (_demo || _sync.IsLocalDemo)
            {
                await RefreshDesktopWidgetAsync();
                return;
            }
            if (!CanShowWidget || !await QueueSyncAsync(automatic: false))
                throw new InvalidOperationException(L10n.Get("SyncServiceUnavailable"));
        };
        widget.SettingsRequested += async () => await OpenDesktopSettingsAsync();
        widget.OpenRequested += async reminder => await OpenWidgetReminderAsync(reminder);
        widget.SelectionChanged += async selection =>
        {
            WidgetSettings.Selection = selection;
            SaveUiPreferences();
            await RefreshDesktopWidgetAsync();
        };
        widget.GeometryChanged += bounds =>
        {
            (WidgetSettings.X, WidgetSettings.Y, WidgetSettings.Width, WidgetSettings.Height) = bounds;
            SaveUiPreferences();
        };
    }

    private void DesktopWidget_Closed(object sender, WindowEventArgs args)
    {
        if (!ReferenceEquals(sender, _widget)) return;
        _widget = null;
        _widgetAttached = false;
        _widgetLoads.Invalidate();
    }

    private void CloseDesktopWidget()
    {
        if (_widget is not { } widget) return;
        _widget = null;
        widget.Closed -= DesktopWidget_Closed;
        if (widget.IsAlive) widget.CloseForTeardown();
    }

    private void ApplyWidgetPreferences()
    {
        try { _widgetAttached = _widget?.Apply(WidgetSettings) == true; }
        catch (Exception error)
        {
            AppLog.Error("Could not apply desktop widget settings", error);
            _widget?.Hide();
            _widgetAttached = false;
        }
    }

    private void DesktopTimer_Tick(object? sender, object args)
    {
        if (_windowClosed || !WidgetSettings.Visible || !CanShowWidget) return;
        if (_widget is not { IsAlive: true })
        {
            UpdateDesktopWidget();
            return;
        }
        try { _widgetAttached = _widget.RefreshPlacement(); }
        catch (Exception error)
        {
            _widgetAttached = false;
            _widget.Hide();
            AppLog.Error("Could not restore the desktop widget placement", error);
        }
        if (_widgetDate != DateTime.Today) _ = RefreshDesktopWidgetAsync();
    }

    private void DisposeDesktopFeatures()
    {
        _desktopTimer?.Stop();
        _tray?.Dispose();
        _widgetLoads.Invalidate();
        CloseDesktopWidget();
    }

    private List<NavEntry> WidgetLists()
    {
        List<NavEntry> items =
        [
            new(L10n.Get("Today"), "", NavKind.Smart, "today"),
            new(L10n.Get("UpcomingNavigationViewItem/Content"), "", NavKind.Smart, "upcoming"),
            new(L10n.Get("AllNavigationViewItem/Content"), "", NavKind.Smart, "all")
        ];
        items.AddRange(OrderedLists().Where(list => !list.IsGroup).Select(list => new NavEntry(list.Title, "", NavKind.List, list.Id)));
        return items;
    }

    private async Task RefreshDesktopWidgetAsync()
    {
        if (!WidgetSettings.Visible || !CanShowWidget || _widget is not { } widget) return;
        if (_widgetWritePending) { _widgetRefreshAfterWrite = true; return; }
        _widgetDate = DateTime.Today;
        var epoch = _accountEpoch;
        var items = WidgetLists();
        var selection = WidgetSettings.Selection;
        var selected = items.FirstOrDefault(entry => entry.Kind == NavKind.List ? "list:" + entry.Key == selection : entry.Key == selection) ?? items[0];
        widget.SetLists(items, selection);
        var view = selected.Kind == NavKind.List ? "list:" + selected.Key : selected.Key;
        widget.BeginLoad(view);
        widget.SetReady(true, items.Any(entry => entry.Kind == NavKind.List));

        try
        {
            await _widgetLoads.RunAsync(async () =>
            {
                if (_demo)
                {
                    return _demoRows.Where(row => !row.Completed && !row.Deleted && (selected.Kind == NavKind.List
                        ? row.ListId == selected.Key
                        : selected.Key == "all" || DateTimeOffset.TryParse(row.DueDate, out var due)
                          && (selected.Key == "upcoming" || due.LocalDateTime.Date <= DateTime.Today))).Reverse().ToList();
                }

                var query = new Dictionary<string, object>
                {
                    [selected.Kind == NavKind.List ? "list_id" : "scope"] = selected.Key,
                    ["sort"] = "widget"
                };
                return await _sync.CallAsync<List<ReminderItem>>("reminders", query);
            }, rows =>
            {
                if (ReferenceEquals(_widget, widget) && epoch == _accountEpoch && CanShowWidget)
                {
                    _widgetAccountEpoch = epoch;
                    widget.SetRows(rows.Where(row => !row.ContextOnly && !row.Completed && !row.Deleted).ToList(),
                        _uiPreferences.WidgetOrders.GetValueOrDefault(view));
                }
            });
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_widget, widget) && epoch == _accountEpoch && CanShowWidget)
                widget.ShowError("CouldntLoadReminders", error);
        }
    }

    private async Task AddWidgetReminderAsync(string title)
    {
        var selection = WidgetSettings.Selection;
        var lists = OrderedLists().Where(list => !list.IsGroup).ToList();
        var selectedList = selection.StartsWith("list:", StringComparison.Ordinal)
            ? lists.FirstOrDefault(list => list.Id == selection[5..]) : null;
        var preferred = _settings.Text("default_list_id", "");
        var list = selectedList ?? lists.FirstOrDefault(list => list.Id == preferred) ?? lists.FirstOrDefault()
            ?? throw new InvalidOperationException(L10n.Get("DesktopNoLists"));
        var allDay = selectedList is null && selection != "all";
        var due = FormatDueDate(allDay ? DateTimeOffset.Now : null, allDay, default);
        await WriteFromWidgetAsync(async () =>
        {
            if (_demo)
                _demoRows.Add(new ReminderItem { Id = Guid.NewGuid().ToString(), Title = title, ListId = list.Id, DueDate = due, AllDay = allDay });
            else await _sync.CallAsync("create_reminder", new { title, list_id = list.Id, due_date = due, all_day = allDay });
        });
    }

    private async Task UpdateWidgetReminderAsync(ReminderItem reminder, Dictionary<string, object?> patch)
    {
        if (_widgetAccountEpoch != _accountEpoch) throw new InvalidOperationException(L10n.Get("DesktopWidgetBusy"));
        if (reminder.Id == _selected?.Id && (_detailDirty || _savingDetail))
            throw new InvalidOperationException(L10n.Get("DesktopUnsavedReminder"));
        patch["id"] = reminder.Id;
        await WriteFromWidgetAsync(async () =>
        {
            if (!_demo)
            {
                await _sync.CallAsync("update_reminder", patch);
                if (patch.ContainsKey("completed") && _uiPreferences.CompletionAnimation && _widget is { } widget)
                {
                    try { await widget.AnimateCompletionAsync(reminder.Id); }
                    catch (Exception error) { AppLog.Error("Could not animate the completed reminder", error); }
                }
                return;
            }
            var item = _demoRows.FirstOrDefault(row => row.Id == reminder.Id && !row.Deleted)
                ?? throw new InvalidOperationException(L10n.Get("NoRemindersHere"));
            if (patch.TryGetValue("completed", out var complete)) CompleteDemoFamily(item, (bool)complete!);
            if (patch.TryGetValue("title", out var title)) item.Title = (string)title!;
            if (patch.TryGetValue("description", out var notes)) item.Description = (string)notes!;
            if (patch.TryGetValue("due_date", out var due)) item.DueDate = (string?)due;
            if (patch.TryGetValue("all_day", out var allDay)) item.AllDay = (bool)allDay!;
            if (patch.TryGetValue("priority", out var priority)) item.Priority = (long)priority!;
        });
    }

    private async Task WriteFromWidgetAsync(Func<Task> write)
    {
        if (!CanShowWidget || _widgetWritePending)
            throw new InvalidOperationException(L10n.Get("DesktopWidgetBusy"));

        _widgetWritePending = true;
        _widgetLoads.Invalidate();
        var epoch = _accountEpoch;
        try
        {
            await write();
            _widgetRefreshAfterWrite = true;
            if (epoch == _accountEpoch && CanShowWidget)
            {
                try { await RefreshAllAsync(); }
                catch (Exception error)
                {
                    AppLog.Error("Widget reminder saved, but refresh failed", error);
                    _widget?.ShowError("ReminderSavedRefreshFailed", error);
                }
            }
        }
        finally
        {
            _widgetWritePending = false;
            if (_widgetRefreshAfterWrite)
            {
                _widgetRefreshAfterWrite = false;
                await RefreshDesktopWidgetAsync();
            }
        }
    }

    private async Task OpenWidgetReminderAsync(ReminderItem reminder)
    {
        ShowMainWindow();
        if (!CanShowWidget || _dialogOpen || !await ConfirmLeaveDetailAsync()) return;
        var list = _lists.FirstOrDefault(candidate => candidate.Id == reminder.ListId);
        if (list is null) return;
        SetBulkEditing(false);
        _searchTimer.Stop();
        SearchBox.Text = "";
        await SelectViewAsync(new NavEntry(list.Title, "", NavKind.List, list.Id));
        if (_view.Kind != NavKind.List || _view.Key != list.Id) return;
        if (!_reminders.Any(row => row.Id == reminder.Id)) await LoadRemindersAsync();
        var found = _reminders.FirstOrDefault(row => row.Id == reminder.Id);
        if (found is null) return;
        RevealWidgetReminder(found);
    }

    private void RevealWidgetReminder(ReminderItem reminder)
    {
        var parent = reminder.ParentId;
        var visited = new HashSet<string>();
        while (parent is not null && visited.Add(parent))
        {
            _collapsedSubtasks.Remove(parent);
            parent = _reminders.FirstOrDefault(row => row.Id == parent)?.ParentId;
        }

        RebuildReminderSections(force: true);
        _regrouping = true;
        try { ReminderList.SelectedItem = reminder; }
        finally { _regrouping = false; }
        ShowDetail(reminder);
        ReminderList.ScrollIntoView(reminder);
    }

    private static class DesktopForeground
    {
        public static void Activate(nint window) => SetForegroundWindow(window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(nint window);
    }

    private DesktopIntegration? _desktop;
    private QuickAddWindow? _quickWindow;
    private int AllDayMinutes => _settings.Property("all_day_minutes").ValueKind == System.Text.Json.JsonValueKind.Number
        ? (int)Math.Clamp(_settings.Number("all_day_minutes"), 0, 1439) : 540;

    private QuickAddShortcut SavedShortcut => QuickAddShortcut.FromSetting(_settings.Text("quick_add_shortcut"));

    private DesktopIntegration GetDesktop() => _desktop ??= new DesktopIntegration(
        WinRT.Interop.WindowNative.GetWindowHandle(this), OpenQuickAdd);

    private void ConfigureDesktop()
    {
        if (_demo || _sync.IsLocalDemo || _windowClosed || AuthGate.Visibility != Visibility.Collapsed) return;
        try
        {
            var quick = _settings.Flag("quick_add");
            if (quick || _desktop is not null)
            {
                var desktop = GetDesktop();
                var registered = desktop.Shortcut.Apply(quick ? SavedShortcut : null);
                if (!registered)
                    ShowInfo(L10n.Get("QuickAddOption"), L10n.Format("ShortcutUnavailable", SavedShortcut), InfoBarSeverity.Warning);
            }
        }
        catch (Exception error)
        {
            AppLog.Error("Desktop integration failed", error);
            ShowInfo(L10n.Get("DesktopSettings"), L10n.Get("ShellUnavailable"), InfoBarSeverity.Warning);
        }
    }

    private int _badgeCount;
    private bool _widgetEnabled;
    private long _desktopGeneration;

    private void SetOverdueBadge(int count)
    {
        if (count == _badgeCount) return;
        try
        {
            TaskbarBadge.Set(WinRT.Interop.WindowNative.GetWindowHandle(this), count);
            _badgeCount = count;
        }
        catch (Exception error) { AppLog.Error("Taskbar badge unavailable", error); }
    }

    private async Task RefreshDesktopAsync()
    {
        if (!_sync.IsRunning || _demo || _sync.IsLocalDemo || _accountBusy || _windowClosed || AuthGate.Visibility != Visibility.Collapsed) return;
        var generation = ++_desktopGeneration;
        var count = _settings.Flag("overdue_badge") ? (await _sync.CallAsync("overdue_count")).Number("count") : 0;
        if (generation != _desktopGeneration) return;
        SetOverdueBadge((int)Math.Min(count, 100));
        var widget = _settings.Flag("widget");
        if (widget || _widgetEnabled) await TodayWidget.RefreshAsync();
        _widgetEnabled = widget;
    }

    private void ResetDesktop()
    {
        _desktopGeneration++;
        _desktop?.Dispose();
        _desktop = null;
        _quickWindow?.Close();
        _actions.Clear();
        SetUndo(null);
        SetOverdueBadge(0);
    }
}
