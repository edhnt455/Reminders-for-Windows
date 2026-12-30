using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private ScrollViewer ConflictComparison(ConflictItem conflict)
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(SettingsDescription(L10n.Get("ResolveConflictDescription")));
        var local = conflict.Local;
        var remote = conflict.Remote;
        string? Name(ReminderItem? item) => item is null ? null :
            _lists.FirstOrDefault(list => list.Id == item.ListId)?.Title ?? item.ListId;
        string? Schedule(ReminderItem? item) => DateTimeOffset.TryParse(item?.DueDate, out var date)
            ? date.LocalDateTime.ToString(item!.AllDay ? "D" : "f") : null;
        string? State(bool? value, string key) => value == true ? L10n.Get(key) : null;
        void Compare(string label, string? left, string? right, bool always = false)
        {
            if (!always && left == right) return;
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
            for (var index = 0; index < 2; index++)
            {
                var value = index == 0 ? left : right;
                var text = new TextBlock { Text = string.IsNullOrEmpty(value) ? "—" : value, TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true };
                Grid.SetColumn(text, index);
                grid.Children.Add(text);
            }
            panel.Children.Add(SettingsCard(L10n.Get(label), grid));
        }
        Compare("ResolveSyncConflict", L10n.Get("KeepThisPC"), L10n.Get("KeepICloud"), true);
        Compare("ReminderTitle", local?.Title, remote?.Title, true);
        Compare("DetailNotes/Header", local?.Description, remote?.Description);
        Compare("List", Name(local), Name(remote));
        Compare("DueDate", Schedule(local), Schedule(remote));
        Compare("Repeat", local?.Recurrence?.Label, remote?.Recurrence?.Label);
        Compare("Priority", local?.PriorityLabel, remote?.PriorityLabel);
        Compare("Flagged", State(local?.Flagged, "Flagged"), State(remote?.Flagged, "Flagged"));
        Compare("CompletedNavigationViewItem/Content", State(local?.Completed, "CompletedNavigationViewItem/Content"), State(remote?.Completed, "CompletedNavigationViewItem/Content"));
        Compare("DeletedNavigationViewItem/Content", State(local?.Deleted, "DeletedNavigationViewItem/Content"), State(remote?.Deleted, "DeletedNavigationViewItem/Content"));
        return new ScrollViewer { Content = panel, MaxHeight = Math.Clamp(Root.ActualHeight - 240, 150, 500) };
    }
}
