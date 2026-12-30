using Microsoft.UI.Content;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Reminders.Windows.Services;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace Reminders.Windows;

public sealed partial class MainWindow
{
    private void OpenQuickAdd()
    {
        if (_windowClosed || _accountBusy || AuthGate.Visibility != Visibility.Collapsed || _dialogOpen || AppTourActive)
        {
            ShowMainWindow();
            return;
        }
        _quickWindow ??= new QuickAddWindow(this);
        _quickWindow.ShowAndFocus();
    }

    private sealed partial class QuickAddWindow : Window
    {
        private readonly MainWindow _owner;
        private readonly long _epoch;
        private readonly NewReminderForm _form;
        private readonly ScrollViewer _scroll = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly Button _save = new() { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        private readonly TextBlock _error = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        private bool _saving;
        private bool _focusPending;
        private bool _retryActivation;

        public QuickAddWindow(MainWindow owner)
        {
            _owner = owner;
            _epoch = owner._accountEpoch;
            _form = new NewReminderForm(owner, quick: true);
            Title = L10n.Get("NewReminder");
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsMaximizable = presenter.IsMinimizable = presenter.IsResizable = false;
            }
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "icon-v2.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
            var root = new Grid
            {
                RequestedTheme = owner.Root.RequestedTheme, FlowDirection = owner.Root.FlowDirection,
                Style = (Style)Application.Current.Resources["QuickReminderSurface"]
            };
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            var caption = new StackPanel { Orientation = Orientation.Horizontal, Height = 42, Spacing = 8,
                Padding = new Thickness(20, 2, 60, 0), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            caption.Children.Add(new Image { Width = 18, Height = 18, Source = new BitmapImage(new Uri("ms-appx:///Assets/icon-v2.png")) });
            caption.Children.Add(new TextBlock { Text = Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(caption);
            var editor = new StackPanel { Padding = new Thickness(20, 4, 20, 16), Spacing = 12 };
            _form.Title.TextWrapping = TextWrapping.NoWrap;
            _form.Title.CornerRadius = new CornerRadius(7);
            editor.Children.Add(_form.Title);
            editor.Children.Add(_form.Suggestion);
            var toolbar = new Grid { ColumnSpacing = 8 };
            toolbar.ColumnDefinitions.Add(new());
            for (var i = 0; i < 3; i++) toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var dateLabel = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var dateContent = new Grid { ColumnSpacing = 8 };
            dateContent.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            dateContent.ColumnDefinitions.Add(new());
            dateContent.Children.Add(new FontIcon { Glyph = "\uE787", FontSize = 16 });
            Grid.SetColumn(dateLabel, 1);
            dateContent.Children.Add(dateLabel);
            var dateButton = new ToggleButton { Content = dateContent, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            toolbar.Children.Add(dateButton);
            _form.Priority.Header = null;
            _form.Priority.Width = 116;
            ((ComboBoxItem)_form.Priority.Items[0]).Content = L10n.Get("Priority");
            Grid.SetColumn(_form.Priority, 1);
            toolbar.Children.Add(_form.Priority);
            var flag = AddToggle(toolbar, 2, "\uE7C1", L10n.Get("Flagged"));
            flag.Click += (_, _) => _form.Flagged.IsOn = flag.IsChecked == true;
            var notes = AddToggle(toolbar, 3, "\uE70B", L10n.Get("DetailNotes/Header"));
            _form.Notes.Header = null;
            AutomationProperties.SetName(_form.Notes, L10n.Get("DetailNotes/Header"));
            _form.Notes.Visibility = Visibility.Collapsed;
            notes.Click += (_, _) =>
            {
                _form.Notes.Visibility = notes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (notes.IsChecked == true) _form.Notes.Focus(FocusState.Programmatic);
            };
            editor.Children.Add(toolbar);
            var schedule = new Border { Child = _form.Schedule, Visibility = Visibility.Collapsed,
                Style = (Style)Application.Current.Resources["EditorSectionStyle"] };
            dateButton.Click += (_, _) =>
            {
                schedule.Visibility = dateButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (dateButton.IsChecked == true) _form.Scheduled.IsOn = true;
            };
            editor.Children.Add(schedule);
            editor.Children.Add(_form.Notes);
            editor.Children.Add(_error);
            content.Children.Add(editor);

            var footer = new Grid { Style = (Style)Application.Current.Resources["QuickReminderFooter"], ColumnSpacing = 12 };
            footer.ColumnDefinitions.Add(new());
            footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            _form.List.Header = null;
            _form.List.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(_form.List);
            var saveContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            saveContent.Children.Add(new TextBlock { Text = L10n.Get("AddReminder") });
            saveContent.Children.Add(new FontIcon { Glyph = "\uE751", FontSize = 14 });
            _save.Content = saveContent;
            AutomationProperties.SetName(_save, L10n.Get("AddReminder"));
            ToolTipService.SetToolTip(_save, L10n.Get("AddReminder") + " (Enter)");
            Grid.SetColumn(_save, 1);
            footer.Children.Add(_save);
            content.Children.Add(footer);
            _scroll.Content = content;
            root.Children.Add(_scroll);
            Content = root;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(caption);
            AppWindow.TitleBar.PreferredTheme = owner.Root.ActualTheme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;

            void Update()
            {
                _save.IsEnabled = !_saving && _form.IsValid;
                var label = _form.Scheduled.IsOn && _form.Date.Date is { } day
                    ? _form.AllDay.IsOn ? day.ToString("d") : day.Date.Add(_form.Time.Time).ToString("g")
                    : L10n.Get("DueDate");
                dateLabel.Text = label;
                AutomationProperties.SetName(dateButton, label);
                ToolTipService.SetToolTip(dateButton, label);
            }
            _form.Changed += Update;
            _save.Click += async (_, _) => await SubmitAsync();
            root.KeyDown += HandleKey;
            _form.Notes.PreviewKeyDown += async (_, e) =>
            {
                if (e.Key != VirtualKey.Enter || InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return;
                e.Handled = true;
                await SubmitAsync();
            };
            Update();
            Position(owner.Root.XamlRoot.RasterizationScale, 200, center: true);
            content.SizeChanged += (_, e) =>
            {
                if (content.XamlRoot is not null) Position(content.XamlRoot.RasterizationScale, e.NewSize.Height, center: false);
            };
            _form.Title.Loaded += (_, _) => QueueTitleFocus();
            Activated += (_, e) =>
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated) QueueTitleFocus();
            };
            Closed += (_, _) => owner._quickWindow = null;
        }

        private static ToggleButton AddToggle(Grid toolbar, int column, string glyph, string label)
        {
            var button = new ToggleButton { Width = 36, Height = 32, Padding = new Thickness(0), Content = new FontIcon { Glyph = glyph, FontSize = 16 } };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            Grid.SetColumn(button, column);
            toolbar.Children.Add(button);
            return button;
        }

        private void Position(double scale, double height, bool center)
        {
            var area = DisplayArea.GetFromWindowId(center ? _owner.AppWindow.Id : AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var width = Math.Min(area.Width - 32, (int)Math.Ceiling(496 * scale));
            var clientHeight = Math.Min(area.Height - 48, (int)Math.Ceiling(height * scale));
            // ResizeClient adds a system caption even when the content extends into it.
            // Use the measured non-client border so the footer sits at the bottom.
            var client = AppWindow.ClientSize;
            var outer = AppWindow.Size;
            if (client.Width != width || client.Height != clientHeight)
                AppWindow.Resize(new SizeInt32(width + outer.Width - client.Width, clientHeight + outer.Height - client.Height));
            var size = AppWindow.Size;
            var x = center ? area.X + (area.Width - size.Width) / 2 : AppWindow.Position.X;
            var y = center ? area.Y + (area.Height - size.Height) / 2 : AppWindow.Position.Y;
            AppWindow.Move(new PointInt32(x, Math.Max(area.Y, Math.Min(y, area.Y + area.Height - size.Height))));
        }

        public void ShowAndFocus()
        {
            _focusPending = true;
            Activate();
            _retryActivation = !DesktopIntegration.BringForward(WinRT.Interop.WindowNative.GetWindowHandle(this));
            QueueTitleFocus();
        }

        private void QueueTitleFocus()
        {
            // Let the activation message finish before assigning keyboard focus.
            if (_focusPending) DispatcherQueue.TryEnqueue(FocusTitle);
        }

        private void FocusTitle()
        {
            if (!_focusPending || !_form.Title.IsLoaded || _owner._quickWindow != this) return;
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (_retryActivation)
            {
                _retryActivation = false;
                DesktopIntegration.BringForward(handle);
            }
            // XAML can report a focused TextBox while the main window still receives keystrokes.
            var foreground = DesktopIntegration.IsForeground(handle);
            if (foreground && ContentIsland.GetByVisual(ElementCompositionPreview.GetElementVisual(_form.Title)) is { } island)
            {
                var input = InputFocusController.GetForIsland(island);
                if (!input.HasFocus) input.TrySetFocus();
            }
            if (_form.Title.Focus(FocusState.Keyboard))
            {
                _focusPending = !foreground;
                _form.Title.Select(_form.Title.Text.Length, 0);
            }
        }

        private async void HandleKey(object sender, KeyRoutedEventArgs e)
        {
            if (e.Handled || _form.List.IsDropDownOpen || _form.Priority.IsDropDownOpen || _form.Repeat.IsDropDownOpen || _form.Date.IsCalendarOpen) return;
            if (e.Key == VirtualKey.Escape && !_saving) { e.Handled = true; Close(); }
            else if (e.Key == VirtualKey.Enter && e.KeyStatus.WasKeyDown == false)
            {
                e.Handled = true;
                await SubmitAsync();
            }
        }

        private async Task SubmitAsync()
        {
            if (_saving || !_form.IsValid || _epoch != _owner._accountEpoch || _owner._accountBusy || _owner._windowClosed) return;
            _saving = true;
            _save.IsEnabled = false;
            _scroll.IsEnabled = false;
            try { await _owner.SaveNewReminderAsync(_form); }
            catch (Exception error)
            {
                if (_owner._quickWindow != this) return;
                _scroll.IsEnabled = true;
                _error.Text = L10n.Error(error);
                _error.Visibility = Visibility.Visible;
                _saving = false;
                _save.IsEnabled = _form.IsValid;
                return;
            }
            if (_owner._quickWindow == this) Close();
            if (_epoch != _owner._accountEpoch || _owner._windowClosed) return;
            try { await _owner.RefreshAllAsync(); }
            catch (Exception error) { _owner.ShowInfo(L10n.Get("AppTitle"), L10n.Error(error), InfoBarSeverity.Warning); }
        }
    }
}
