using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private async void AppleNotes_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowNotesAsync(); }
        catch (Exception ex) { ShowInfo(L10n.Get("NotesTitle"), L10n.Error(ex), InfoBarSeverity.Error); }
    }

    private async Task ShowNotesAsync()
    {
        if (_dialogOpen || _demo || _sync.IsLocalDemo || _accountBusy || _savingDetail || AppTourActive ||
            AuthGate.Visibility != Visibility.Collapsed || !await ConfirmLeaveDetailAsync()) return;
        _dialogOpen = true;
        SizeChangedEventHandler? resize = null;
        using var lifetime = new CancellationTokenSource();
        try
        {
            var view = new NotesView();
            var dialog = new ContentDialog
            {
                Title = L10n.Get("NotesTitle"), XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                FlowDirection = Root.FlowDirection, Content = view, CloseButtonText = L10n.Get("Close")
            };
            dialog.Resources["ContentDialogMaxWidth"] = 1100d;
            dialog.Resources["ContentDialogMinWidth"] = 0d;
            void Resize()
            {
                view.Width = Math.Clamp(Root.ActualWidth - 110, 230, 1020);
                view.Height = Math.Clamp(Root.ActualHeight - 210, 240, 700);
                view.ArrangePanes();
            }
            resize = (_, _) => Resize();
            Root.SizeChanged += resize;
            Resize();
            dialog.Opened += async (_, _) => await view.StartAsync(_sync, _settings.Number("sync_minutes"), lifetime.Token);
            dialog.Closing += (_, args) => args.Cancel = !view.CanClose();
            await dialog.ShowAsync();
        }
        finally
        {
            lifetime.Cancel();
            if (resize != null) Root.SizeChanged -= resize;
            _dialogOpen = false;
        }
    }
}
