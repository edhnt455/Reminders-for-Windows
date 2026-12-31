using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private bool _savingDetail;
    private bool _detailTransition;
    private bool _allowWindowClose;
    private bool _windowClosed;
    private string? _draggedReminderId;
    private bool _draggedToAnotherList;

    private void ReminderList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var reminder = e.Items.OfType<ReminderItem>().FirstOrDefault();
        if (reminder is null) { e.Cancel = true; return; }
        _draggedReminderId = reminder.Id;
        _draggedToAnotherList = false;
        e.Data.SetText(reminder.Id);
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private async void ReminderList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        try
        {
            if (!_draggedToAnotherList && ReminderList.CanReorderItems) await SaveManualReminderOrderAsync();
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntSaveListOrder"), L10n.Error(error), InfoBarSeverity.Error); }
        finally { _draggedReminderId = null; _draggedToAnotherList = false; }
    }

    private async Task SaveManualReminderOrderAsync()
    {
        if (_view.Kind != NavKind.List || _sort != "manual") return;
        var listId = _view.Key;
        var visible = ReminderList.Items.OfType<ReminderItem>().Where(row => row.ListId == listId).Select(row => row.Id);
        var existing = _settings.ValueKind == JsonValueKind.Object && _settings.TryGetProperty("reminder_order", out var saved)
            && saved.ValueKind == JsonValueKind.Object && saved.TryGetProperty(listId, out var savedList)
            && savedList.ValueKind == JsonValueKind.Array
                ? savedList.EnumerateArray().Select(value => value.GetString() ?? "")
                : Enumerable.Empty<string>();
        var order = visible.Concat(existing).Concat(_reminders.Where(row => row.ListId == listId).Select(row => row.Id))
            .Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (_demo) { _demoReminderOrder[listId] = order; LoadDemoRows(); return; }
        var orders = _settings.ValueKind == JsonValueKind.Object && _settings.TryGetProperty("reminder_order", out var allOrders)
            ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(allOrders.GetRawText()) ?? []
            : [];
        orders[listId] = order;
        _settings = await _sync.CallAsync<JsonElement>("set_settings", new { reminder_order = orders });
    }

    private void ListDropTarget_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.Text) ? DataPackageOperation.Move : DataPackageOperation.None;
        e.Handled = true;
    }

    private async void ListDropTarget_Drop(object sender, DragEventArgs e)
    {
        var destination = sender switch
        {
            NavigationViewItem { Tag: string tag } when tag.StartsWith("list:", StringComparison.Ordinal) => tag[5..],
            ListViewItem { Tag: NavEntry { Kind: NavKind.List } entry } => entry.Key,
            _ => null
        };
        if (destination is null) return;
        e.Handled = true;
        try
        {
            var id = _draggedReminderId ?? await e.DataView.GetTextAsync();
            var reminder = _reminders.FirstOrDefault(row => row.Id == id) ?? _demoRows.FirstOrDefault(row => row.Id == id);
            if (reminder is null || reminder.ListId == destination) return;
            _draggedToAnotherList = true;
            if (_selected?.Id == id && _detailDirty && !await ConfirmLeaveDetailAsync()) return;
            if (_demo) { MoveDemoFamily(reminder, destination); LoadDemoRows(); }
            else await _sync.CallAsync("update_reminder", new { id, list_id = destination });
            await RefreshAllAsync();
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntSaveReminder"), L10n.Error(error), InfoBarSeverity.Error); }
    }

    private void RestoreReminderSelection()
    {
        _regrouping = true;
        try { ReminderList.SelectedItem = _reminders.FirstOrDefault(row => row.Id == _selected?.Id); }
        finally { _regrouping = false; }
    }

    private async Task<bool> ConfirmLeaveDetailAsync()
    {
        if (!_detailDirty || _selected is null) return true;
        if (_dialogOpen || _detailTransition || _savingDetail) return false;
        _detailTransition = true; _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = L10n.Get("SaveTaskChanges"),
                Content = L10n.Get("EditorUnsavedChangesWarning"), PrimaryButtonText = L10n.Get("SaveChanges"),
                SecondaryButtonText = L10n.Get("DiscardChanges"), CloseButtonText = L10n.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = SaveButton.IsEnabled
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.Primary) return await SaveDetailAsync();
            if (choice != ContentDialogResult.Secondary) return false;
            _detailDirty = false; return true;
        }
        catch (Exception error) { ShowInfo(L10n.Get("CouldntLeaveTask"), L10n.Error(error), InfoBarSeverity.Error); return false; }
        finally { _detailTransition = false; _dialogOpen = false; }
    }

    private async Task<bool> SaveDetailAsync()
    {
        if (_savingDetail) return false;
        if (_selected is not { } selected || !_detailDirty) return true;
        if (!SaveButton.IsEnabled) return false;
        var draft = CaptureDetailValues();
        var title = DetailTitle.Text.Trim(); var notes = DetailNotes.Text;
        var due = FormatDueDate(DetailDate.Date, DetailAllDay.IsOn, DetailTime.Time);
        var listId = DetailList.SelectedValue as string ?? selected.ListId;
        var allDay = DetailAllDay.IsOn; var flagged = DetailFlagged.IsOn;
        var priority = (DetailPriority.SelectedItem as ComboBoxItem)?.Tag is long value ? value : selected.Priority;
        var recurrence = DetailRepeatChoice.SelectedIndex <= 0 ? null : new RepeatSchedule { Frequency = DetailRepeatChoice.SelectedIndex, Interval = (long)DetailRepeatInterval.Value };
        var values = new Dictionary<string, object?> { ["title"] = title, ["description"] = notes, ["list_id"] = listId,
            ["due_date"] = due, ["all_day"] = allDay, ["flagged"] = flagged, ["priority"] = priority };
        if (DetailRepeatChoice.IsEnabled) values["recurrence"] = recurrence;
        var saved = false;
        _savingDetail = true; SaveButton.IsEnabled = false;
        DetailScroll.IsEnabled = false; ReminderList.IsEnabled = false; Navigation.IsEnabled = false;
        try
        {
            var patch = ReminderEditPatch.Build(selected.Id, _detailBaseline!, draft, values);
            if (_demo)
            {
                if (patch.ContainsKey("title")) selected.Title = title;
                if (patch.ContainsKey("description")) selected.Description = notes;
                if (patch.ContainsKey("list_id")) MoveDemoFamily(selected, listId);
                if (patch.ContainsKey("due_date")) { selected.DueDate = due; selected.AllDay = allDay; }
                if (patch.ContainsKey("flagged")) selected.Flagged = flagged;
                if (patch.ContainsKey("priority")) selected.Priority = priority;
                if (patch.ContainsKey("recurrence")) selected.Recurrence = recurrence;
            }
            else
            {
                await _sync.CallAsync("update_reminder", patch);
            }
            saved = true;
            if (ReferenceEquals(_selected, selected) && CaptureDetailValues() == draft) _detailDirty = false;
            await RefreshAllAsync(); return true;
        }
        catch (Exception error)
        {
            ShowInfo(saved ? L10n.Get("TaskSavedRefreshFailed") : L10n.Get("CouldntSaveReminder"), L10n.Error(error), InfoBarSeverity.Error);
            return saved;
        }
        finally
        {
            _savingDetail = false;
            DetailScroll.IsEnabled = true; ReminderList.IsEnabled = true; Navigation.IsEnabled = true;
            if (_detailDirty && _selected is not null) Detail_Changed(DetailTitle, EventArgs.Empty);
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowWindowClose || _syncDisposedForUpdate) return;
        var hideToTray = _uiPreferences.CloseToTray && _tray?.EnsureVisible() == true;
        if (!hideToTray && _quickWindow is not null) { args.Cancel = true; _quickWindow.ShowAndFocus(); return; }
        if (!hideToTray && !_detailDirty && !_savingDetail && !_dialogOpen && !_widgetWritePending && _notesView?.HasPendingChanges != true) return;

        args.Cancel = true;
        var hadDraft = _detailDirty;
        if (_savingDetail || _dialogOpen || !await ConfirmLeaveDetailAsync() || !await ConfirmLeaveNotesAsync()) return;
        if (hadDraft) ShowDetail(_selected);
        if (hideToTray && _tray?.EnsureVisible() == true)
        {
            sender.Hide();
            return;
        }
        if (_widgetWritePending) return;
        _allowWindowClose = true;
        Close();
    }
}
