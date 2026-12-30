using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private bool _applyingAction;
    private readonly Queue<(string Action, string Token)> _actions = new();

    private void AlertInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) =>
        DispatcherQueue.TryEnqueue(() => HandleActivation(args));

    internal void HandleActivation(AppNotificationActivatedEventArgs? args)
    {
        if (args is not null && args.Arguments.TryGetValue("action", out var action)
            && args.Arguments.TryGetValue("token", out var token) && Guid.TryParseExact(token, "N", out _))
        {
            _actions.Enqueue((action, token));
            _ = DrainActionsAsync();
        }
        else ShowMainWindow();
    }

    private async Task DrainActionsAsync()
    {
        if (_applyingAction || _demo || _windowClosed || _accountBusy || !_sync.IsRunning || AuthGate.Visibility != Visibility.Collapsed) return;
        _applyingAction = true;
        try
        {
            while (_actions.TryDequeue(out var item))
            {
                var result = await _sync.CallAsync("notification_action", new { action = item.Action, token = item.Token });
                if (!result.Flag("applied")) continue;
                if (item.Action == "complete") await RefreshAllAsync();
            }
        }
        catch (Exception error)
        {
            ShowMainWindow();
            ShowInfo(L10n.Get("CouldntCompleteAction"), L10n.Error(error), InfoBarSeverity.Error);
        }
        finally { _applyingAction = false; }
    }
}
