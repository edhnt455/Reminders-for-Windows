using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Reminders.Windows.Services;
using Windows.System;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private bool _updatingLayout;
    private double? _dragOriginalFraction;
    private double _paneDragDelta;
    private bool _draggingPane;

    private void ReminderLayout_SizeChanged(object sender, SizeChangedEventArgs args) => UpdatePaneLayout();

    private void TitleLayoutChanged(object sender, SizeChangedEventArgs args)
    {
        if (HeaderButtons is null || ReminderHeader.ActualWidth <= 0) return;
        // Viewbox measures the unscaled title. Give long names the whole row before
        // falling back to ellipsis at body text size, even with the Apple toolbar.
        var scale = 14 / ViewTitle.FontSize;
        ViewTitle.MaxWidth = ReminderHeader.ActualWidth / scale;
        var available = ReminderHeader.ActualWidth - HeaderButtons.ActualWidth - ReminderHeader.ColumnSpacing;
        var stack = (IsAppleStyle && ReminderHeader.ActualWidth < 440) || ViewTitle.ActualWidth * scale > available;
        Grid.SetColumnSpan(TitleSlot, stack ? 2 : 1);
        ReminderHeader.RowSpacing = stack ? 6 : 0;
        Grid.SetRow(HeaderButtons, stack ? 1 : 0);
    }

    private void UpdatePaneLayout()
    {
        if (_updatingLayout || IsNotes || DetailsHost is null || ReminderLayout.ActualWidth <= 0) return;
        _updatingLayout = true;
        try
        {
            var sizes = PaneSizing.Calculate(ReminderLayout.ActualWidth, IsCalendar ? .43 : GetLayoutFraction(_uiPreferences.DetailPaneFraction),
                detailSelected: _selected is not null && !_draggingPane);
            if (_bulkEditing && sizes.Details == 0) sizes = PaneSizing.Calculate(ReminderLayout.ActualWidth, null);
            // Star columns can shrink during measure; fixed pixel columns keep the
            // parent's desired width too large to deliver a smaller SizeChanged.
            ReminderColumn.Width = new GridLength(sizes.Compact ? 1 : sizes.List, GridUnitType.Star);
            SplitterColumn.Width = new GridLength(sizes.Compact ? 0 : PaneSizing.DividerWidth);
            DetailsColumn.Width = new GridLength(sizes.Compact ? 0 : sizes.Details, sizes.Compact || sizes.Details == 0 ? GridUnitType.Pixel : GridUnitType.Star);
            Grid.SetColumn(DetailsHost, sizes.Compact ? 0 : 2);
            ReminderHost.MaxWidth = sizes.List;
            DetailsHost.MaxWidth = sizes.Details;
            var showList = !sizes.Compact || _selected is null;
            ReminderHost.Visibility = !IsCalendar && showList ? Visibility.Visible : Visibility.Collapsed;
            DetailsHost.Visibility = !_bulkEditing && (sizes.Compact || IsCalendar ? _selected is not null : sizes.Details > 0) ? Visibility.Visible : Visibility.Collapsed;
            CalendarMonth.Visibility = IsCalendar && showList ? Visibility.Visible : Visibility.Collapsed;
            CalendarAgenda.Visibility = IsCalendar && _selected is null ? Visibility.Visible : Visibility.Collapsed;
            if (IsCalendar)
            {
                var showLegend = !sizes.Compact && NotesAvailable;
                var heights = PaneSizing.CalendarHeights(sizes, ReminderLayout.ActualHeight, showLegend);
                CalendarHeader.MinHeight = sizes.Compact ? 48 : 64;
                AgendaHeader.MinHeight = sizes.Compact ? 60 : 76;
                CalendarLegend.Visibility = showLegend ? Visibility.Visible : Visibility.Collapsed;
                MonthFrame.Height = heights.Month;
                Grid.SetColumn(CalendarAgenda, sizes.Compact ? 0 : 2);
                Grid.SetRow(CalendarAgenda, sizes.Compact ? 1 : 0);
                CalendarAgenda.Height = sizes.Compact ? heights.Agenda : double.NaN;
            }
            if (_bulkEditing)
            {
                var below = sizes.Compact;
                var compactOptions = below || ReminderLayout.ActualHeight < 480;
                Grid.SetColumn(BulkEditor, below ? 0 : 2);
                Grid.SetRow(BulkEditor, below ? 1 : 0);
                BulkEditor.RowSpacing = below ? 6 : 12;
                BulkOptionsScroll.MaxHeight = Math.Max(48, below ? ReminderLayout.ActualHeight * .45 - 84 : ReminderLayout.ActualHeight - 170);
                BulkHeading.Visibility = below ? Visibility.Collapsed : Visibility.Visible;
                BulkReview.Visibility = below ? Visibility.Collapsed : Visibility.Visible;
                BulkActionCard.Visibility = compactOptions ? Visibility.Collapsed : Visibility.Visible;
                BulkOperation.Visibility = compactOptions ? Visibility.Visible : Visibility.Collapsed;
            }
            PaneDivider.Visibility = sizes.Compact || IsCalendar ? Visibility.Collapsed : Visibility.Visible;
            ApplePaneSeparator.Visibility = IsAppleStyle && !sizes.Compact && sizes.Details > 0
                ? Visibility.Visible : Visibility.Collapsed;
            if (!IsCalendar && _selected is null && DetailsHost.Visibility == Visibility.Visible)
                ShowOverview();
            AddLabel.Visibility = IsAppleStyle || sizes.List < 400 ? Visibility.Collapsed : Visibility.Visible;
            ArrangeReminderHeader(sizes.List);
            ArrangeDetailPair(DetailDateTime, DetailTime);
            ArrangeDetailPair(DetailRecurrence, DetailRepeatInterval);
            ArrangeDetailPair(DetailOptions, DetailFlagged);
        }
        finally { _updatingLayout = false; }
    }

    private void ArrangeReminderHeader(double width)
    {
        AppleShowCompleted.MaxWidth = Math.Max(100, width * 0.55);
    }

    private double? GetLayoutFraction(double? preference)
    {
        // Leave about two thirds of the content width for the list when space allows.
        var available = ReminderLayout.ActualWidth - PaneSizing.DividerWidth;
        return preference is null && available >= PaneSizing.MinimumWidth * 2
            ? Math.Clamp(available * (IsAppleStyle ? .35 : .38), PaneSizing.MinimumWidth, 460) / available
            : preference;
    }

    private void ArrangeDetailPair(Grid grid, FrameworkElement second, double? minimumPairWidth = null)
    {
        // Two equal columns must each fit the native time picker's 242-DIP minimum.
        var stacked = minimumPairWidth is double width
            ? grid.ActualWidth < width
            : IsAppleStyle || grid.ActualWidth < 500;
        var paired = second.Visibility == Visibility.Visible;
        grid.ColumnDefinitions[1].Width = new GridLength(stacked || !paired ? 0 : 1, stacked || !paired ? GridUnitType.Pixel : GridUnitType.Star);
        grid.RowSpacing = stacked && paired ? 10 : 0;
        Grid.SetColumn(second, stacked ? 0 : 1);
        Grid.SetRow(second, stacked ? 1 : 0);
    }

    private void EditorPair_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is Grid grid && grid.Children.Count == 2 && grid.Children[1] is FrameworkElement second)
            ArrangeDetailPair(grid, second);
    }

    private void ResizeDetails(double delta)
    {
        _uiPreferences.DetailPaneFraction = PaneSizing.Resize(ReminderLayout.ActualWidth, GetLayoutFraction(_uiPreferences.DetailPaneFraction), delta);
        UpdatePaneLayout();
    }

    private void PaneDivider_DragStarted(object sender, DragStartedEventArgs args)
    {
        _dragOriginalFraction = _uiPreferences.DetailPaneFraction;
        _paneDragDelta = 0;
        _draggingPane = true;
    }
    private void PaneDivider_DragDelta(object sender, DragDeltaEventArgs args)
    {
        // Accumulate from the original split so the pointer can reach an edge
        // past a minimum-width stop without hiding the captured thumb mid-drag.
        _paneDragDelta += args.HorizontalChange;
        _uiPreferences.DetailPaneFraction = _paneDragDelta == 0 ? _dragOriginalFraction
            : PaneSizing.Resize(ReminderLayout.ActualWidth, GetLayoutFraction(_dragOriginalFraction), _paneDragDelta);
        UpdatePaneLayout();
    }
    private void PaneDivider_DragCompleted(object sender, DragCompletedEventArgs args)
    {
        _draggingPane = false;
        if (args.Canceled)
        {
            _uiPreferences.DetailPaneFraction = _dragOriginalFraction;
        }
        else SaveUiPreferences();
        UpdatePaneLayout();
    }

    private void PaneDivider_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Left or VirtualKey.Right)
        {
            var towardLeadingEdge = args.Key == (Root.FlowDirection == FlowDirection.RightToLeft ? VirtualKey.Right : VirtualKey.Left);
            ResizeDetails(towardLeadingEdge ? -24 : 24);
            SaveUiPreferences(); args.Handled = true;
        }
        else if (args.Key == VirtualKey.Home) { UseAutomaticPaneSizing(); args.Handled = true; }
    }

    private void UseAutomaticPaneSizing()
    {
        _uiPreferences.DetailPaneFraction = null;
        SaveUiPreferences(); UpdatePaneLayout();
    }
    private void AutomaticPaneSizing_Click(object sender, RoutedEventArgs args) => UseAutomaticPaneSizing();
    private void PaneDivider_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args) { UseAutomaticPaneSizing(); args.Handled = true; }
    private async void BackToReminders_Click(object sender, RoutedEventArgs args)
    {
        if (_savingDetail || !await ConfirmLeaveDetailAsync()) return;
        _regrouping = true;
        try { ReminderList.SelectedItem = null; }
        finally { _regrouping = false; }
        ShowDetail(null);
    }
}
