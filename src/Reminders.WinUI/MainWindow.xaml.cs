using Reminders.Core;
using Microsoft.UI.Windowing;
using Microsoft.Windows.AppNotifications;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Reminders.Windows.Services;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace Reminders.Windows;

public sealed partial class MainWindow : Window
{
    private SyncClient _sync = new();
    private readonly ObservableCollection<ReminderItem> _reminders = [];
    private readonly LatestRequest _reminderLoads = new();
    private readonly LatestRequest _navigationLoads = new();
    private long _accountEpoch;
    private readonly Microsoft.UI.Xaml.Data.CollectionViewSource _sectionView = new() { IsSourceGrouped = true };
    private string _sectionSignature = "";
    private string? _reminderListContext;
    private EventHandler<object>? _restoreReminderScrollHandler;
    private bool _regrouping;
    private DateTime _reminderDate = DateTime.Today;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _notificationTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _paneHoverOpenTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly DispatcherTimer _paneHoverCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };
    private List<ReminderList> _lists = [];
    private List<string> _tags = [];
    private JsonElement _settings;
    private UiPreferenceData _uiPreferences = UiPreferences.Load();
    private bool _restoringNavigation;
    private bool _dialogOpen;
    private readonly HashSet<string> _completing = [];
    private readonly List<ReminderItem> _demoRows = [];
    private readonly Dictionary<string, (string? Due, bool AllDay)> _demoNotified = new();
    private readonly Dictionary<string, List<string>> _demoReminderOrder = [];
    private readonly HashSet<string> _collapsedSubtasks = [];
    private ReminderItem? _selected;
    private NavEntry _view = new(L10n.Get("Today"), "", NavKind.Smart, "today");
    private string _sort = "manual";
    private bool _verificationBusy;
    private bool _loadingDetail;
    private bool _detailDirty;
    private string? _detailBaseline;
    private bool _demo;
    private DateTimeOffset _lastSyncRequest = DateTimeOffset.MinValue;
    private bool _showingSyncNetworkError;
    private string _idleSyncStatus = L10n.Get("SidebarReadyToSync");
    private (string Message, double? Fraction)? _syncProgress;
    private Action? _settingsSyncProgressChanged;
    private Action<JsonElement>? _settingsSyncStatusChanged;
    private bool _bootStarted;
    private bool _notificationsRegistered;
    private bool _checkingNotifications;
    private DateTimeOffset _nextRegistrationAttempt;
    private bool _panePinnedOpen;
    private bool _compactNavigation;
    private bool _hoverExpanded;
    private bool? _temporaryPaneTarget;
    private bool _initializingPane = true;
    private readonly AppUpdater _updater = new();
    private readonly CancellationTokenSource _updateLifetime = new();
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private AppUpdate? _availableUpdate;
    private bool _updateBusy;
    private bool _syncDisposedForUpdate;
    private bool _accountBusy;
    private readonly int _fixedNavigationCount;

    public MainWindow()
    {
        InitializeComponent();
        _fixedNavigationCount = Navigation.MenuItems.Count;
        CalendarNavigation.Content = L10n.Get("CalendarView");
        InitializeICloudRegionChoices();
        WindowsNotes.Content = L10n.Get("NotesTitle");
        AutomationProperties.SetName(WindowsSyncItem, L10n.Get("SyncNow"));
        UpdateSidebarSync();
        AutomationProperties.SetName(SignInBack, L10n.Get("Back"));
        ToolTipService.SetToolTip(SignInBack, L10n.Get("Back"));
        GateError.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) =>
            GateError.Visibility = GateError.IsOpen ? Visibility.Visible : Visibility.Collapsed);
        var language = Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride;
        if (string.IsNullOrEmpty(language)) language = Microsoft.Windows.Globalization.ApplicationLanguages.Languages.FirstOrDefault();
        if (!string.IsNullOrEmpty(language))
        {
            Root.Language = language;
            Root.FlowDirection = CultureInfo.GetCultureInfo(language).TextInfo.IsRightToLeft
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        Title = L10n.Get("AppTitle");
        DetailDateTime.SizeChanged += EditorPair_SizeChanged;
        DetailRecurrence.SizeChanged += EditorPair_SizeChanged;
        DetailOptions.SizeChanged += EditorPair_SizeChanged;
        _windowsReminderTemplate = ReminderList.ItemTemplate;
        _windowsReminderRowStyle = ReminderList.ItemContainerStyle;
        Root.ActualThemeChanged += (_, _) => { if (IsAppleStyle) { ApplyAppleColors(); RebuildAppleNavigation(); } };
        var settingsAccelerator = new KeyboardAccelerator { Key = (global::Windows.System.VirtualKey)188, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        settingsAccelerator.Invoked += SettingsAccelerator_Invoked;
        Root.KeyboardAccelerators.Add(settingsAccelerator);
        Navigation.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Navigation_PointerMoved), true);
        Navigation.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(Navigation_PointerExited), true);
        Navigation.Loaded += Navigation_Loaded;
        foreach (var item in Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>()) AttachPaneHover(item);
        ReminderList.ItemsSource = _reminders;
        PopulatePriorityChoices(DetailPriority);
        _searchTimer.Tick += async (_, _) => { _searchTimer.Stop(); await LoadRemindersAsync(); };
        _statusTimer.Tick += async (_, _) =>
        {
            foreach (var reminder in _reminders) reminder.RefreshTimeMetadata();
            if (!IsNotes && _completing.Count == 0)
            {
                if (_reminderDate != DateTime.Today)
                {
                    InvalidateNoteIndex();
                    if (IsCalendar) _ = LoadPlannerAsync(overview: false);
                    if (OverviewMonth.Child is CalendarView month && _reminderDate.Month != DateTime.Today.Month)
                        month.SetDisplayDate(DateTimeOffset.Now.AddDays(1 - DateTime.Today.Day));
                    UpdateViewSubtitle();
                    await LoadRemindersAsync();
                    await RefreshDesktopWidgetAsync();
                }
                else if (!IsCalendar) RebuildReminderSections();
            }
            await RefreshStatusAsync();
        };
        _notificationTimer.Tick += async (_, _) => await CheckNotificationsAsync();
        _syncTimer.Tick += async (_, _) => await BackgroundSyncAsync();
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(false);
        _paneHoverOpenTimer.Tick += (_, _) => OpenPaneForHover();
        _paneHoverCloseTimer.Tick += (_, _) => CloseHoverPane();
        AttachSyncEvents();
        SetWindowSize();
        InitializeWindowChrome();
        SetPanePinned(UiPreferences.LoadNavigationPaneOpen(), persist: false);
        ApplyInterfaceStyle();
        _initializingPane = false;
        AuthGate.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDesktopWidget());
        SetupGuide.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDesktopWidget());
        WelcomeScreen.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDesktopWidget());
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        TryRegisterNotifications();
        InitializeTools();
    }

    private void SetWindowSize()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        var appWindow = AppWindow.GetFromWindowId(id);
        appWindow.Resize(new SizeInt32(1280, 800));
        appWindow.Closing += AppWindow_Closing;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-v2.ico");
        if (File.Exists(icon)) appWindow.SetIcon(icon);
    }

    private async void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (_syncDisposedForUpdate) return;
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        if (_bootStarted)
        {
            if (SetupGuide.Visibility == Visibility.Visible || WelcomeScreen.Visibility == Visibility.Visible) return;
            if (_accountLoads == 0)
            {
                await ShowWhatsNewAsync();
                TryShowFirstAppTour();
            }
            if (AuthGate.Visibility == Visibility.Collapsed && DateTimeOffset.UtcNow - _lastSyncRequest >= TimeSpan.FromSeconds(30))
                await RequestSyncAsync(automatic: true);
            return;
        }
        await InitializeSessionAsync();
    }

    private async Task InitializeSessionAsync()
    {
        if (_bootStarted) return;
        _bootStarted = true;
#if DEBUG
        if (Environment.GetCommandLineArgs().Contains("--preview-quick-add", StringComparer.OrdinalIgnoreCase))
        {
            LoadDemo();
            ApplyTheme(Environment.GetCommandLineArgs().Contains("--preview-light", StringComparer.OrdinalIgnoreCase) ? "light" : "dark");
            AppInfoBar.IsOpen = false;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, OpenQuickAdd);
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--preview-welcome", StringComparer.OrdinalIgnoreCase))
        {
            ApplyTheme(Environment.GetCommandLineArgs().Contains("--preview-light", StringComparer.OrdinalIgnoreCase) ? "light" : "dark");
            ShowWelcome();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--preview-tour", StringComparer.OrdinalIgnoreCase))
        {
            LoadDemo();
            _uiPreferences.InterfaceStyle = "apple";
            ApplyInterfaceStyle();
            ApplyTheme(Environment.GetCommandLineArgs().Contains("--preview-light", StringComparer.OrdinalIgnoreCase) ? "light" : "dark");
            AppInfoBar.IsOpen = false;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ShowAppTour);
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--preview-editor", StringComparer.OrdinalIgnoreCase))
        {
            LoadDemo();
            ApplyTheme(Environment.GetCommandLineArgs().Contains("--preview-light", StringComparer.OrdinalIgnoreCase) ? "light" : "dark");
            AppInfoBar.IsOpen = false;
            var sample = _reminders.FirstOrDefault(row => !row.AllDay);
            if (sample is not null) { ReminderList.SelectedItem = sample; ShowDetail(sample); }
            if (Environment.GetCommandLineArgs().Contains("--preview-list-min", StringComparer.OrdinalIgnoreCase))
                _uiPreferences.DetailPaneFraction = 1;
            if (Environment.GetCommandLineArgs().Contains("--preview-details-min", StringComparer.OrdinalIgnoreCase))
                _uiPreferences.DetailPaneFraction = 0;
            UpdatePaneLayout();
            if (Environment.GetCommandLineArgs().Contains("--preview-new-reminder", StringComparer.OrdinalIgnoreCase))
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () => await ShowNewReminderAsync());
            if (Environment.GetCommandLineArgs().Contains("--preview-banner", StringComparer.OrdinalIgnoreCase))
                ShowSyncProgress(L10n.Get("SyncProgressSaving"), .45);
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--preview-settings", StringComparer.OrdinalIgnoreCase))
        {
            LoadDemo();
            if (IsSyncRecoveryPreview) Title = L10n.Get("RecoveryPreviewWindowTitle");
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () => await ShowSettingsAsync(IsSyncRecoveryPreview ? 1 : 0));
            return;
        }
        if (AppleSignInPreview.Enabled)
        {
            ShowLogin();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => BrowserSignIn_Click(this, new RoutedEventArgs()));
            return;
        }
        // Offline UI verification of the failure/recovery flow, using an
        // isolated REMINDERS_DATA_DIR. Never compiled into release builds.
        if (Environment.GetCommandLineArgs().Contains("--preview-sign-in-error", StringComparer.OrdinalIgnoreCase))
        {
            ShowLogin();
            ShowSignInError(new SyncException("NETWORK", "Apple accepted the verification code, but iCloud account sign-in failed (HTTP 500).", "HTTP 500: preview").WithPresentation("ErrorVerificationAccepted", " (HTTP 500)"), SignInStage.Verification);
            return;
        }
