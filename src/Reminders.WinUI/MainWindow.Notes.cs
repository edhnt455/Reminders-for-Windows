using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private bool IsNotes => _view is { Kind: NavKind.Smart, Key: "notes" };
    private bool NotesAvailable => !_windowClosed && !_accountBusy && AuthGate.Visibility == Visibility.Collapsed &&
        (_demo || (_sync.IsRunning && !_sync.IsLocalDemo));
    private NotesView? _notesView;
    private CancellationTokenSource? _notesLifetime;
    private List<SampleNote>? _sampleNotes;
    private string? _lastNoteId;

    private async Task OpenNotesAsync(string? id, DateTime? day, bool create)
    {
        _plannerLoads.Invalidate();
        try
        {
            var view = new NotesView { ConfirmLeave = ConfirmLeaveNotesAsync };
            _notesLifetime = new();
            _notesView = view;
            view.ToggleSidebar += () => ApplePane_Click(this, new RoutedEventArgs());
            view.CreateReminder += async title => await ShowNewReminderAsync(initialTitle: title);
            view.ShowCalendar += async date => await GoToCalendarAsync(date);
            NotesHost.Child = view;
            NotesHost.Visibility = Visibility.Visible;
            view.ApplyAppearance(IsAppleStyle);
            await view.StartAsync(_sync, _settings.Number("sync_minutes"), _notesLifetime.Token,
                _sampleNotes, id, day, _lastNoteId, create);
        }
        catch (Exception error)
        {
            if (!IsNotes || _windowClosed) return;
            ShowInfo(L10n.Get("NotesTitle"), L10n.Error(error), InfoBarSeverity.Error);
        }
    }

    private void CloseNotes()
    {
        if (_notesView is { } view) _lastNoteId = view.SelectedId;
        _notesLifetime?.Cancel();
        _notesLifetime?.Dispose();
        _notesLifetime = null;
        _notesView = null;
        NotesHost.Child = null;
        NotesHost.Visibility = Visibility.Collapsed;
        InvalidateNoteIndex();
    }

    private async Task<bool> ConfirmLeaveNotesAsync()
    {
        if (_notesView is not { } view || !view.HasPendingChanges) return true;
        if (_dialogOpen || _detailTransition || view.Writing) return false;
        _detailTransition = _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, FlowDirection = Root.FlowDirection,
                Title = L10n.Get("NotesSavePrompt"), PrimaryButtonText = view.SaveLabel,
                SecondaryButtonText = L10n.Get("DiscardChanges"), CloseButtonText = L10n.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = view.CanSave
            };
            var result = await dialog.ShowAsync();
            if (view != _notesView || _windowClosed || result == ContentDialogResult.None) return false;
            return await view.FinishEditAsync(save: result == ContentDialogResult.Primary);
        }
        catch (Exception error)
        {
            ShowInfo(L10n.Get("NotesTitle"), L10n.Error(error), InfoBarSeverity.Error);
            return false;
        }
        finally { _detailTransition = _dialogOpen = false; }
    }

    private Task GoToNotesAsync(string? id = null, DateTimeOffset? day = null, bool create = false) =>
        SelectViewAsync(new(L10n.Get("NotesTitle"), "", NavKind.Smart, "notes"), id, day, create);

    private async void NewNote_Click(object sender, RoutedEventArgs args) => await GoToNotesAsync(create: true);

    private async void RecentNotes_Click(object sender, RoutedEventArgs args) => await GoToNotesAsync();

    private async void DayNotes_Click(object sender, RoutedEventArgs args) =>
        await GoToNotesAsync(day: _calendarDay);

    private async void NotePreview_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: NoteIndexEntry note })
            await GoToNotesAsync(note.Id, IsCalendar ? _calendarDay : null);
    }
}
