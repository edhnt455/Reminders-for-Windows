using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Reminders.Windows.Services;
using Windows.System;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private string? _undoToken;
    private List<(ReminderItem Row, bool Completed, bool Deleted)>? _demoUndo;

    private void InitializeTools()
    {
        ToolTipService.SetToolTip(ToolsButton, L10n.Get("MoreOptions"));
        AutomationProperties.SetName(ToolsButton, L10n.Get("MoreOptions"));
        InitializeCalendar();
        BulkAction.Text = L10n.Get("BulkEdit");
        InitializeBulkEditor();
        UndoAction.Text = L10n.Get("UndoEdit");
        var undo = new KeyboardAccelerator { Key = VirtualKey.Z, Modifiers = VirtualKeyModifiers.Control };
        undo.Invoked += (_, args) =>
        {
            if (IsNotes || !UndoAction.IsEnabled || _bulkEditing || _dialogOpen || _detailDirty || AuthGate.Visibility != Visibility.Collapsed) return;
            if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or Microsoft.UI.Xaml.Controls.PasswordBox or NumberBox or AutoSuggestBox) return;
            args.Handled = true;
            Undo_Click(this, new RoutedEventArgs());
        };
        Root.KeyboardAccelerators.Add(undo);
    }

    private void SetUndo(string? token)
    {
        _undoToken = token;
        if (token != "demo") _demoUndo = null;
        UndoAction.IsEnabled = !string.IsNullOrEmpty(token);
    }

    private async void Undo_Click(object sender, RoutedEventArgs args)
    {
        if (_undoToken is not { } token || _dialogOpen || _savingDetail || _accountBusy || !await ConfirmLeaveDetailAsync()) return;
        UndoAction.IsEnabled = false;
        try
        {
            if (_demo && _demoUndo is { } rows)
                foreach (var item in rows) { item.Row.Completed = item.Completed; item.Row.Deleted = item.Deleted; }
            else await _sync.CallAsync("undo_action", new { token });
            if (token == _undoToken) SetUndo(null);
            await RefreshAllAsync();
        }
        catch (Exception error)
        {
            SetUndo(null);
            ShowInfo(L10n.Get("CouldntCompleteAction"), L10n.Error(error), InfoBarSeverity.Warning);
        }
    }

    private async Task ApplyActionsAsync(ReminderItem[] rows, string action, string? listId = null, DateTimeOffset? date = null)
    {
        if (!_demo)
        {
            var epoch = _accountEpoch;
            var result = await _sync.CallAsync("batch_edit", new
            {
                ids = rows.Select(row => row.Id).ToArray(), action, list_id = listId, date = FormatDueDate(date, true, default)
            });
            if (epoch == _accountEpoch) SetUndo(result.Text("undo"));
            return;
        }

        var selectedIds = rows.Select(row => row.Id).ToHashSet();
        if (action == "move") rows = rows.Where(row => row.ParentId is null || !selectedIds.Contains(row.ParentId)).ToArray();
        var family = rows.SelectMany(row => DemoDescendants(row.Id).Prepend(row)).DistinctBy(r => r.Id).ToList();
        var snapshot = family.Select(row => (Row: row, row.Completed, row.Deleted)).ToList();
        try
        {
            foreach (var row in rows)
            {
                switch (action)
                {
                    case "complete": CompleteDemoFamily(row, true); row.Completed = true; break;
                    case "delete": foreach (var item in family) item.Deleted = true; break;
                    case "move": MoveDemoFamily(row, listId!); break;
                    case "flag": case "unflag": row.Flagged = action == "flag"; break;
                    case "schedule":
                        var time = DateTimeOffset.TryParse(row.DueDate, out var due) ? due.LocalDateTime.TimeOfDay : TimeSpan.Zero;
                        row.AllDay |= row.DueDate is null;
                        row.DueDate = FormatDueDate(date, row.AllDay, time);
                        break;
                }
            }
        }
        catch
        {
            foreach (var item in snapshot) item.Row.Completed = item.Completed;
            throw;
        }
        _demoUndo = snapshot;
        SetUndo(action is "complete" or "delete" ? "demo" : null);
    }

    private bool _bulkEditing;

    private void InitializeBulkEditor()
    {
        BulkHeading.Text = BulkOperation.PlaceholderText = L10n.Get("BulkEdit");
        BulkHint.Text = L10n.Get("BulkHint");
        AutomationProperties.SetName(BulkChoices, BulkHeading.Text);
        AutomationProperties.SetName(BulkPreview, L10n.Get("Reminders"));
        BulkSelectAll.Content = L10n.Get("SelectAll");
        BulkCancel.Content = L10n.Get("Cancel");
        BulkSave.Content = L10n.Get("SaveChanges");
        BulkDestination.PlaceholderText = L10n.Get("DetailList/PlaceholderText");
        AutomationProperties.SetName(BulkOperation, L10n.Get("BulkEdit"));
        AutomationProperties.SetName(BulkDestination, L10n.Get("List"));
        AutomationProperties.SetName(BulkDate, L10n.Get("DueDate"));
        foreach (var (action, label) in new[] { ("complete", "CompleteAction"), ("flag", "FlagAction"),
                     ("unflag", "UnflagAction"), ("move", "MoveToList"), ("schedule", "SetDueDate") })
        {
            BulkChoices.Items.Add(new RadioButton { Content = new TextBlock { Text = L10n.Get(label), TextWrapping = TextWrapping.Wrap } });
            BulkOperation.Items.Add(new ComboBoxItem { Tag = action, Content = L10n.Get(label) });
        }
    }

    private async void Bulk_Click(object sender, RoutedEventArgs args)
    {
        if (_bulkEditing || _dialogOpen || _savingDetail || _accountBusy || _completing.Count > 0
            || !await ConfirmLeaveDetailAsync()) return;
        if (!ReminderList.Items.OfType<ReminderItem>().Any(row => !row.Deleted && !row.Completed))
        {
            ShowInfo(L10n.Get("BulkEdit"), L10n.Get("NoMatchingReminders"), InfoBarSeverity.Informational);
            return;
        }
        ShowDetail(null);
        SetBulkEditing(true);
        BulkSelectAll.Focus(FocusState.Programmatic);
    }

    private void SetBulkEditing(bool active)
    {
        if (_bulkEditing == active) return;
        _regrouping = true;
        try
        {
            ReminderList.SelectedItem = null;
            _bulkEditing = active;
            ReminderList.SelectionMode = active ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single;
            UpdateReminderRowStyle();
            ReminderList.CanDragItems = !active;
            BulkEditor.Visibility = BulkSelectionBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            ReminderFooter.Visibility = AddButton.Visibility = ToolsButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            BulkChoices.SelectedIndex = BulkOperation.SelectedIndex = -1;
            BulkPreview.ItemsSource = null;
            BulkDestination.ItemsSource = active ? OrderedLists() : null;
            BulkDestination.SelectedIndex = -1;
            BulkDate.Date = null;
            UpdateCompletedControls();
        }
        finally { _regrouping = false; }
        UpdateRows();
        UpdatePaneLayout();
    }

    private void BulkCancel_Click(object sender, RoutedEventArgs args)
    {
        SetBulkEditing(false);
        ToolsButton.Focus(FocusState.Programmatic);
    }

    private void ReminderLayout_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || !_bulkEditing || _savingDetail || _dialogOpen
            || BulkOperation.IsDropDownOpen || BulkDestination.IsDropDownOpen || BulkDate.IsCalendarOpen) return;
        args.Handled = true;
        BulkCancel_Click(sender, args);
    }

    private void BulkSelectAll_Click(object sender, RoutedEventArgs args)
    {
        if (BulkSelectAll.IsChecked == true) ReminderList.SelectAll();
        else ReminderList.SelectedItems.Clear();
    }

    private string? BulkOperationName => (BulkOperation.SelectedItem as ComboBoxItem)?.Tag as string;

    private void BulkRemove_Click(object sender, RoutedEventArgs args)
    {
        if (_bulkEditing && !_savingDetail && sender is FrameworkElement { DataContext: ReminderItem row })
            ReminderList.SelectedItems.Remove(row);
    }

    private void BulkOptionChanged(object sender, object args)
    {
        // Both layouts edit the same operation, including across a window resize.
        if (ReferenceEquals(sender, BulkChoices)) BulkOperation.SelectedIndex = BulkChoices.SelectedIndex;
        else if (ReferenceEquals(sender, BulkOperation)) BulkChoices.SelectedIndex = BulkOperation.SelectedIndex;
        UpdateBulkEditor(selectionChanged: false);
    }

    private void UpdateBulkEditor(bool selectionChanged = true)
    {
        if (!_bulkEditing) return;
        var count = ReminderList.SelectedItems.Count;
        if (selectionChanged)
        {
            BulkReviewHeading.Text = BulkCount.Text = L10n.Format("BulkSelectedCount", count);
            BulkSelectAll.IsEnabled = ReminderList.Items.Count > 0;
            BulkSelectAll.IsChecked = count > 0 && count == ReminderList.Items.Count;
            BulkPreview.ItemsSource = ReminderList.SelectedItems.OfType<ReminderItem>().ToArray();
            BulkPreview.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BulkHint.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        var action = BulkOperationName;
        BulkDestination.Visibility = action == "move" ? Visibility.Visible : Visibility.Collapsed;
        BulkDate.Visibility = action == "schedule" ? Visibility.Visible : Visibility.Collapsed;
        BulkSave.IsEnabled = count > 0 && action is not null
            && (action != "move" || BulkDestination.SelectedValue is string)
            && (action != "schedule" || BulkDate.Date.HasValue);
    }

    private async void BulkSave_Click(object sender, RoutedEventArgs args)
    {
        if (!_bulkEditing || _savingDetail || _dialogOpen || _accountBusy || !BulkSave.IsEnabled
            || BulkOperationName is not { } action) return;
        var rows = ReminderList.SelectedItems.OfType<ReminderItem>().Where(row => !row.Deleted && !row.Completed).ToArray();
        if (rows.Length == 0) return;
        _savingDetail = true;
        Navigation.IsEnabled = false;
        var saved = false;
        try
        {
            await ApplyActionsAsync(rows, action, action == "move" ? BulkDestination.SelectedValue as string : null,
                action == "schedule" ? BulkDate.Date : null);
            saved = true;
            SetBulkEditing(false);
            await RefreshAllAsync();
        }
        catch (Exception error)
        {
            ShowInfo(L10n.Get(saved ? "ReminderSavedRefreshFailed" : "CouldntUpdateReminder"), L10n.Error(error), InfoBarSeverity.Error);
        }
        finally { _savingDetail = false; Navigation.IsEnabled = true; }
    }
}
