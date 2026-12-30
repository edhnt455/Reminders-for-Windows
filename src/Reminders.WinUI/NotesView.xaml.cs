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
    public sealed record Summary(string Id, string Title, string Snippet, long Modified)
    {
        public override string ToString() => Title + " " + Preview;
        public string Preview => (Modified is > 0 and < 253402300800000
            ? DateTimeOffset.FromUnixTimeMilliseconds(Modified).LocalDateTime.ToShortDateString() + "   " : "") + Snippet;
    }
    private sealed record Listing(string Scope, List<Folder> Folders, List<Summary> Items);
    private sealed record Note(string Id, string? Folder, string Body, string? Tag, int Editable,
        bool CanTrash, bool NeedsDocument, NoteSpan[] Spans, bool CanCheck = false);

    private readonly DispatcherTimer refreshTimer = new();
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private SyncClient client = null!;
    private CancellationToken token;
    private string? scope;
    private string? folderId;
    private Note? current, trashTarget;
    private bool selecting;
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
    private bool Compact => Width < 660;

    public NotesView()
    {
        InitializeComponent();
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

    internal async Task StartAsync(SyncClient sync, long minutes, CancellationToken cancellation)
    {
        client = sync;
        token = cancellation;
        await LoadAsync();
        if (token.IsCancellationRequested || scope == null) return;
        refreshTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 60));
        refreshTimer.Start();
        await PullAsync();
    }

    internal void ArrangePanes()
    {
        Panes.ColumnDefinitions[0].Width = Compact ? new GridLength(showingEditor ? 0 : 1, GridUnitType.Star) : new GridLength(280);
        Panes.ColumnDefinitions[1].Width = new GridLength(Compact && !showingEditor ? 0 : 1, GridUnitType.Star);
        Panes.ColumnSpacing = Compact ? 0 : 16;
        Browser.Visibility = Compact && showingEditor ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = Compact && !showingEditor ? Visibility.Collapsed : Visibility.Visible;
        Back.Visibility = Compact ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool CanClose()
    {
        if (writing) return false;
        if (!Dirty) return true;
        Status.Text = L10n.Get("SaveYourChangesFirst");
        return false;
    }

    private void UpdateControls()
    {
        var dirty = Dirty;
        var browse = scope != null && !dirty && draft == null && !writing && trashTarget == null;
        Items.IsEnabled = Search.IsEnabled = Folders.IsEnabled = browse;
        Add.IsEnabled = browse && (Folders.SelectedItem as Folder)?.Editable == 1;
        Refresh.IsEnabled = browse && !pulling;
        Progress.Visibility = writing || pulling ? Visibility.Visible : Visibility.Collapsed;
        Body.IsEnabled = current != null || draft != null;
        Body.IsReadOnly = selecting || writing || previewOnly || (draft == null && current?.Editable != 1);
        Markers.IsHitTestVisible = !Body.IsReadOnly;
        Formatting.Visibility = draft != null || current?.Editable == 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFormatting();
        Back.IsEnabled = !writing && !dirty;
        Save.Content = L10n.Get(conflict ? "NotesSaveCopy" : "Save");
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
        if (pulling || writing || scope == null || token.IsCancellationRequested) return;
        pulling = true;
        Status.Text = "";
        UpdateControls();
        try
        {
            await client.CallAsync("sync_notes", new { scope }, token);
            if (!Dirty && draft == null) await LoadAsync();
        }
        catch (Exception ex) { Error(ex); }
        finally { pulling = false; UpdateControls(); }
    }

    private async Task LoadAsync(string? select = null)
    {
        if (token.IsCancellationRequested) return;
        var request = ++listRequest;
        try
        {
            var data = await client.CallAsync<Listing>("notes", new { scope, folder = folderId, search = Search.Text }, token);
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
            Items.ItemsSource = data.Items;
            Empty.Visibility = data.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var target = data.Items.FirstOrDefault(i => i.Id == (select ?? current?.Id)) ?? data.Items.FirstOrDefault();
            Items.SelectedItem = target;
            binding = false;
            await SelectAsync(target);
        }
        catch (Exception ex) { Error(ex); }
        finally { binding = false; UpdateControls(); }
    }

    private async Task SelectAsync(Summary? item)
    {
        var request = ++noteRequest;
        selecting = true;
        UpdateControls();
        try
        {
            var note = item == null ? null : await client.CallAsync<Note>("note", new { scope, id = item.Id }, token);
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
            if (request == noteRequest) { Display(null); Error(ex); }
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
            undo.Clear();
            redo.Clear();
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
        if (!binding && Items.SelectedItem is Summary item) await SelectAsync(item);
    }

    private void NoteClicked(object sender, ItemClickEventArgs e)
    {
        showingEditor = true;
        ArrangePanes();
    }

    private void BackClicked(object sender, RoutedEventArgs e)
    {
        if (draft != null) DiscardClicked(sender, e);
        showingEditor = false;
        ArrangePanes();
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await PullAsync();

    private void AddClicked(object sender, RoutedEventArgs e) => NewNote();

    private void NewNote()
    {
        noteRequest++;
        selecting = false;
        draft = Guid.NewGuid().ToString("D");
        showingEditor = true;
        Items.SelectedItem = null;
        Display(null);
        Body.Focus(FocusState.Programmatic);
    }

    private void BodyChanged(object sender, RoutedEventArgs e)
    {
        if (!binding && !Body.IsReadOnly) RecordChange();
    }

    private async void DiscardClicked(object sender, RoutedEventArgs e)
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

    private void NewShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (Add.IsEnabled) NewNote();
    }

    private void FindShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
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

    private async Task WriteAsync(bool delete)
    {
        if (writing || pulling) return;
        writing = true;
        Status.Text = "";
        UpdateControls();
        try
        {
            var result = await client.CallAsync(delete ? "delete_note" : "save_note", new
            {
                scope, id = conflict ? null : current?.Id, tag = current?.Tag, draft_id = draft,
                folder = folderId ?? "DefaultFolder-CloudKit",
                changes = delete ? null : Changes(conflict ? null : current),
                confirmed = delete
            }, token);
            if (token.IsCancellationRequested) return;
            draft = null;
            Display(null);
            binding = true;
            if (!delete) Search.Text = "";
            binding = false;
            writing = false;
            await LoadAsync(delete ? null : result.Text("id"));
        }
        catch (Exception ex)
        {
            if (!delete && current != null && ex is SyncException { Code: "CONFLICT" })
            {
                conflict = true;
                draft ??= Guid.NewGuid().ToString("D");
            }
            Error(ex);
        }
        finally { writing = false; UpdateControls(); }
    }
}
