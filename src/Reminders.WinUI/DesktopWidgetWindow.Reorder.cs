using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Reminders.Windows.Services;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Reminders.Windows;

internal sealed partial class DesktopWidgetWindow
{
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Border _insertion = new()
    {
        Height = 2, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(1)
    };
    private List<string> _order = [];
    private Reorder? _reorder;
    public event Action<string, List<string>>? OrderChanged;

    // Let the row capture mouse presses before Button can turn a drag into a click.
    // Keyboard, touch, accessibility and the context menu retain native handling.
    private sealed class RowButton : Button
    {
        public Func<RowButton, PointerRoutedEventArgs, bool>? TryPress { get; set; }
        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            if (TryPress?.Invoke(this, e) != true) base.OnPointerPressed(e);
        }

        public Action InvokeClick { get; set; } = null!;
        public RowButton() => Click += (_, _) => InvokeClick();
    }

    private sealed class Grip : Grid
    {
        public Grip()
        {
            Width = 12;
            Height = 24;
            Background = new SolidColorBrush(Colors.Transparent);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(-8, 0, 0, 0);
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
            var dots = new SolidColorBrush();
            void UpdateColor() => dots.Color = ActualTheme == ElementTheme.Dark ? Colors.White : Colors.Black;
            UpdateColor();
            ActualThemeChanged += (_, _) => UpdateColor();
            for (var i = 0; i < 6; i++)
                Children.Add(new Border
                {
                    Width = 2, Height = 2, CornerRadius = new CornerRadius(1),
                    Background = dots,
                    Translation = new(i % 2 * 4 - 2, i / 2 * 4 - 4, 0)
                });
        }
    }

    private sealed class Reorder(Grid row, RowButton? button, Pointer pointer, Point start, Grid[] rows, double spacing)
    {
        public readonly Grid Row = row;
        public readonly RowButton? Button = button;
        public readonly Pointer Pointer = pointer;
        public readonly Point Start = start;
        public readonly Grid[] Rows = rows;
        public readonly double Step = row.ActualHeight + spacing;
        public readonly int From = Array.IndexOf(rows, row);
        public int To = Array.IndexOf(rows, row);
        public double Y = start.Y;
        public double Offset;
        public bool Moving;
        public bool RefreshPending;
    }

    private void EnableReorder(Grid row, string id, RowButton complete, RowButton edit)
    {
        row.Tag = id;
        row.Margin = new Thickness(-8, 0, 0, 0);
        row.Padding = new Thickness(8, row.Padding.Top, 0, row.Padding.Bottom);
        row.CornerRadius = new CornerRadius(7);
        var grip = new Grip { Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) } };
        var highlight = new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(35, 128, 128, 128)),
            CornerRadius = row.CornerRadius, IsHitTestVisible = false, Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) }
        };
        Grid.SetColumnSpan(highlight, 2);
        row.Children.Insert(0, highlight);
        row.Children.Add(grip);
        row.PointerEntered += (_, _) =>
        {
            if (_reorder is null) { grip.Opacity = 0.55; highlight.Opacity = 1; }
        };
        row.PointerExited += (_, _) =>
        {
            if (_reorder is not { Moving: true } || _reorder.Row != row) grip.Opacity = highlight.Opacity = 0;
        };
        grip.PointerEntered += (_, _) => grip.Opacity = 1;
        grip.PointerExited += (_, _) => grip.Opacity = 0.55;

        bool Press(RowButton? button, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(_scroll);
            if (_reorder != null || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
                !point.Properties.IsLeftButtonPressed || row.Parent is not StackPanel panel) return false;
            var rows = panel.Children.OfType<Grid>().ToArray();
            if (rows.Length < 2 || !row.CapturePointer(e.Pointer)) return false;
            (button ?? edit).Focus(FocusState.Pointer);
            _reorder = new(row, button, e.Pointer, point.Position, rows, panel.Spacing)
            {
                Offset = _scroll.VerticalOffset
            };
            e.Handled = true;
            return true;
        }

        complete.TryPress = edit.TryPress = Press;
        row.PointerPressed += (_, e) => Press(null, e);
        row.PointerMoved += (_, e) =>
        {
            if (_reorder is not { } drag || drag.Row != row || drag.Pointer.PointerId != e.Pointer.PointerId) return;
            var p = e.GetCurrentPoint(_scroll).Position;
            drag.Y = p.Y;
            if (!drag.Moving)
            {
                var threshold = drag.Button == null ? 1 : 5;
                if (Math.Abs(p.Y - drag.Start.Y) < threshold && Math.Abs(p.X - drag.Start.X) < threshold) return;
                drag.Moving = true;
                grip.Opacity = 1;
                Canvas.SetZIndex(row, 1);
                row.Background = new SolidColorBrush(_root.ActualTheme == ElementTheme.Dark
                    ? ColorHelper.FromArgb(245, 48, 48, 50) : ColorHelper.FromArgb(245, 255, 255, 255));
                row.Shadow = new ThemeShadow();
                row.Translation = new(0, 0, 12);
                var settings = new UISettings();
                _insertion.Background = new SolidColorBrush(settings.GetColorValue(
                    _root.ActualTheme == ElementTheme.Dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1));
                if (settings.AnimationsEnabled)
                    foreach (var other in drag.Rows)
                        if (other != row) other.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
                _edgeScroll.Start();
            }
            UpdateReorder();
        };
        row.PointerReleased += (_, e) =>
        {
            if (_reorder is not { } drag || drag.Row != row || drag.Pointer.PointerId != e.Pointer.PointerId) return;
            e.Handled = true;
            var button = drag.Button;
            var click = !drag.Moving && button != null && new Rect(0, 0, button.ActualWidth, button.ActualHeight)
                .Contains(e.GetCurrentPoint(button).Position);
            FinishReorder(true);
            if (click) button!.InvokeClick();
        };
        void Cancel(object sender, PointerRoutedEventArgs e)
        {
            if (_reorder?.Row == row && _reorder.Pointer.PointerId == e.Pointer.PointerId) FinishReorder(false);
        }
        row.PointerCanceled += Cancel;
        row.PointerCaptureLost += Cancel;
    }

    private void UpdateReorder()
    {
        if (_reorder is not { Moving: true } drag) return;
        var dy = drag.Y - drag.Start.Y + _scroll.VerticalOffset - drag.Offset;
        dy = Math.Clamp(dy, -drag.From * drag.Step, (drag.Rows.Length - 1 - drag.From) * drag.Step);
        drag.Row.Translation = new(0, (float)dy, 12);
        drag.To = drag.From + (int)Math.Round(dy / drag.Step);
        for (var i = 0; i < drag.Rows.Length; i++)
        {
            if (i == drag.From) continue;
            var shift = i > drag.From && i <= drag.To ? -drag.Step :
                i < drag.From && i >= drag.To ? drag.Step : 0;
            drag.Rows[i].Translation = new(0, (float)shift, 0);
        }
        var line = GroupTop(drag) + drag.To * drag.Step;
        _insertion.Visibility = line >= 0 && line < _scroll.ActualHeight && drag.To != drag.From
            ? Visibility.Visible : Visibility.Collapsed;
        _insertion.Translation = new(0, (float)line, 0);
    }

    private double GroupTop(Reorder drag) => drag.Rows[0].ActualOffset.Y
        + ((StackPanel)drag.Row.Parent).TransformToVisual(_scroll).TransformPoint(default).Y;

    private void ScrollDuringReorder()
    {
        if (_reorder is not { Moving: true } drag) return;
        var top = GroupTop(drag);
        var bottom = top + (drag.Rows.Length - 1) * drag.Step + drag.Row.ActualHeight;
        var delta = drag.Y < 24 ? Math.Clamp(top, -6, 0) :
            drag.Y > _scroll.ActualHeight - 24 ? Math.Clamp(bottom - _scroll.ActualHeight, 0, 6) : 0;
        if (delta == 0) return;
        var offset = Math.Clamp(_scroll.VerticalOffset + delta, 0, _scroll.ScrollableHeight);
        if (offset != _scroll.VerticalOffset) _scroll.ChangeView(null, offset, null, true);
    }

    private void FinishReorder(bool commit, bool redraw = true)
    {
        if (_reorder is not { } drag) return;
        _reorder = null;
        _edgeScroll.Stop();
        _insertion.Visibility = Visibility.Collapsed;
        drag.Row.ReleasePointerCapture(drag.Pointer);
        if (commit && drag.Moving && drag.From != drag.To && _loadedSelection is { } view)
        {
            _order = WidgetOrder.Move(_order, _rows.Select(r => r.Id),
                drag.Rows.Select(row => (string)row.Tag).ToList(), drag.From, drag.To);
            OrderChanged?.Invoke(view, _order);
        }
        if (redraw && (drag.Moving || drag.RefreshPending)) RenderRows();
    }
}