#endif
        if (Environment.GetCommandLineArgs().Contains("--demo", StringComparer.OrdinalIgnoreCase) || Environment.GetEnvironmentVariable("REMINDERS_DEMO") == "1")
        {
            LoadDemo();
            return;
        }
        PrepareWhatsNew();
        if (_uiPreferences.ShouldShowWelcome) { ShowWelcome(); return; }
        if (!_uiPreferences.ICloudSetupCompleted) { ShowSetupGuide(firstRun: true); return; }
        await StartAccountAsync();
    }

    private async Task StartAccountAsync()
    {
        await BootAsync();
        await ShowWhatsNewAsync();
        if (_windowClosed) return;
        TryShowFirstAppTour();
        _updateTimer.Start();
        await CheckForUpdatesAsync(false);
    }

    private async Task BootAsync()
    {
        if (_accountBusy) return;
        _accountLoads++;
        SetGateState(L10n.Get("SyncServiceStarting"));
        try
        {
            if (!_sync.IsRunning) await _sync.StartAsync();
            SetGateState(L10n.Get("CheckingYourAccount"));
            var status = await _sync.CallAsync("auth_status", new { });
            if (_accountBusy) return;
            if (status.Text("apple_id") is { Length: > 0 } && ICloudRegion.Find(status.Text("icloud_region")) is { } region)
                SignInRegionPicker.SelectedIndex = region == ICloudRegion.MainlandChina ? 1 : 0;
            _settings = await _sync.CallAsync("settings", new { });
            if (_accountBusy) return;
            ApplyTheme(_settings.Text("theme", "system"));
            if (status.Flag("needs_2fa") && !status.Flag("authenticated"))
            {
                // Apple has a code outstanding. Asking for the password again is
                // both wrong and destructive: signing in afresh makes Apple mint
                // a new code and retire the one already sent.
                await ShowCodeEntryAsync(status.Property("two_factor"));
                return;
            }
            if (status.Flag("authenticated") || status.Flag("has_cache"))
            {
                AuthGate.Visibility = Visibility.Collapsed;
                await RefreshAllAsync();
                if (_accountBusy || AuthGate.Visibility != Visibility.Collapsed) return;
                _notificationTimer.Interval = TimeSpan.FromSeconds(30);
                ConfigureDesktop();
                _statusTimer.Start(); _notificationTimer.Start(); _syncTimer.Start();
                await DrainActionsAsync();
                await CheckNotificationsAsync();
                if (status.Flag("authenticated")) await RequestSyncAsync(automatic: true);
                if (!status.Flag("authenticated") && !status.Flag("restoring")) ShowInfo(L10n.Get("SignInToResumeSyncing"), L10n.Get("CachedRemindersAvailable"), InfoBarSeverity.Warning);
                OfferFirstAppTour(status.Flag("authenticated"));
                return;
            }
            if (status.Flag("restoring")) { SetGateState(L10n.Get("SigningYouBackIn")); return; }
            ShowLogin();
        }
        catch (Exception error)
        {
            SetGateState(L10n.Get("SyncServiceUnavailable"), false);
            GateError.Message = L10n.Error(error); GateError.IsOpen = true;
        }
        finally
        {
            _accountLoads--;
            TryShowFirstAppTour();
        }
    }

    private void SetGateState(string status, bool progress = true)
    {
        EndAppTour(remember: false);
        AuthGate.Visibility = Visibility.Visible; GateHeading.Text = L10n.Get("AppTitle");
        GateStatus.Text = status; GateStatus.Visibility = Visibility.Visible;
        GateProgress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        LoginFields.Visibility = Visibility.Collapsed; CodeFields.Visibility = Visibility.Collapsed; GateError.IsOpen = false;
        SignInBack.Visibility = Visibility.Collapsed;
        SetupHelpLink.IsEnabled = !progress;
    }
    private void ShowLogin(string? status = null)
    {
        EndAppTour(remember: false);
        AuthGate.Visibility = Visibility.Visible; GateProgress.Visibility = Visibility.Collapsed;
        GateHeading.Text = L10n.Get("SignInToICloud");
        GateStatus.Text = status ?? "";
        GateStatus.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        LoginFields.Visibility = Visibility.Visible; CodeFields.Visibility = Visibility.Collapsed;
        SetupHelpLink.IsEnabled = true;
        ShowSignInMethods(useText: !string.IsNullOrWhiteSpace(AppleIdBox.Text));
    }

    private void ShowSignInMethods(bool useText)
    {
        SignInMethods.Visibility = useText ? Visibility.Collapsed : Visibility.Visible;
        Credentials.Visibility = SignInBack.Visibility = useText ? Visibility.Visible : Visibility.Collapsed;
        if (useText) AppleIdBox.Focus(FocusState.Programmatic);
        else AppleDeviceSignIn.Focus(FocusState.Programmatic);
    }

    private void TextSignIn_Click(object sender, RoutedEventArgs e) => ShowSignInMethods(useText: true);

    private void SignInBack_Click(object sender, RoutedEventArgs e)
    {
        PasswordBox.Password = "";
        GateError.IsOpen = false;
        ShowSignInMethods(useText: false);
    }

    private void SignInField_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Enter || e.KeyStatus.WasKeyDown || _verificationBusy) return;
        e.Handled = true;
        if (ReferenceEquals(sender, AppleIdBox)) PasswordBox.Focus(FocusState.Keyboard);
        else if (ReferenceEquals(sender, PasswordBox)) SignIn_Click(sender, e);
        else if (ReferenceEquals(sender, CodeBox)) Verify_Click(sender, e);
    }

    private async Task RefreshAllAsync()
    {
        WindowsNotes.Visibility = _sync.IsLocalDemo ? Visibility.Collapsed : Visibility.Visible;
        _overviewLoaded = false;
        await LoadNavigationAsync();
        await LoadRemindersAsync();
        await RefreshStatusAsync();
        await RefreshDesktopWidgetAsync();
    }

    private async Task LoadNavigationAsync()
    {
        if (_demo) { _navigationLoads.Invalidate(); return; }
        await _navigationLoads.RunAsync(async () =>
        {
            var listsTask = _sync.CallAsync<List<ReminderList>>("lists", new { });
            var tagsTask = _sync.CallAsync<List<ReminderTag>>("tags", new { });
            var countsTask = _sync.CallAsync("smart_counts", new { });
            await Task.WhenAll(listsTask, tagsTask, countsTask);
            return (Lists: listsTask.Result, Tags: tagsTask.Result, Counts: countsTask.Result);
        }, data =>
        {
            if (_windowClosed || _accountBusy || AuthGate.Visibility != Visibility.Collapsed) return;
            _lists = data.Lists;
            SetBadge("smart:today", data.Counts.Number("today"));
            foreach (var scope in new[] { "today", "upcoming", "all", "completed", "deleted" })
                _appleSmartCounts[scope] = data.Counts.Number(scope);
            _tags = data.Tags.Select(tag => tag.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).Order().ToList();
            RebuildListNavigation();
        });
    }

    private NavigationViewItem CreateNavigationItem(string label, string glyph, string tag)
    {
        var item = new NavigationViewItem
        {
            Content = label, Tag = tag, Icon = new FontIcon { Glyph = glyph }
        };
        AttachPaneHover(item);
        return item;
    }

    private void AttachPaneHover(NavigationViewItem item)
    {
        item.PointerEntered += NavigationPaneItem_PointerEntered;
        item.PointerExited += NavigationPaneItem_PointerExited;
    }

    private void NavigationPaneItem_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _paneHoverCloseTimer.Stop();
        if (!IsAppleStyle && !_panePinnedOpen && !_hoverExpanded && !Navigation.IsPaneOpen && !_paneHoverOpenTimer.IsEnabled)
            _paneHoverOpenTimer.Start();
    }

    private void NavigationPaneItem_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _paneHoverOpenTimer.Stop();
        if (_hoverExpanded && !_paneHoverCloseTimer.IsEnabled) _paneHoverCloseTimer.Start();
    }
    private void SetBadge(string tag, long count)
    {
        var item = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(candidate => candidate.Tag?.ToString() == tag);
        if (item is not null) item.InfoBadge = count > 0 ? new InfoBadge { Value = (int)Math.Min(count, 99) } : null;
    }

    private async Task LoadRemindersAsync()
    {
        if (IsNotes)
        {
            if (_demo) UpdateDemoAppleCounts();
            return;
        }
        UpdateCompletedControls();
        if (_demo) { _reminderLoads.Invalidate(); LoadDemoRows(); return; }
        try
        {
            var query = new Dictionary<string, object?> { ["include_completed"] = ShowCompleted.IsOn, ["include_parents"] = true, ["search"] = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim(), ["sort"] = _sort };
            query[_view.Kind switch { NavKind.List => "list_id", NavKind.Tag => "tag", _ => "scope" }] = _view.Key;
            // Calendar covers every scheduled list regardless of the previous list's search and sort.
            object request = IsCalendar ? new { scope = "calendar", limit = 10000 } : query;
            await _reminderLoads.RunAsync(() => _sync.CallAsync<List<ReminderItem>>("reminders", request), rows =>
            {
                if (_windowClosed || _accountBusy || AuthGate.Visibility != Visibility.Collapsed || _completing.Count > 0) return;
                SetReminderRows(rows);
            });
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntLoadReminders"), L10n.Error(error), InfoBarSeverity.Error); }
    }
    private void UpdateRows()
    {
        ReminderList.CanReorderItems = !_bulkEditing && _view.Kind == NavKind.List && _sort == "manual"
            && string.IsNullOrWhiteSpace(SearchBox.Text) && !ShowCompleted.IsOn;
        RebuildReminderSections(force: true);
        EmptyState.Visibility = ReminderList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        var archived = _view.Kind == NavKind.Smart && _view.Key is "completed" or "deleted";
        var canAdd = _view.Kind == NavKind.List || (_view.Kind == NavKind.Smart && _view.Key is "today" or "all");
        EmptyStateIcon.Glyph = searching ? "\uE721" : archived ? (_view.Key == "completed" ? "\uE73E" : "\uE74D") : "\uE90C";
        EmptyStateAction.Content = L10n.Get(searching ? "ClearSearch" : "AddReminder");
        EmptyStateAction.Visibility = searching || (canAdd && !_bulkEditing) ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateTitle.Text = searching ? L10n.Get("NoMatchingReminders") : L10n.Get("NoRemindersHere");
        EmptyStateMessage.Text = searching ? L10n.Get("SearchEmptyDescription")
            : archived
                ? L10n.Get(_view.Key == "completed" ? "RemindersAppearWhenCompleted" : "RemindersAppearWhenDeleted")
                : L10n.Get("ReminderListEmptyDescription");
        var count = _reminders.Count(row => !row.ContextOnly);
        var matching = _reminders.Any(row => row.ContextOnly);
        var countKey = matching
            ? (count == 1 ? "MatchingReminderCountOne" : "MatchingReminderCountMany")
            : (count == 1 ? "ReminderCountOne" : "ReminderCountMany");
        RowCount.Text = L10n.Format(countKey, count);
    }

    private async void EmptyStateAction_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            await ShowNewReminderAsync();
            return;
        }
        _searchTimer.Stop();
        SearchBox.Text = "";
        RevealSearch();
        await LoadRemindersAsync();
    }

    private void SetReminderRows(IEnumerable<ReminderItem> rows)
    {
        if (_demo)
        {
            var children = _demoRows.Where(row => row.ParentId != null && !row.Deleted).ToLookup(row => row.ParentId);
            foreach (var row in _demoRows)
            {
                row.ChildTotal = children[row.Id].Count();
                row.ChildDone = children[row.Id].Count(child => child.Completed);
            }
        }
        var selectedId = _selected?.Id;
        var preserveEditor = _detailDirty && _selected is not null;
        _regrouping = true;
        try { _reminders.Clear(); foreach (var row in rows) _reminders.Add(row); }
        finally { _regrouping = false; }
        _reminderDate = DateTime.Today;
        if (IsCalendar)
        {
            RefreshCalendar();
            if (selectedId is not null && !preserveEditor) ShowDetail(_reminders.FirstOrDefault(row => row.Id == selectedId));
            return;
        }
        if (!string.IsNullOrWhiteSpace(SearchBox.Text) || _view.Kind == NavKind.Tag)
        {
            var byId = _reminders.ToDictionary(row => row.Id);
            foreach (var match in _reminders.Where(row => !row.ContextOnly))
            {
                var seen = new HashSet<string>();
                for (var parentId = match.ParentId; parentId is not null && seen.Add(parentId);)
                {
                    _collapsedSubtasks.Remove(parentId);
                    parentId = byId.GetValueOrDefault(parentId)?.ParentId;
                }
            }
        }
        UpdateRows();
        if (_demo) _overviewLoaded = false;
        if (_selected is null && DetailsHost.Visibility == Visibility.Visible && !_bulkEditing) ShowOverview();
        if (selectedId is not null)
        {
            var selected = _reminders.FirstOrDefault(row => row.Id == selectedId);
            _regrouping = true;
            try { ReminderList.SelectedItem = selected; }
            finally { _regrouping = false; }
            if (!preserveEditor) ShowDetail(selected);
        }
    }
    private void RebuildReminderSections(bool force = false)
    {
        var families = ReminderHierarchy.Build(_bulkEditing
            ? _reminders.Where(row => !row.Deleted && !row.Completed) : _reminders, _collapsedSubtasks);
        List<ReminderItem> Visible(ReminderFamily<ReminderItem> family) => family.Rows.Where(row => !row.Hidden).Select(row =>
        {
            row.Item.ConfigureHierarchy(row.Depth, row.HasChildren, !_collapsedSubtasks.Contains(row.Item.Id), _bulkEditing);
            return row.Item;
        }).ToList();
        string signature;
        List<ReminderSection>? sections = null;
        if (_view.Kind != NavKind.Smart || _view.Key is not ("today" or "upcoming"))
        {
            signature = ReminderHierarchy.FlatSignature(families);
            if (!force && signature == _sectionSignature) return;
        }
        else
        {
            var groups = ReminderGrouping.Group(families, _view.Key, _sort, DateTimeOffset.Now);
            signature = JsonSerializer.Serialize(groups.Select(group => new { group.Section, Ids = group.Items.SelectMany(family => family.Rows).Select(row => new { row.Item.Id, row.Hidden, row.Depth }) }));
            if (!force && signature == _sectionSignature) return;
            sections = groups.Select(group => new ReminderSection(group.Section, group.Items.SelectMany(Visible))).ToList();
        }
        // The grouped view drops selection as soon as its source changes. Reapply
        // only IDs still visible after a sync, search, sort or subtask collapse.
        var checkedIds = _bulkEditing ? ReminderList.SelectedItems.OfType<ReminderItem>().Select(row => row.Id).ToHashSet() : null;
        _regrouping = true;
        try
        {
            if (sections is not null) _sectionView.Source = sections;
            SetReminderListItemsSource(sections is null ? families.SelectMany(Visible).ToList() : _sectionView.View);
            var visible = ReminderList.Items.OfType<ReminderItem>();
            if (checkedIds is null)
                ReminderList.SelectedItem = visible.FirstOrDefault(row => row.Id == _selected?.Id);
            else
            {
                ReminderList.SelectedItems.Clear();
                foreach (var row in visible.Where(row => checkedIds.Contains(row.Id))) ReminderList.SelectedItems.Add(row);
                UpdateBulkEditor();
            }
            _sectionSignature = signature;
        }
        finally { _regrouping = false; }
    }
    private void SetReminderListItemsSource(object itemsSource)
    {
        var scrollViewer = FindReminderScrollViewer();
        var context = JsonSerializer.Serialize(new
        {
            _view.Kind,
            _view.Key,
            Search = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim(),
            _sort,
            IncludeCompleted = ShowCompleted.IsOn,
            Date = _reminderDate
        });
        var verticalOffset = context == _reminderListContext ? scrollViewer?.VerticalOffset ?? 0 : 0;
        if (_restoreReminderScrollHandler is not null)
            ReminderList.LayoutUpdated -= _restoreReminderScrollHandler;
        ReminderList.ItemsSource = itemsSource;
        _reminderListContext = context;
        if (scrollViewer is null) return;
        EventHandler<object> restoreScroll = null!;
        restoreScroll = (_, _) =>
        {
            ReminderList.LayoutUpdated -= restoreScroll;
            if (ReferenceEquals(_restoreReminderScrollHandler, restoreScroll))
                _restoreReminderScrollHandler = null;
            scrollViewer.ChangeView(null, verticalOffset, null, true);
        };
        _restoreReminderScrollHandler = restoreScroll;
        ReminderList.LayoutUpdated += restoreScroll;
    }
    private ScrollViewer? FindReminderScrollViewer()
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(ReminderList);
        while (pending.TryPop(out var source))
        {
            if (source is ScrollViewer scrollViewer) return scrollViewer;
            for (var child = 0; child < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(source); child++)
                pending.Push(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(source, child));
        }
        return null;
    }
    private async Task RefreshStatusAsync()
    {
        if (_demo) return;
        var accountEpoch = _accountEpoch;
        try
        {
            await RefreshDesktopAsync();
            var status = await _sync.CallAsync("sync_status", new { });
            if (_windowClosed || accountEpoch != _accountEpoch || _accountBusy || AuthGate.Visibility != Visibility.Collapsed) return;
            _settingsSyncStatusChanged?.Invoke(status);
            var conflicts = status.Number("conflicts"); ConflictItem.Visibility = conflicts > 0 ? Visibility.Visible : Visibility.Collapsed; ConflictItem.Content = conflicts == 1 ? L10n.Get("SyncConflictCountOne") : L10n.Format("SyncConflictCountMany", conflicts);
            AppleConflicts.Visibility = ConflictItem.Visibility;
            AppleConflicts.Content = ConflictItem.Content;
            var lastSync = DateTimeOffset.TryParse(status.Text("last_sync"), out var synced)
                ? L10n.Format("SidebarLastSynced", synced.LocalDateTime) : L10n.Get("SidebarNeverSynced");
            var pendingCount = status.Number("pending_pushes");
            _idleSyncStatus = _sync.IsLocalDemo ? L10n.Get("SidebarLocalAccount")
                : pendingCount > 0 ? L10n.Format("SidebarPendingSync", lastSync, pendingCount) : lastSync;
            UpdateSidebarSync();
        }
        catch { }
    }
    private void TryRegisterNotifications()
    {
        if (_notificationsRegistered || DateTimeOffset.UtcNow < _nextRegistrationAttempt) return;
        _nextRegistrationAttempt = DateTimeOffset.UtcNow.AddMinutes(5);
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += AlertInvoked;
            try { manager.Register(); }
            catch
            {
                manager.NotificationInvoked -= AlertInvoked;
                throw;
            }
            _notificationsRegistered = true;
            _registrationError = null;
        }
        catch (Exception error)
        {
            // Activation registration can fail after Windows has created the notification identity.
            // Local delivery can still succeed, so check the result of Show independently.
            _registrationError = error.HResult;
            AppLog.Error("Notification registration failed; local delivery will still be attempted", error);
        }
    }

    private async Task CheckNotificationsAsync()
    {
        if (_windowClosed || _checkingNotifications || _accountBusy || AuthGate.Visibility != Visibility.Collapsed) return;
        _checkingNotifications = true;
        var accountEpoch = _accountEpoch;
        var sync = _sync;
        try
        {
            TryRegisterNotifications();
            if (_demo)
            {
                if (_settings.Flag("notifications_enabled")) CheckDemoNotifications();
                return;
            }
            var plan = await sync.CallAsync("due_notifications", new { });
            if (!plan.TryGetProperty("toasts", out var toasts) || toasts.GetArrayLength() == 0) return;
            foreach (var toast in toasts.EnumerateArray())
            {
                if (_windowClosed || accountEpoch != _accountEpoch || _accountBusy || AuthGate.Visibility != Visibility.Collapsed) return;
                try
                {
                    var (title, body) = NotificationText(toast);
                    var tokens = toast.GetProperty("tokens");
                    if (!TryShowNotification(title, body, tokens: tokens)) continue;
                    await sync.CallAsync("ack_notification", new { tokens });
                }
                catch (Exception error) { AppLog.Error("Could not deliver or acknowledge notification", error); }
            }
        }
        catch (Exception error) { AppLog.Error("Could not check due notifications", error); }
        finally { _checkingNotifications = false; }
    }

    private void CheckDemoNotifications()
    {
        var now = DateTimeOffset.Now;
        foreach (var row in _demoRows)
        {
            var schedule = (row.DueDate, row.AllDay);
            if (_demoNotified.TryGetValue(row.Id, out var previous) && previous == schedule) continue;
            _demoNotified.Remove(row.Id);
            if (row.Completed || row.Deleted || !DateTimeOffset.TryParse(row.DueDate, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var due)) continue;
            due = due.ToLocalTime();
            if (row.AllDay ? due.LocalDateTime.Date.AddMinutes(AllDayMinutes) > now.LocalDateTime : due > now) continue;
            try
            {
                var body = L10n.Format(row.AllDay ? "NotifyAllDayDate" : "NotifyTimedDate", due);
                if (TryShowNotification(row.DisplayTitle, body)) _demoNotified[row.Id] = schedule;
            }
            catch (Exception error) { AppLog.Error("Could not deliver demo notification", error); }
        }
    }

    private static (string Title, string Body) NotificationText(JsonElement toast)
    {
        if (toast.Property("names") is { ValueKind: JsonValueKind.Array } names)
        {
            var count = toast.Number("count");
            var missed = toast.Text("summary_kind") == "missed";
            var titleKey = missed ? (count == 1 ? "NotifyMissedOne" : "NotifyMissedMany") : "NotifyDueMany";
            var body = string.Join(L10n.Get("NotifyNameSeparator"), names.EnumerateArray().Select(name => name.GetString()));
            if (missed && count > 3) body = L10n.Format("NotifyNamesAndMore", body, count - 3);
            return (L10n.Format(titleKey, count), body);
        }
        if (toast.Property("due_at") is { ValueKind: JsonValueKind.String } date && date.TryGetDateTimeOffset(out var due))
        {
            var rawTitle = toast.Text("raw_title");
            return (rawTitle.Length > 0 ? rawTitle : L10n.Get("Reminder"),
                L10n.Format(toast.Flag("all_day") ? "NotifyAllDayDate" : "NotifyTimedDate", due));
        }
        return (toast.Text("title", L10n.Get("Reminder")), toast.Text("body"));
    }
    private async Task BackgroundSyncAsync()
    {
        var minutes = _settings.TryGetProperty("sync_minutes", out var setting) && setting.TryGetInt32(out var value) ? Math.Clamp(value, 1, 60) : 1;
        if (DateTimeOffset.UtcNow - _lastSyncRequest < TimeSpan.FromMinutes(minutes)) return;
        await RequestSyncAsync(automatic: true);
    }

    private async Task RequestSyncAsync(bool automatic)
    {
        try { await QueueSyncAsync(automatic); }
        catch (Exception error) { ShowInfo(L10n.Get("SyncFailed"), L10n.Error(error), InfoBarSeverity.Error); }
    }

    private async Task<bool> QueueSyncAsync(bool automatic)
    {
        if (_demo || _sync.IsLocalDemo || _accountBusy || AuthGate.Visibility != Visibility.Collapsed || !_sync.IsRunning) return false;
        var previous = _lastSyncRequest;
        var requested = _lastSyncRequest = DateTimeOffset.UtcNow;
        var result = await _sync.CallAsync("sync", new { automatic });
        // A skipped poll shouldn't postpone the next attempt or overwrite a newer sync.
        var queued = result.Flag("queued");
        if (!queued && _lastSyncRequest == requested) _lastSyncRequest = previous;
        return queued;
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AppleIdBox.Text)) { AppleIdBox.Focus(FocusState.Programmatic); return; }
        if (PasswordBox.Password.Length == 0) { PasswordBox.Focus(FocusState.Programmatic); return; }
        SetGateState(L10n.Get("SigningIn"));
        try
        {
            if (Reminders.Core.DemoAccount.IsDemoUsername(AppleIdBox.Text))
            {
                await _sync.SignInDemoAsync(PasswordBox.Password);
                _uiPreferences = UiPreferences.Load(localDemo: true);
                SetPanePinned(_uiPreferences.NavigationPaneOpen, persist: false);
                ApplyInterfaceStyle();
            }
            else
            {
                if (!_sync.IsRunning) await _sync.StartAsync();
                await _sync.CallAsync("login", new { apple_id = AppleIdBox.Text.Trim(), password = PasswordBox.Password, icloud_region = SelectedICloudRegion.Id });
            }
            PasswordBox.Password = ""; _lastSignInFailure = null; await BootAsync();
            if (_sync.IsLocalDemo) ShowInfo(L10n.Get("LocalAccount"), L10n.Get("LocalAccountStartedDescription"), InfoBarSeverity.Informational);
        }
        catch (SyncException error) when (error.Code == "2FA_REQUIRED") { await RequestCodeAsync(); }
        catch (SyncException error) when (error.Code == "TERMS_REQUIRED") { await AcceptTermsAsync(); }
        catch (Exception error) { ShowLogin(); ShowSignInError(error, SignInStage.Password); }
    }
    private async Task AcceptTermsAsync()
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = L10n.Get("UpdatedICloudTerms"), Content = L10n.Get("ICloudTermsDescription"), PrimaryButtonText = L10n.Get("AcceptAndContinue"), CloseButtonText = L10n.Get("Cancel"), DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            SetGateState(L10n.Get("AcceptingTerms"));
            try { await _sync.CallAsync("login", new { apple_id = AppleIdBox.Text.Trim(), password = PasswordBox.Password, accept_terms = true, icloud_region = SelectedICloudRegion.Id }); PasswordBox.Password = ""; _lastSignInFailure = null; await BootAsync(); }
            catch (SyncException error) when (error.Code == "2FA_REQUIRED") { await RequestCodeAsync(); }
            catch (Exception error) { ShowLogin(); ShowSignInError(error, SignInStage.Password); }
        }
        else ShowLogin();
    }
    private void SetVerificationControlsEnabled(bool enabled)
    {
        CodeBox.IsEnabled = enabled;
        VerifyCode.IsEnabled = enabled;
        ResendCode.IsEnabled = enabled;
        TextCode.IsEnabled = enabled;
        SetupHelpLink.IsEnabled = enabled;
        RestartSignIn.IsEnabled = enabled;
        if (enabled && AuthGate.Visibility == Visibility.Visible && CodeFields.Visibility == Visibility.Visible)
            CodeBox.Focus(FocusState.Programmatic);
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_verificationBusy) return;
        _verificationBusy = true;
        SetVerificationControlsEnabled(false);
        GateError.IsOpen = false;
        // Digits only. Apple's own message and the Windows autofill both hand
        // over "123 456", and a stray space is not a wrong code.
        var code = new string(CodeBox.Text.Where(char.IsDigit).ToArray());
        try { await _sync.CallAsync("submit_2fa", new { code }); CodeBox.Text = ""; _lastSignInFailure = null; await BootAsync(); }
        catch (Exception error) { CodeBox.Text = ""; ShowSignInError(error, SignInStage.Verification); }
        finally { _verificationBusy = false; SetVerificationControlsEnabled(true); TryShowFirstAppTour(); }
    }

    private async void ResendCode_Click(object sender, RoutedEventArgs e) => await RequestCodeAsync();

    private async void TextCode_Click(object sender, RoutedEventArgs e) => await RequestCodeAsync("sms");

    /// <summary>
    /// Ask Apple to send a verification code, and say where it went.
    /// </summary>
    /// <remarks>
    /// This used to be <c>try { … } catch { }</c>. A failure to send meant no
    /// code was ever coming, but the screen still asked for one and then called
    /// every attempt invalid -- so the app blamed the user's typing for its own
    /// dead end. It also matters *where* the code went: "the code sent to your
    /// Apple devices" is useless to someone whose code arrived by text.
    /// </remarks>
    private async Task RequestCodeAsync(string? method = null)
    {
        if (_verificationBusy) return;
        _verificationBusy = true;
        SetVerificationControlsEnabled(false);
        GateError.IsOpen = false;
        GateProgress.Visibility = Visibility.Visible;
        GateHeading.Text = L10n.Get("VerificationCode");
        GateStatus.Visibility = Visibility.Collapsed;
        LoginFields.Visibility = Visibility.Collapsed;
        CodeFields.Visibility = Visibility.Visible;
        CodeBox.Text = "";
        try
        {
            var sent = await _sync.CallAsync("request_2fa", new { method });
            ShowCodeEntry(sent);
        }
        catch (Exception error)
        {
            GateProgress.Visibility = Visibility.Collapsed;
            ShowSignInError(error, SignInStage.Delivery);
        }
        finally { _verificationBusy = false; SetVerificationControlsEnabled(true); }
    }

    /// Draw the code box for a challenge. Pure UI -- asks Apple for nothing.
    private void ShowCodeEntry(JsonElement twoFactor)
    {
        AuthGate.Visibility = Visibility.Visible;
        GateProgress.Visibility = Visibility.Collapsed;
        LoginFields.Visibility = Visibility.Collapsed;
        CodeFields.Visibility = Visibility.Visible;
        GateHeading.Text = L10n.Get("VerificationCode");
        if (!_verificationBusy) SetVerificationControlsEnabled(true);
        GateStatus.Text = DeliveryMessage(twoFactor);
        GateStatus.Visibility = Visibility.Visible;
        // Offered only while Apple has a number to text, and only as a choice --
        // a text nobody asked for retires the code already on their phone.
        TextCode.Visibility = twoFactor.Flag("can_sms") && twoFactor.Text("method", "") != "sms"
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// Show the code box, asking for a code first if the challenge has not
    /// delivered one yet.
    ///
    /// A challenge that has already sent something must be left alone: reopening
    /// the window would otherwise mint a code that retires the one the user is
    /// reading off their phone.
    private async Task ShowCodeEntryAsync(JsonElement twoFactor)
    {
        ShowCodeEntry(twoFactor);
        if (twoFactor.ValueKind == JsonValueKind.Object && !twoFactor.Flag("sent"))
            await RequestCodeAsync();
    }

    /// <summary>
    /// What to tell someone waiting on a code. Apple's own wording wins when it
    /// gave any -- it knows what it just did with the challenge, and it stays
    /// right when Apple changes its mind.
    /// </summary>
    private static string DeliveryMessage(JsonElement delivery)
    {
        if (delivery.Text("notice", "") is { Length: > 0 } notice) return notice;
        return delivery.Text("method", "") switch
        {
            "sms" => delivery.Text("number", "") is { Length: > 0 } number
                ? L10n.Format("EnterCodeForPhoneNumber", number)
                : L10n.Get("EnterTextedCode"),
            "trusted_device" => L10n.Get("EnterAppleDeviceCode"),
            _ => L10n.Get("EnterGenericVerificationCode"),
        };
    }

    private void LoadDemo()
    {
        _accountEpoch++; _navigationLoads.Invalidate(); _reminderLoads.Invalidate();
        ResetPlanner();
        _view = new(L10n.Get("Today"), "", NavKind.Smart, "today");
        ViewTitle.Text = _view.Label;
        SearchBox.Text = "";
        _demo = true; AuthGate.Visibility = Visibility.Collapsed;
        WindowsNotes.Visibility = Visibility.Visible;
        _sampleNotes = DemoData.CreateNotes();
        _idleSyncStatus = L10n.Get("SidebarSampleData");
        FinishSyncProgress();
        _settings = JsonDocument.Parse("""{"theme":"system","sync_minutes":1,"notifications_enabled":true}""").RootElement.Clone(); ApplyTheme("system");
        _lists = DemoData.CreateLists();
        _demoRows.Clear(); _demoRows.AddRange(DemoData.CreateReminders());
        _tags = _demoRows.SelectMany(row => row.Tags).Distinct().ToList();
        RebuildListNavigation();
        // Sample data should never generate notifications until the user changes its schedule.
        _demoNotified.Clear();
        foreach (var row in _demoRows) _demoNotified[row.Id] = (row.DueDate, row.AllDay);
#if DEBUG
        if (Environment.GetEnvironmentVariable("REMINDERS_DEMO_DUE") is { } testDue &&
            DateTimeOffset.TryParse(testDue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out _))
        {
            var sample = _demoRows.First(row => row.Id == "overdue");
            sample.DueDate = testDue;
            sample.AllDay = false;
        }
#endif
        _notificationTimer.Interval = TimeSpan.FromSeconds(5);
        _notificationTimer.Start();
        LoadDemoRows();
        RestoreNavigationSelection();
        UpdateDesktopWidget();
        ShowInfo(L10n.Get("DemoMode"), L10n.Get("DemoModeDescription"), InfoBarSeverity.Informational);
    }

    private async void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_restoringNavigation) return;
        if (args.IsSettingsSelected) { RestoreNavigationSelection(); return; }
        if (args.SelectedItemContainer?.Tag?.ToString() is not string tag) return;
        if (tag is "sync" or "conflicts") { RestoreNavigationSelection(); return; }
        var split = tag.Split(':', 2); if (split.Length != 2) return;
        var target = new NavEntry(args.SelectedItemContainer.Content?.ToString() ?? L10n.Get("Reminders"), "", split[0] switch { "list" => NavKind.List, "tag" => NavKind.Tag, _ => NavKind.Smart }, split[1]);
        await SelectViewAsync(target);
    }

    private async Task SelectViewAsync(NavEntry target, string? noteId = null, DateTimeOffset? day = null, bool createNote = false)
    {
        var notes = target is { Kind: NavKind.Smart, Key: "notes" };
        if (_savingDetail || _detailTransition || _dialogOpen || _accountBusy ||
            (notes && (!NotesAvailable || AppTourActive)))
        {
            RestoreNavigationSelection();
            return;
        }
        if (IsAppleStyle) DismissCompactSidebar();
        if (target.Kind == _view.Kind && target.Key == _view.Key)
        {
            if (IsAppleStyle) RestoreAppleSelection();
            return;
        }
        if (_detailDirty)
        {
            RestoreNavigationSelection();
            if (!await ConfirmLeaveDetailAsync()) return;
        }
        if (IsNotes)
        {
            if (_notesView?.HasPendingChanges == true) RestoreNavigationSelection();
            if (!await ConfirmLeaveNotesAsync()) { RestoreNavigationSelection(); return; }
            CloseNotes();
        }
        SetBulkEditing(false);
        _reminderLoads.Invalidate();
        _searchTimer.Stop();
        if (IsCalendar) ClearCalendar();
        _view = target;
        ReminderLayout.Visibility = notes ? Visibility.Collapsed : Visibility.Visible;
        if (IsCalendar)
        {
            if (day.HasValue) _calendarDay = day.Value;
            OpenCalendar();
        }
        RestoreNavigationSelection();
        ViewTitle.Text = _view.Label;
        UpdateViewAccent();
        ShowDetail(null);
        if (notes) await OpenNotesAsync(noteId, day?.Date, createNote);
        else await LoadRemindersAsync();
    }

    private void Navigation_PaneOpening(NavigationView sender, object args)
    {
        if (_initializingPane) return;
        if (_temporaryPaneTarget is true) { _temporaryPaneTarget = null; return; }
        if (!_panePinnedOpen) _hoverExpanded = true;
    }

    private void Navigation_PaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args)
    {
        if (_initializingPane) return;
        // A delayed light-dismiss from the compact view can arrive after the
        // pin action. It must not undo the user's explicit choice.
        if (_panePinnedOpen && !_compactNavigation) { args.Cancel = true; return; }
        if (_temporaryPaneTarget is false) { _temporaryPaneTarget = null; _hoverExpanded = false; return; }
        _hoverExpanded = false;
    }

    private void SetPanePinned(bool pinned, bool persist = true)
    {
        _paneHoverOpenTimer.Stop();
        _paneHoverCloseTimer.Stop();
        _hoverExpanded = false;
        _temporaryPaneTarget = null;
        _panePinnedOpen = pinned;
        // Left reserves space for the pinned sidebar instead of opening an
        // overlay that NavigationView dismisses when a list is selected.
        var wasInitializing = _initializingPane;
        _initializingPane = true;
        try
        {
            var inline = pinned && !_compactNavigation;
            Navigation.PaneDisplayMode = inline ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact;
            Navigation.IsPaneToggleButtonVisible = !IsAppleStyle;
            Navigation.IsPaneOpen = inline;
        }
        finally { _initializingPane = wasInitializing; }
        if (persist && !_demo) UiPreferences.SaveNavigationPaneOpen(pinned, localDemo: _sync.IsLocalDemo);
    }

    private void Navigation_Loaded(object sender, RoutedEventArgs e)
    {
        // Click is not a routed event in WinUI. Attach to the template's native
        // hamburger so mouse, keyboard, and automation all use the same action.
        var pending = new Stack<DependencyObject>();
        pending.Push(Navigation);
        while (pending.TryPop(out var source))
        {
            if (source is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase { Name: "TogglePaneButton" } toggle)
            {
                toggle.Click += (_, _) =>
                {
                    // In compact mode the native button toggles a temporary overlay.
                    if (!_compactNavigation) SetPanePinned(!_panePinnedOpen);
                };
                Navigation.Loaded -= Navigation_Loaded;
                return;
            }
            for (var child = 0; child < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(source); child++)
                pending.Push(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(source, child));
        }
    }

    private void Navigation_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pointerX = e.GetCurrentPoint(Navigation).Position.X;
        if (!IsAppleStyle && !_panePinnedOpen && !_hoverExpanded && !Navigation.IsPaneOpen && pointerX <= Navigation.CompactPaneLength + 8)
        {
            _paneHoverCloseTimer.Stop();
            if (!_paneHoverOpenTimer.IsEnabled) _paneHoverOpenTimer.Start();
            return;
        }
        _paneHoverOpenTimer.Stop();
        if (_hoverExpanded && pointerX > Navigation.OpenPaneLength)
        {
            if (!_paneHoverCloseTimer.IsEnabled) _paneHoverCloseTimer.Start();
        }
        else _paneHoverCloseTimer.Stop();
    }

    private void Navigation_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _paneHoverOpenTimer.Stop();
        if (_hoverExpanded && !_paneHoverCloseTimer.IsEnabled) _paneHoverCloseTimer.Start();
    }

    private void OpenPaneForHover()
    {
        _paneHoverOpenTimer.Stop();
        if (_panePinnedOpen || Navigation.IsPaneOpen) return;
        _hoverExpanded = true;
        _temporaryPaneTarget = true;
        Navigation.IsPaneOpen = true;
    }

    private void CloseHoverPane()
    {
        _paneHoverCloseTimer.Stop();
        if (!_hoverExpanded || _panePinnedOpen) return;
        _temporaryPaneTarget = false;
        Navigation.IsPaneOpen = false;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) { if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) { _searchTimer.Stop(); _searchTimer.Start(); } }
    private async void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioMenuFlyoutItem selected) return;
        _sort = selected.Tag?.ToString() ?? "manual"; await LoadRemindersAsync();
    }
    private async void ShowCompleted_Toggled(object sender, RoutedEventArgs e) { if (Root.IsLoaded) await LoadRemindersAsync(); }
    private async void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkbox) return;
        var reminder = checkbox.DataContext is AgendaItem entry ? entry.Reminder : checkbox.DataContext as ReminderItem;
        if (reminder is null || !_completing.Add(reminder.Id)) return;
        checkbox.IsEnabled = false;
        var completed = reminder.Completed;
        var saved = false;
        try
        {
            if (completed)
            {
                if (_demo) reminder.Completed = false;
                await ApplyActionsAsync([reminder], "complete");
            }
            else if (_demo) CompleteDemoFamily(reminder, false);
            else await _sync.CallAsync("update_reminder", new { id = reminder.Id, completed });
            saved = true;
            if (completed && !IsCalendar) await AnimateCompletionAsync(reminder);
            _completing.Remove(reminder.Id);
            if (_demo) { LoadDemoRows(); await RefreshDesktopWidgetAsync(); } else await RefreshAllAsync();
        }
        catch (Exception error) { if (!saved) reminder.Completed = !completed; ShowInfo(saved ? L10n.Get("ReminderSavedRefreshFailed") : L10n.Get("CouldntUpdateReminder"), L10n.Error(error), InfoBarSeverity.Error); }
        finally { checkbox.IsEnabled = true; _completing.Remove(reminder.Id); }

    }

    private async void ReminderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_regrouping || IsCalendar || IsNotes) return;
        if (_bulkEditing) { UpdateBulkEditor(); return; }
        var target = ReminderList.SelectedItem as ReminderItem;
        if (target?.Id == _selected?.Id) return;
        if (_savingDetail || _detailTransition || _dialogOpen) { RestoreReminderSelection(); return; }
        if (_detailDirty)
        {
            var targetId = target?.Id;
            RestoreReminderSelection();
            if (!await ConfirmLeaveDetailAsync()) return;
            target = _reminders.FirstOrDefault(row => row.Id == targetId);
            _regrouping = true;
            try { ReminderList.SelectedItem = target; }
            finally { _regrouping = false; }
        }
        ShowDetail(target);
    }
    private void ShowDetail(ReminderItem? reminder)
    {
        _selected = reminder;
        _loadingDetail = true;
        NoSelection.Visibility = reminder is null ? Visibility.Visible : Visibility.Collapsed;
        DetailPane.Visibility = reminder is null ? Visibility.Collapsed : Visibility.Visible;
        if (reminder is not null)
        {
            DetailTitle.Text = reminder.Title; DetailNotes.Text = reminder.Description;
            DetailListName.Text = _lists.FirstOrDefault(list => list.Id == reminder.ListId)?.Title ?? L10n.Get("Reminder");
            DetailList.ItemsSource = OrderedLists();
            DetailList.SelectedValue = reminder.ListId;
            AddSubtaskButton.IsEnabled = !reminder.Completed && !reminder.Deleted;
            DetailPriority.SelectedItem = DetailPriority.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is long value && value == reminder.Priority);
            if (DateTimeOffset.TryParse(reminder.DueDate, out var due)) { DetailDate.Date = due.ToLocalTime(); DetailTime.Time = due.LocalDateTime.TimeOfDay; } else DetailDate.Date = null;
            DetailAllDay.IsOn = reminder.AllDay; DetailTime.IsEnabled = !reminder.AllDay; DetailFlagged.IsOn = reminder.Flagged;
            var customRepeat = reminder.Recurrence?.Supported == false;
            DetailRepeatChoice.IsEnabled = !customRepeat;
            DetailRepeatChoice.SelectedIndex = customRepeat ? -1 : (int)(reminder.Recurrence?.Frequency ?? 0);
            DetailRepeatInterval.Value = reminder.Recurrence?.Interval ?? 1;
            DetailTags.Text = string.Join(", ", reminder.Tags.Select(t => "#" + t));
            DetailTagsSection.Visibility = reminder.Tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AppleDetailStatus.Text = !_demo && !_sync.IsLocalDemo && reminder.Dirty != 0 ? L10n.Get("PendingICloudSync") : "";
            UpdateRepeatControls();
        }
        _detailBaseline = reminder is null ? null : CaptureDetailValues();
        SaveButton.IsEnabled = false; _detailDirty = false; _loadingDetail = false;
        UpdatePaneLayout();
        if (reminder is not null) AnimateDetailPane();
    }
    private void AnimateDetailPane()
    {
        if (!new UISettings().AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(DetailPane);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f); fade.InsertKeyFrame(1f, 1f, easing); fade.Duration = TimeSpan.FromMilliseconds(180);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(18f, 0f, 0f)); slide.InsertKeyFrame(1f, Vector3.Zero, easing); slide.Duration = fade.Duration;
        visual.StartAnimation("Opacity", fade); visual.StartAnimation("Offset", slide);
    }
    private void UpdateRepeatControls()
    {
        if (DetailRepeatChoice is null || DetailRepeatInterval is null || DetailRepeatHint is null) return;
        var repeats = DetailRepeatChoice.SelectedIndex > 0;
        DetailRepeatInterval.IsEnabled = DetailRepeatChoice.IsEnabled && repeats;
        DetailRepeatInterval.Visibility = repeats ? Visibility.Visible : Visibility.Collapsed;
        DetailRepeatInterval.Header = DetailRepeatChoice.SelectedIndex switch { 1 => L10n.Get("EveryDays"), 2 => L10n.Get("EveryWeeks"), 3 => L10n.Get("EveryMonths"), 4 => L10n.Get("EveryYears"), _ => L10n.Get("Every") };
        DetailAllDayRow.Visibility = DetailDate.Date is not null ? Visibility.Visible : Visibility.Collapsed;
        DetailTime.IsEnabled = DetailDate.Date is not null && !DetailAllDay.IsOn;
        DetailTime.Visibility = DetailTime.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        var hint = !DetailRepeatChoice.IsEnabled ? L10n.Get("EditCustomRepeatOnAppleDevice")
            : repeats && DetailDate.Date is null ? L10n.Get("RepeatNeedsDueDate") : "";
        DetailRepeatHint.Text = hint;
        DetailRepeatHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateAppleDetailVisibility();
        UpdatePaneLayout();
    }
    private void Detail_Changed(object sender, object e)
    {
        if (_loadingDetail || _selected is null) return;
        _detailDirty = CaptureDetailValues() != _detailBaseline;
        UpdateRepeatControls();
        var repeats = DetailRepeatChoice.SelectedIndex > 0 || _selected.Recurrence?.Supported == false;
        SaveButton.IsEnabled = _detailDirty && (!repeats || DetailDate.Date is not null)
            && (!DetailRepeatInterval.IsEnabled || double.IsFinite(DetailRepeatInterval.Value) && DetailRepeatInterval.Value is >= 1 and <= 999 && DetailRepeatInterval.Value == Math.Truncate(DetailRepeatInterval.Value));
    }
    private string CaptureDetailValues() => JsonSerializer.Serialize(new
    {
        Title = DetailTitle.Text, Notes = DetailNotes.Text, List = DetailList.SelectedValue as string ?? _selected?.ListId,
        Date = DetailDate.Date?.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        Time = DetailDate.Date is null || DetailAllDay.IsOn ? null : DetailTime.Time.ToString(),
        AllDay = DetailAllDay.IsOn, Flagged = DetailFlagged.IsOn, Priority = DetailPriority.SelectedIndex,
        Repeat = DetailRepeatChoice.SelectedIndex,
        Interval = DetailRepeatChoice.SelectedIndex > 0 ? DetailRepeatInterval.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : null
    });
    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveDetailAsync();
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } target || _dialogOpen || _savingDetail || _detailTransition) return;
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = L10n.Get("DeleteReminder"), Content = L10n.Format("DeleteReminderDetails", target.DisplayTitle), PrimaryButtonText = L10n.Get("Delete"), CloseButtonText = L10n.Get("Cancel"), DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await ApplyActionsAsync([target], "delete");
            _overviewLoaded = false;
            if (_selected?.Id == target.Id) ShowDetail(null);
            await LoadRemindersAsync();
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntDeleteReminder"), L10n.Error(error), InfoBarSeverity.Error); }
        finally { _dialogOpen = false; }
    }
    private async void Add_Click(object sender, RoutedEventArgs e) => await ShowNewReminderAsync();
    private async void NewAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (IsNotes)
        {
            if (!_dialogOpen && NotesAvailable) _notesView?.NewShortcut();
            return;
        }
        await ShowNewReminderAsync();
    }
    private async void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (AuthGate.Visibility != Visibility.Collapsed || SetupGuide.Visibility != Visibility.Collapsed
            || WelcomeScreen.Visibility != Visibility.Collapsed || AppTourActive || _dialogOpen) return;
        if (IsNotes) { _notesView?.FindShortcut(); return; }
        if (IsCalendar) await SelectViewAsync(new(L10n.Get("AllNavigationViewItem/Content"), "", NavKind.Smart, "all"));
        if (!IsCalendar) RevealSearch();
    }
    private async void SettingsAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; await ShowSettingsAsync(); }
    private async Task ResolveConflictsAsync()
    {
        if (_demo || _dialogOpen || _savingDetail) return;
        _dialogOpen = true;
        try
        {
            var conflicts = await _sync.CallAsync<List<ConflictItem>>("conflicts", new { });
            foreach (var conflict in conflicts)
            {
                var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = L10n.Get("ResolveSyncConflict"), RequestedTheme = Root.RequestedTheme, Content = ConflictComparison(conflict), PrimaryButtonText = L10n.Get("KeepThisPC"), SecondaryButtonText = L10n.Get("KeepICloud"), CloseButtonText = L10n.Get("Later") };
                var result = await dialog.ShowAsync(); if (result == ContentDialogResult.None) break;
                await _sync.CallAsync("resolve_conflict", new { id = conflict.Id, keep = result == ContentDialogResult.Primary ? "local" : "remote" });
            }
            await RefreshAllAsync();
        }
        catch (Exception error) { ShowInfo(L10n.Get("ResolveSyncConflict"), L10n.Error(error), InfoBarSeverity.Error); }
        finally { _dialogOpen = false; }
    }
    private void ApplyTheme(string theme)
    {
        Root.RequestedTheme = theme switch { "dark" => ElementTheme.Dark, "light" => ElementTheme.Light, _ => ElementTheme.Default };
        UpdateTitleBarTheme();
    }

    private async Task CheckForUpdatesAsync(bool manual, InfoBar? target = null, CancellationToken cancellationToken = default)
    {
        if (_demo || _updateBusy || _updateLifetime.IsCancellationRequested || cancellationToken.IsCancellationRequested) return;
        // Portable and development launches only contact GitHub on an explicit check.
        if (!manual && (!AppUpdater.CanInstall || _dialogOpen)) return;
        var notice = target ?? UpdateInfoBar;
        var action = notice.ActionButton;
        using var checkLifetime = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetime.Token, cancellationToken);
        _updateBusy = true;
        try
        {
            var available = await _updater.CheckAsync(checkLifetime.Token);
            checkLifetime.Token.ThrowIfCancellationRequested();
            _availableUpdate = available;
            if (target is not null) UpdateInfoBar.IsOpen = false;
            if (_availableUpdate is null)
            {
                notice.IsOpen = false;
                if (manual) { notice.Severity = InfoBarSeverity.Success; notice.Title = L10n.Get("YoureUpToDate"); notice.Message = L10n.Get("NoUpdateAvailable"); notice.IsOpen = true; action.Visibility = Visibility.Collapsed; }
                return;
            }
            notice.Severity = InfoBarSeverity.Informational;
            notice.Title = L10n.Format("UpdateAvailableTitle", _availableUpdate.Version);
            notice.Message = AppUpdater.CanInstall ? L10n.Get("UpdateInstallDescription") : L10n.Get("UpdateReleaseLinkDescription");
            action.Content = AppUpdater.CanInstall ? L10n.Get("InstallAndRestart") : L10n.Get("OpenReleases");
            action.Visibility = Visibility.Visible;
            notice.IsOpen = true;
        }
        catch (OperationCanceledException) when (checkLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (checkLifetime.IsCancellationRequested) return;
            AppLog.Error("Could not check for updates", error);
            if (manual)
            {
                notice.Severity = InfoBarSeverity.Error; notice.Title = L10n.Get("CouldNotCheckForUpdates");
                notice.Message = error is OperationCanceledException ? L10n.Get("UpdateCheckTimedOut") : L10n.Error(error);
                notice.IsOpen = true; action.Visibility = Visibility.Collapsed;
            }
        }
        finally { _updateBusy = false; }
    }

    private async void Update_Click(object sender, RoutedEventArgs args) => await InstallUpdateAsync();

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy || _dialogOpen || _savingDetail || _widgetWritePending || _availableUpdate is null || !await ConfirmLeaveNotesAsync()) return;
        if (!AppUpdater.CanInstall)
        {
            await global::Windows.System.Launcher.LaunchUriAsync(new Uri($"https://github.com/{AppUpdater.Repository}/releases/latest"));
            return;
        }
        _updateBusy = true;
        _dialogOpen = true;
        UpdateButton.IsEnabled = false;
        try
        {
            var confirmation = new ContentDialog { XamlRoot = Root.XamlRoot, Title = L10n.Get("InstallUpdate"), Content = L10n.Get("UpdateInstallConfirmation"), PrimaryButtonText = L10n.Get("InstallAndRestart"), CloseButtonText = L10n.Get("Later") };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            UpdateInfoBar.Severity = InfoBarSeverity.Informational;
            UpdateInfoBar.Title = L10n.Get("DownloadingUpdate");
            UpdateInfoBar.Message = L10n.Get("PreparingDownload"); UpdateInfoBar.IsOpen = true;
            UpdateButton.Content = L10n.Get("InstallAndRestart"); UpdateButton.Visibility = Visibility.Visible;
            // Progress<T> does not rely on a WinUI SynchronizationContext.
            var progress = new Progress<double>(percent => DispatcherQueue.TryEnqueue(() => UpdateInfoBar.Message = L10n.Format("UpdateDownloadProgress", percent)));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var installer = await _updater.DownloadAsync(_availableUpdate, progress, timeout.Token);
            _updateLifetime.Token.ThrowIfCancellationRequested();
            Navigation.IsEnabled = false;
            _statusTimer.Stop(); _notificationTimer.Stop(); _syncTimer.Stop();
            _syncDisposedForUpdate = true;
            UpdateDesktopWidget();
            await _sync.DisposeAsync();
            _updateLifetime.Token.ThrowIfCancellationRequested();
            AppUpdater.LaunchInstaller(installer);
            Close();
        }
        catch (OperationCanceledException) when (_updateLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            AppLog.Error("Could not install update", error);
            UpdateInfoBar.Title = L10n.Get("CouldNotInstallUpdate"); UpdateInfoBar.Message = L10n.Error(error);
            if (_syncDisposedForUpdate)
            {
                _sync = new SyncClient(); AttachSyncEvents();
                _syncDisposedForUpdate = false; await BootAsync();
            }
        }
        finally { _updateBusy = false; _dialogOpen = false; UpdateButton.IsEnabled = true; Navigation.IsEnabled = true; }
    }

    private void AttachSyncEvents()
    {
        _sync.EventReceived += Sync_EventReceived;
    }
    private void ShowInfo(string title, string message, InfoBarSeverity severity, bool syncNetworkError = false)
    {
        _showingSyncNetworkError = syncNetworkError;
        AppInfoBar.ActionButton = null;
        AppInfoBar.Title = title;
        AppInfoBar.Message = message;
        AppInfoBar.Severity = severity;
        AppInfoBar.IsOpen = true;
    }

    private void ShowSyncProgress(string message, double? fraction = null)
    {
        _syncProgress = (message, fraction);
        UpdateSidebarSync();
        _settingsSyncProgressChanged?.Invoke();
    }

    private void FinishSyncProgress()
    {
        _syncProgress = null;
        UpdateSidebarSync();
        _settingsSyncProgressChanged?.Invoke();
    }

    private void UpdateSidebarSync()
    {
        // A status refresh can arrive between progress events. Keep the latest
        // timestamp for when the sync ends without interrupting its meter.
        var active = _syncProgress.HasValue;
        var status = active ? L10n.Get("Syncing") : _idleSyncStatus;
        WindowsSyncStatus.Text = AppleSyncStatus.Text = status;
        Grid.SetColumnSpan(WindowsSyncStatus, active ? 1 : 3);
        WindowsSyncBar.Visibility = AppleSyncBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateSyncMeter(WindowsSyncBar, WindowsSyncPercent, _syncProgress);
        UpdateSyncMeter(AppleSyncBar, AppleSyncPercent, _syncProgress);

        var detail = _syncProgress is { } progress ? $"{progress.Message} {WindowsSyncPercent.Text}".TrimEnd() : status;
        AutomationProperties.SetItemStatus(WindowsSyncItem, detail);
        ToolTipService.SetToolTip(WindowsSyncItem, $"{L10n.Get("SyncNow")}\n{detail}");
        ToolTipService.SetToolTip(AppleSyncStatus, detail);
    }

    private static void UpdateSyncMeter(ProgressBar bar, TextBlock percent, (string Message, double? Fraction)? progress)
    {
        var fraction = progress?.Fraction;
        bar.IsIndeterminate = progress.HasValue && fraction is null;
        bar.Value = (fraction ?? 0) * 100;
        percent.Text = fraction?.ToString("P0", CultureInfo.CurrentCulture) ?? "";
        percent.Visibility = fraction.HasValue ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(bar, progress?.Message ?? L10n.Get("Syncing"));
    }

    private void Sync_EventReceived(object? sender, SyncEventArgs e) => DispatcherQueue.TryEnqueue(async () =>
    {
        if (_windowClosed || _accountBusy || _syncDisposedForUpdate || _updateLifetime.IsCancellationRequested || !_sync.IsCurrentEvent(e)) return;
        switch (e.Name)
        {
            case "ready": await BootAsync(); break;
            // Not authenticated is not the same as "start over". A restore that
            // stopped at the second factor needs the code box, not the password
            // box; one still in flight needs neither; and someone already
            // working in cached data should be told, not thrown out of the app.
            case "auth_changed":
                if (e.Data.Flag("authenticated")) await BootAsync();
                else if (e.Data.Flag("needs_2fa")) await ShowCodeEntryAsync(e.Data.Property("two_factor"));
                else if (e.Data.Flag("restoring")) SetGateState(L10n.Get("SigningYouBackIn"));
                else if (AuthGate.Visibility == Visibility.Collapsed)
                    ShowInfo(L10n.Get("SignInToResumeSyncing"), L10n.Get("CachedRemindersAvailable"), InfoBarSeverity.Warning);
                else ShowLogin();
                break;
            case "sync_started":
                _lastSyncRequest = DateTimeOffset.UtcNow;
                ShowSyncProgress(L10n.Get("CheckingICloudForChanges"));
                break;
            case "sync_progress":
                var progressFallback = e.Data.Text("stage") is { Length: > 0 } stage
                    ? L10n.Format("SyncProgressFallback", stage) : L10n.Get("SyncProgressFallbackReminders");
                var total = e.Data.Number("total");
                var fraction = total > 0 ? (double?)Math.Clamp((double)e.Data.Number("processed") / total, 0, 1) : null;
                ShowSyncProgress(L10n.EventMessage(e.Data, progressFallback), fraction);
                break;
            case "sync_downloaded": await RefreshAllAsync(); break;
            case "sync_finished":
                FinishSyncProgress();
                // Leave any newer notice in the shared info bar alone.
                if (_showingSyncNetworkError)
                {
                    _showingSyncNetworkError = false;
                    AppInfoBar.IsOpen = false;
                }
                await RefreshAllAsync();
                break;
            case "sync_warning":
                FinishSyncProgress();
                ShowInfo(L10n.Get("SomeChangesHaventSynced"), e.Data.Text("code", "") == "CONFLICT" ? L10n.Get("SyncWarningConflictDescription") : L10n.Get("SyncWarningRejectedChangeDescription"), InfoBarSeverity.Warning);
                var recovery = new Button { Content = L10n.Get("ReviewSyncSettings") };
                recovery.Click += async (_, _) => await ShowSettingsAsync(1);
                AppInfoBar.ActionButton = recovery;
                await RefreshStatusAsync();
                break;
            case "sync_error":
                FinishSyncProgress();
                ShowInfo(L10n.Get("SyncFailed"), L10n.EventMessage(e.Data, L10n.Get("TryAgainShortly")), InfoBarSeverity.Error,
                    syncNetworkError: e.Data.Text("code") == "NETWORK");
                await RefreshStatusAsync();
                break;
            case "push_failed":
                var error = e.Data.Property("error");
                // A transport failure aborts the sync and is reported once by sync_error.
                if (error.Text("code") != "NETWORK")
                    ShowInfo(L10n.Get("UploadFailed"), L10n.EventMessage(error, L10n.Get("UploadRetryDescription")), InfoBarSeverity.Error);
                break;
            case "conflict": ShowInfo(L10n.Get("SyncConflict"), L10n.Get("SyncConflictDescription"), InfoBarSeverity.Warning); await RefreshStatusAsync(); break;
        }
    });
    private async void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _windowClosed = true;
        ResetPlanner();
        DisposeDesktopFeatures();
        _accountEpoch++; _searchTimer.Stop(); _reminderLoads.Invalidate(); _navigationLoads.Invalidate();
        EndAppTour(remember: false);
        _statusTimer.Stop(); _notificationTimer.Stop(); _syncTimer.Stop(); _paneHoverOpenTimer.Stop(); _paneHoverCloseTimer.Stop();
        _updateTimer.Stop(); _updateLifetime.Cancel();
        ResetDesktop();
        if (_notificationsRegistered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= AlertInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch (Exception error) { AppLog.Error("Notification cleanup failed", error); }
        }
        if (!_syncDisposedForUpdate) await _sync.DisposeAsync();
    }
}
