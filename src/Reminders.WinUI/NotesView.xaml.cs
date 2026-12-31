using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Reminders.Core;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class NotesView : UserControl
{
    public sealed record Folder(string? Id, string Title, string? FolderId, int Editable)
    {
        public override string ToString() => Label;
        public string Label { get; set; } = Title;
    }
    private sealed record Listing(string Scope, List<Folder> Folders, List<NoteIndexEntry> Items);
    private sealed record Note(string Id, string? Folder, string Body, string? Tag, int Editable,
        bool CanTrash, bool NeedsDocument, NoteSpan[] Spans, bool CanCheck = false);

    private readonly DispatcherTimer refreshTimer = new();
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private SyncClient client = null!;
    private CancellationToken token;
    private string? scope;
    private string? folderId;
    private Note? current, trashTarget;
    private bool selecting, selectionPending;
    private string? draft;
    private bool binding, pulling, writing, showingEditor, conflict;
    private int listRequest, noteRequest;
    private bool Dirty
    {
        get
        {
            if (previewOnly || (draft == null && current?.Editable != 1)) return false;
            if (Text != (current?.Body ?? "")) return true;
            // Never discard a draft when the native editor reports an
            // ambiguous selection (for example during IME composition).
            try { return Changes(current).Formats.Length != 0; }
            catch (InvalidDataException) { return true; }
        }
    }
    private List<SampleNote>? samples;
    private DateTime? filterDay;
    internal string? SelectedId => (Items.SelectedItem as NoteIndexEntry)?.Id;
    internal bool Writing => writing;
    internal bool HasPendingChanges => writing || Dirty || conflict;
    internal string SaveLabel => L10n.Get(conflict ? "NotesSaveCopy" : "Save");
    internal bool CanSave => Save.IsEnabled && trashTarget == null;
    internal Func<Task<bool>>? ConfirmLeave { get; init; }
    internal event Action? ToggleSidebar;
    internal event Action<DateTimeOffset>? ShowCalendar;
    internal event Action<string>? CreateReminder;

    public NotesView()
    {
        InitializeComponent();
        PageTitle.Text = L10n.Get("NotesTitle");
        StartNote.Content = L10n.Get("NotesNew");
        Label(Remind, "NotesToReminder");
        RemindLabel.Text = L10n.Get("AddReminder");
        Label(FilterDate, "CalendarView");
        Label(ClearDay, "NotesAll");
        Label(Library, "NotesLibrary");
        Label(Versions, "NotesVersions");
        Label(Add, "NotesNew");
        Label(Refresh, "SyncNow");
        Label(Delete, "Delete");
        Label(Back, "Back");
        InitializeLists();
        Label(TitleFormat, "NotesTitleFormat");
        Label(BoldFormat, "NotesBold");
        Label(ItalicFormat, "NotesItalic");
        Label(UnderlineFormat, "NotesUnderline");
        AutomationProperties.SetName(Folders, L10n.Get("NotesAll"));
        AutomationProperties.SetName(Items, L10n.Get("NotesTitle"));
        AutomationProperties.SetName(Body, L10n.Get("NotesTitle"));
        Search.PlaceholderText = L10n.Get("NotesSearch");
        Empty.Text = L10n.Get("NotesEmpty");
        AutomationProperties.SetName(Search, Search.PlaceholderText);
        Status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            Status.Visibility = string.IsNullOrEmpty(Status.Text) ? Visibility.Collapsed : Visibility.Visible);
        SizeChanged += (_, _) => ArrangePanes();
        Editor.SizeChanged += (_, _) =>
        {
            ModifiedLabel.Visibility = Editor.ActualWidth >= 470 ? Visibility.Visible : Visibility.Collapsed;
            RemindLabel.Visibility = Editor.ActualWidth >= 600 ? Visibility.Visible : Visibility.Collapsed;
        };
        Body.PlaceholderText = L10n.Get("NotesHint");
        ConfirmDelete.Content = L10n.Get("Delete");
        TrashPrompt.Text = L10n.Get("NotesTrash");
        Discard.Content = L10n.Get("DiscardChanges");
        searchTimer.Tick += async (_, _) => { searchTimer.Stop(); await LoadAsync(); };
        refreshTimer.Tick += async (_, _) => { if (!Dirty && draft == null && trashTarget == null) await PullAsync(); };
        Unloaded += (_, _) => { searchTimer.Stop(); refreshTimer.Stop(); };
        UpdateControls();
    }

    private static void Label(ButtonBase button, string key)
    {
        AutomationProperties.SetName(button, L10n.Get(key));
        ToolTipService.SetToolTip(button, L10n.Get(key));
    }

    internal async Task StartAsync(SyncClient sync, long minutes, CancellationToken cancellation,
        List<SampleNote>? sampleNotes, string? noteId, DateTime? day, string? lastNote, bool create)
    {
        client = sync;
        token = cancellation;
        samples = sampleNotes;
        if (samples != null)
        {
            Refresh.Visibility = Library.Visibility = Visibility.Collapsed;
            TrashPrompt.Text = L10n.Get("DeleteSampleNote");
        }
        filterDay = day;
        if (day is { } date)
        {
            DayFilter.Visibility = Visibility.Visible;
            FilterLabel.Text = L10n.FormatDueDate("NotesModifiedOn", date);
            ToolTipService.SetToolTip(FilterDate, FilterLabel.Text);
        }
        showingEditor = noteId != null;
        UpdateLayout();
        ArrangePanes();
        await LoadAsync(noteId ?? (day == null ? lastNote : null), create);
        if (samples != null || token.IsCancellationRequested || scope == null) return;
        SetSyncInterval(minutes);
        refreshTimer.Start();
        await PullAsync();
    }

    internal void SetSyncInterval(long minutes) =>
        refreshTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 60));

    internal void ApplyAppearance(bool apple)
    {
        Sidebar.Visibility = apple ? Visibility.Visible : Visibility.Collapsed;
        Add.CornerRadius = new CornerRadius(apple ? 18 : 8);
        Add.Style = apple ? (Style)Resources["AppleAgendaAddStyle"] : (Style)Application.Current.Resources["AccentButtonStyle"];
    }

    private void ArrangePanes()
    {
        var sizes = PaneSizing.Notes(ActualWidth);
        var editorOnly = sizes.Compact && showingEditor;
        Panes.ColumnDefinitions[0].Width = new GridLength(editorOnly ? 0 : sizes.List, GridUnitType.Star);
        Panes.ColumnDefinitions[1].Width = new GridLength(sizes.Compact && !showingEditor ? 0 : sizes.Details, GridUnitType.Star);
        Browser.Visibility = editorOnly ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = sizes.Compact && !showingEditor ? Visibility.Collapsed : Visibility.Visible;
        Back.Visibility = sizes.Compact ? Visibility.Visible : Visibility.Collapsed;
        if (Editor.Visibility == Visibility.Visible && selectionPending)
            _ = SelectAsync(Items.SelectedItem as NoteIndexEntry);
    }

    internal async Task<bool> FinishEditAsync(bool save)
    {
        if (writing || token.IsCancellationRequested) return false;
        if (save)
        {
            if (!CanSave) return false;
            await WriteAsync(false);
        }
        else await DiscardAsync();
        return !token.IsCancellationRequested && !HasPendingChanges;
    }

    private void SidebarClicked(object sender, RoutedEventArgs e) => ToggleSidebar?.Invoke();

    private void ShowDayClicked(object sender, RoutedEventArgs e)
    {
        var date = ReferenceEquals(sender, FilterDate) ? filterDay : (Items.SelectedItem as NoteIndexEntry)?.LocalTime;
        if (date.HasValue) ShowCalendar?.Invoke(new DateTimeOffset(date.Value.Date));
    }

    private async void ClearDayClicked(object sender, RoutedEventArgs e)
    {
        filterDay = null;
        DayFilter.Visibility = Visibility.Collapsed;
        await LoadAsync();
    }

    private void RemindClicked(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is NoteIndexEntry item && item.Id == current?.Id)
            CreateReminder?.Invoke(item.DisplayTitle);
    }

    private void UpdateControls()
    {
        var dirty = Dirty;
        // Formatting and undo can change a note without raising TextChanged.
        // Keep the edited document visible if the window narrows.
        if (dirty) showingEditor = true;
        var browse = scope != null && !dirty && draft == null && !writing && trashTarget == null;
        Items.IsEnabled = Search.IsEnabled = Folders.IsEnabled = ClearDay.IsEnabled = browse;
        var summary = Items.SelectedItem as NoteIndexEntry;
        var hasNote = current != null && current.Id == summary?.Id;
        ModifiedDay.Visibility = hasNote && summary?.LocalTime is not null ? Visibility.Visible : Visibility.Collapsed;
        if (summary?.LocalTime is { } date)
        {
            ModifiedLabel.Text = L10n.DateLabel(date);
            var label = L10n.FormatDueDate("NotesModifiedOn", date);
            AutomationProperties.SetName(ModifiedDay, label);
            ToolTipService.SetToolTip(ModifiedDay, label);
        }
        Remind.Visibility = hasNote ? Visibility.Visible : Visibility.Collapsed;
        Remind.IsEnabled = browse && !selecting;
        Add.IsEnabled = browse && (Folders.SelectedItem as Folder)?.Editable == 1;
        Refresh.IsEnabled = browse && !pulling;
        Library.IsEnabled = browse && !pulling && !selecting;
        Versions.IsEnabled = current != null && !selecting && !writing && !pulling && (browse || conflict);
        Versions.Visibility = current == null || samples != null ? Visibility.Collapsed : Visibility.Visible;
        Progress.Visibility = writing || pulling ? Visibility.Visible : Visibility.Collapsed;
        Body.IsEnabled = current != null || draft != null;
        Body.Visibility = Footer.Visibility = Body.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        EmptyEditor.Visibility = !Body.IsEnabled && !selecting && !pulling ? Visibility.Visible : Visibility.Collapsed;
        Body.IsReadOnly = selecting || writing || previewOnly || (draft == null && current?.Editable != 1);
        Markers.IsHitTestVisible = !Body.IsReadOnly;
        Formatting.Visibility = draft != null || current?.Editable == 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFormatting();
        Back.IsEnabled = !writing;
        Save.Content = SaveLabel;
        Save.IsEnabled = !writing && !pulling && !selecting && dirty &&
            !string.IsNullOrWhiteSpace(Text);
        Discard.Visibility = dirty || draft != null || conflict ? Visibility.Visible : Visibility.Collapsed;
        Discard.IsEnabled = !writing;
        Delete.Visibility = draft == null && !previewOnly && current?.CanTrash == true ? Visibility.Visible : Visibility.Collapsed;
        Delete.IsEnabled = !selecting && !dirty && !writing && !pulling;
        Header.Text = current?.NeedsDocument == true ? L10n.Get("NotesNeedsDocument") :
            previewOnly || current?.Editable == 0 ? L10n.Get("NotesReadOnly") :
            draft != null ? L10n.Get("NotesNew") : current == null ? "" :
            Folders.Items.OfType<Folder>().FirstOrDefault(f => f.Id == current.Folder)?.Title ?? "";
    }

    private void Error(Exception ex)
    {
        if (token.IsCancellationRequested) return;
        Status.Text = ex is SyncException ? L10n.Error(ex) : L10n.Get("NotesError");
    }

    private async Task PullAsync()
    {
        if (pulling || writing || scope == null || samples != null || token.IsCancellationRequested) return;
        pulling = true;
        Status.Text = "";
        UpdateControls();
        try
        {
            await client.CallAsync("sync_notes", new { scope }, token);
            if (!token.IsCancellationRequested && !Dirty && draft == null) await LoadAsync();
        }
        catch (Exception ex) { Error(ex); }
        finally { pulling = false; UpdateControls(); }
    }

    private async Task LoadAsync(string? select = null, bool create = false)
    {
        if (token.IsCancellationRequested) return;
        var request = ++listRequest;
        try
        {
            var data = samples != null ? SampleListing(samples) :
                await client.CallAsync<Listing>("notes", new
                {
                    scope, folder = folderId, search = Search.Text, calendar_only = filterDay.HasValue
                }, token);
            if (request != listRequest || token.IsCancellationRequested || Dirty || draft != null || writing) return;
            scope = data.Scope;
            var folders = data.Folders;
            var byId = folders.ToDictionary(f => f.Id!);
            foreach (var folder in folders)
            {
                var seen = new HashSet<string>();
                var parent = folder.FolderId;
                while (parent != null && seen.Add(parent) && byId.TryGetValue(parent, out var ancestor))
                {
                    folder.Label = ancestor.Title + " / " + folder.Label;
                    parent = ancestor.FolderId;
                }
            }
            if (folderId != null && !byId.ContainsKey(folderId)) { folderId = null; await LoadAsync(); return; }
            folders.Insert(0, new Folder(null, L10n.Get("NotesAll"), null, 1));
            binding = true;
            Folders.ItemsSource = folders;
            Folders.SelectedItem = folders.First(f => f.Id == folderId);
            if (filterDay is { } date) data.Items.RemoveAll(note => note.LocalTime?.Date != date);
            var selectedId = select ?? SelectedId;
            Items.ItemsSource = data.Items;
            Empty.Visibility = data.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var target = data.Items.FirstOrDefault(i => i.Id == selectedId) ?? data.Items.FirstOrDefault();
            Items.SelectedItem = target;
            if (target != null && select != null) Items.ScrollIntoView(target);
            binding = false;
            if (create) NewNote();
            else await SelectAsync(target);
        }
        catch (Exception ex) { Error(ex); }
        finally { binding = false; UpdateControls(); }
    }

    private async Task SelectAsync(NoteIndexEntry? item)
    {
        var request = ++noteRequest;
        selectionPending = Editor.Visibility == Visibility.Collapsed && item is not null;
        if (selectionPending)
        {
            selecting = false;
            return;
        }
        selecting = true;
        UpdateControls();
        try
        {
            var note = item == null ? null : samples != null ? OpenSample(samples, item.Id) :
                await client.CallAsync<Note>("note", new { scope, id = item.Id }, token);
            if (request != noteRequest || token.IsCancellationRequested || Dirty || draft != null || writing) return;
            if (note == null) showingEditor = false;
            if (current?.Id != note?.Id || current?.Tag != note?.Tag || current?.Body != note?.Body ||
                current?.Editable != note?.Editable || current?.CanCheck != note?.CanCheck ||
                current?.NeedsDocument != note?.NeedsDocument ||
                current?.Folder != note?.Folder || (current != null && !current.Spans.SequenceEqual(note!.Spans))) Display(note);
            else ArrangePanes();
            if (note?.NeedsDocument == true)
            {
                try
                {
                    var fresh = await client.CallAsync<Note>("fetch_note", new { scope, id = note.Id }, token);
                    if (request == noteRequest && !token.IsCancellationRequested && draft == null) Display(fresh);
                }
                catch (Exception ex) { if (request == noteRequest) Error(ex); }
            }
        }
        catch (Exception ex)
        {
            if (request == noteRequest && !token.IsCancellationRequested) { Display(null); Error(ex); }
        }
        finally
        {
            if (request == noteRequest) { selecting = false; UpdateControls(); }
        }
    }

    private void Display(Note? note)
    {
        binding = true;
        try
        {
            current = note;
            conflict = false;
            replacing = false;
            undo.Clear();
            redo.Clear();
            // RichEdit applies its default font on first layout. Importing runs
            // earlier flattens title sizes and flags an untouched note as dirty.
            if ((note != null || draft != null) && Body.ActualWidth == 0)
            {
                Body.Visibility = Visibility.Visible;
                Body.UpdateLayout();
            }
            LoadDocument(note);
            if (!previewOnly && (draft != null || note?.Editable == 1)) snapshot = Capture();
            else snapshot = new("", [], null, 0, 0);
        }
        finally { binding = false; }
        UpdateControls();
        ArrangePanes();
    }

    private void FolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (binding || Folders.SelectedItem is not Folder folder) return;
        folderId = folder.Id;
        QueueSearch();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!binding) QueueSearch();
    }

    private void QueueSearch()
    {
        listRequest++;
        searchTimer.Stop();
        searchTimer.Start();
    }

    private async void NoteSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!binding && Items.SelectedItem is NoteIndexEntry item) await SelectAsync(item);
    }

    private void NoteClicked(object sender, ItemClickEventArgs e)
    {
        if (!ReferenceEquals(Items.SelectedItem, e.ClickedItem)) selectionPending = false;
        showingEditor = true;
        ArrangePanes();
    }

    private async void BackClicked(object sender, RoutedEventArgs e)
    {
        if (HasPendingChanges && (ConfirmLeave == null || !await ConfirmLeave())) return;
        if (token.IsCancellationRequested) return;
        showingEditor = false;
        ArrangePanes();
        if (draft != null) await DiscardAsync();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await PullAsync();

    private void AddClicked(object sender, RoutedEventArgs e) => NewNote();

    private void NewNote()
    {
        noteRequest++;
        selecting = selectionPending = false;
        draft = Guid.NewGuid().ToString("D");
        showingEditor = true;
        Items.SelectedItem = null;
        ArrangePanes();
        Display(null);
        Body.Focus(FocusState.Programmatic);
    }

    private void BodyChanged(object sender, RoutedEventArgs e)
    {
        if (binding || Body.IsReadOnly) return;
        RecordChange();
    }

    private void DiscardClicked(object sender, RoutedEventArgs e)
    {
        if (Dirty) { ConfirmAction(Discard, "DiscardChanges", async () => await DiscardAsync()); return; }
        _ = DiscardAsync();
    }

    private async Task DiscardAsync()
    {
        var reload = conflict;
        draft = null;
        Status.Text = "";
        Display(current);
        if (reload) await PullAsync();
        else await LoadAsync();
    }

    private async void SaveShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (Save.IsEnabled && trashTarget == null) await WriteAsync(false);
    }

    internal void NewShortcut()
    {
        if (Add.IsEnabled) NewNote();
    }

    internal void FindShortcut()
    {
        if (!Search.IsEnabled) return;
        showingEditor = false;
        ArrangePanes();
        Search.Focus(FocusState.Programmatic);
        Search.SelectAll();
    }

    private async void SaveClicked(object sender, RoutedEventArgs e) => await WriteAsync(false);

    private void TrashOpening(object sender, object args) { trashTarget = current; UpdateControls(); }
    private void TrashClosed(object sender, object args) { trashTarget = null; UpdateControls(); }

    private async void ConfirmDeleteClicked(object sender, RoutedEventArgs e)
    {
        var confirmed = trashTarget;
        Delete.Flyout.Hide();
        if (current != null && current == confirmed && !selecting && !Dirty) await WriteAsync(true);
    }

    private Listing SampleListing(List<SampleNote> notes)
    {
        var matches = notes.Where(note => (folderId == null || note.Folder == folderId) &&
            note.Text.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase));
        return new("demo", [new("work", L10n.Get("Work"), null, 1), new("personal", L10n.Get("Home"), null, 1)],
            matches.Select(note => note.Summary).ToList());
    }

    private static Note OpenSample(List<SampleNote> notes, string id)
    {
        var note = notes.First(item => item.Id == id);
        return new(id, note.Folder, note.Text, null, 1, true, false, note.Spans);
    }

    private string WriteSample(List<SampleNote> notes, bool delete)
    {
        var id = current?.Id ?? draft!;
        var changes = Capture();
        notes.RemoveAll(note => note.Id == id);
        if (!delete) notes.Insert(0, new(id, current?.Folder ?? folderId ?? "personal",
            changes.Text, DateTimeOffset.Now.ToUnixTimeMilliseconds(), changes.Spans));
        return id;
    }

    private async Task WriteAsync(bool delete)
    {
        if (writing || pulling) return;
        writing = true;
        Status.Text = "";
        UpdateControls();
        try
        {
            var id = samples != null ? WriteSample(samples, delete) :
                (await client.CallAsync(delete ? "delete_note" : "save_note", new
                {
                    scope, id = conflict ? null : current?.Id, tag = current?.Tag, draft_id = draft,
                    folder = folderId ?? "DefaultFolder-CloudKit",
                    changes = delete ? null : Changes(conflict ? null : current),
                    confirmed = delete, merge = !replacing && !conflict && !delete
                }, token)).Text("id");
            if (token.IsCancellationRequested) return;
            draft = null;
            Display(null);
            binding = true;
            if (!delete)
            {
                Search.Text = "";
                if (filterDay != DateTime.Today)
                {
                    filterDay = null;
                    DayFilter.Visibility = Visibility.Collapsed;
                }
            }
            binding = false;
            writing = false;
            await LoadAsync(delete ? null : id);
        }
        catch (Exception ex)
        {
            if (!delete && current != null && ex is SyncException { Code: "CONFLICT" })
            {
                conflict = true;
                draft ??= Guid.NewGuid().ToString("D");
            }
            Error(ex);
            if (conflict && current != null) await CompareConflictAsync();
        }
        finally { writing = false; UpdateControls(); }
    }
}
