using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Reminders.Core;
using Reminders.Windows.Services;
using Windows.System;

namespace Reminders.Windows;

public sealed partial class NotesView
{
    private NoteMarkup markup = new("", []);
    private ScrollViewer? bodyScroll;
    private bool positionsDirty;
    private readonly List<(int Line, FrameworkElement Element)> markers = [];
    private readonly Dictionary<NoteListKind, ToggleMenuFlyoutItem> listKinds = [];
    private readonly MenuFlyoutItem indent = new(), outdent = new(), toggle = new();

    private void InitializeLists()
    {
        Label(ListFormat, "NotesLists");
        Label(CheckFormat, "NotesChecklist");
        Label(LinkFormat, "NotesLink");
        foreach (var kind in Enum.GetValues<NoteListKind>())
        {
            var option = new ToggleMenuFlyoutItem { Text = L10n.Get("Notes" + kind) };
            option.Click += (_, _) => ChangeList(kind);
            ListMenu.Items.Add(option);
            listKinds.Add(kind, option);
        }
        ListMenu.Items.Add(new MenuFlyoutSeparator());
        indent.Text = L10n.Get("NotesIndent");
        outdent.Text = L10n.Get("NotesOutdent");
        toggle.Text = L10n.Get("NotesToggle");
        indent.Click += (_, _) => ChangeList(null, 1);
        outdent.Click += (_, _) => ChangeList(null, -1);
        toggle.Click += (_, _) => ToggleItem(SelectedLines().First);
        ListMenu.Items.Add(indent);
        ListMenu.Items.Add(outdent);
        ListMenu.Items.Add(toggle);
        Body.Loaded += (_, _) =>
        {
            if (bodyScroll != null) bodyScroll.ViewChanged -= BodyScrolled;
            bodyScroll = FindScrollViewer(Body);
            if (bodyScroll != null) bodyScroll.ViewChanged += BodyScrolled;
            positionsDirty = true;
        };
        Body.SizeChanged += (_, _) => positionsDirty = true;
        Body.LayoutUpdated += (_, _) => { if (!binding && positionsDirty) PositionMarkers(); };
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    private void BodyScrolled(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (!binding) PositionMarkers();
        else positionsDirty = true;
    }

    private (int First, int Last) SelectedLines()
    {
        var selection = Body.TextDocument.Selection;
        return (markup.Line(selection.StartPosition), markup.Line(Math.Max(selection.StartPosition, selection.EndPosition - 1)));
    }

    private void UpdateListCommands()
    {
        ListFormat.IsEnabled = CheckFormat.IsEnabled = LinkFormat.IsEnabled = !Body.IsReadOnly;
        var (first, last) = SelectedLines();
        var list = markup.Rows[first];
        foreach (var (kind, item) in listKinds)
            item.IsChecked = list?.Kind == kind && markup.Rows[first..(last + 1)].All(l => l?.Kind == kind);
        CheckFormat.IsChecked = listKinds[NoteListKind.Checklist].IsChecked;
        indent.IsEnabled = list is { Level: < 32 };
        outdent.IsEnabled = list is { Level: > 0 };
        toggle.IsEnabled = list?.Id != null;
        LinkFormat.IsChecked = LinkRange().Url != null;
    }

    private void ChecklistClicked(object sender, RoutedEventArgs e) => ChangeList(NoteListKind.Checklist);

    private void ChangeList(NoteListKind? kind, int delta = 0)
    {
        if (Body.IsReadOnly) return;
        RecordChange();
        var (first, last) = SelectedLines();
        bool clear = kind != null && markup.Rows[first..(last + 1)].All(l => l?.Kind == kind);
        for (int i = first; i <= last; i++)
        {
            var list = markup.Rows[i];
            if (kind == null)
            {
                if (list != null) markup.Rows[i] = list with { Level = Math.Clamp(list.Level + delta, 0, 32) };
            }
            else if (clear) markup.Rows[i] = null;
            else if (list?.Kind != kind) markup.Rows[i] = NoteMarkup.Create(kind.Value, list?.Level ?? 0);
        }
        if (first == 0 && markup.Rows[0] != null && HasTitle)
            Body.TextDocument.GetRange(0, markup.Starts.Length > 1 ? markup.Starts[1] : markup.Text.Length).CharacterFormat.Size = bodySize;
        CommitMarkup();
    }

    private void ToggleItem(int line)
    {
        if (Body.IsReadOnly || markup.Rows[line] is not { Id: not null } item) return;
        markup.Rows[line] = item with { Done = !item.Done };
        CommitMarkup();
    }

    private void CommitMarkup()
    {
        binding = true;
        try { RenderMarkup(false); }
        finally { binding = false; }
        RecordChange();
        Body.Focus(FocusState.Programmatic);
    }

    private void EditorKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Body.IsReadOnly) return;
        if (e.Key is VirtualKey.Z or VirtualKey.Y &&
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            Restore(e.Key == VirtualKey.Z);
            return;
        }
        if (e.Key is not (VirtualKey.Enter or VirtualKey.Back)) return;
        e.Handled = ExitList(e.Key);
    }

    private bool ExitList(VirtualKey key)
    {
        var selection = Body.TextDocument.Selection;
        if (selection.StartPosition != selection.EndPosition) return false;
        var line = markup.Line(selection.StartPosition);
        int start = markup.Starts[line];
        if (markup.Rows[line] is not { } list || selection.StartPosition != start) return false;
        if (key == VirtualKey.Enter && start < markup.Text.Length && markup.Text[start] != '\n') return false;
        ChangeList(list.Kind);
        return true;
    }

    // Reserve room for real, clickable checkboxes. The gutter follows RichEdit
    // coordinates through wrapping, scrolling, zoom and font size changes.
    private void RenderMarkup(bool loading)
    {
        var document = Body.TextDocument;
        if (loading || markers.Count > 0)
            document.GetRange(0, markup.Text.Length + 1).ParagraphFormat.SetIndents(0, 0, 0);
        markers.Clear();
        Markers.Children.Clear();
        var numbers = new int[33];
        for (int i = 0; i < markup.Rows.Length; i++)
        {
            var list = markup.Rows[i];
            if (list == null) { Array.Clear(numbers); continue; }
            int start = markup.Starts[i];
            var level = list.Level;
            Array.Clear(numbers, level + 1, 32 - level);
            if (list.Kind != NoteListKind.Number) numbers[level] = 0;
            var format = document.GetRange(start, start + (start < markup.Text.Length && char.IsHighSurrogate(markup.Text[start]) ? 2 : 1)).ParagraphFormat;
            var left = 28 + Math.Min(level, 8) * 12;
            format.SetIndents(0, left, 0);
            FrameworkElement marker;
            if (list.Id != null)
            {
                int line = i;
                var box = new CheckBox { IsChecked = list.Done, MinWidth = 0, Width = 30, MinHeight = 0, Height = 24, Padding = new(0), IsEnabled = draft != null || current?.Editable == 1 };
                LabelItem(box, line);
                box.Click += (_, _) => ToggleItem(line);
                marker = box;
            }
            else marker = new TextBlock
            {
                Text = list.Kind switch { NoteListKind.Number => $"{++numbers[level]}.", NoteListKind.Dash => "–", _ => "•" },
                FontSize = 16, TextAlignment = TextAlignment.Center, Width = 32, IsHitTestVisible = false
            };
            Markers.Children.Add(marker);
            markers.Add((i, marker));
            Canvas.SetLeft(marker, 14 + (left - 28) * 4.0 / 3);
        }
        PaintLinks();
        positionsDirty = true;
    }

    private void LabelItem(FrameworkElement element, int line)
    {
        int start = markup.Starts[line];
        int end = line + 1 < markup.Starts.Length ? markup.Starts[line + 1] - 1 : markup.Text.Length;
        AutomationProperties.SetName(element, start == end ? L10n.Get("NotesChecklist") : markup.Text[start..end]);
    }

    private void PositionMarkers()
    {
        if (Markers.ActualHeight == 0) return;
        positionsDirty = false;
        if (markers.Count == 0) return;
        var top = Body.Padding.Top + Body.BorderThickness.Top;
        var offset = bodyScroll?.VerticalOffset ?? 0;
        var clip = new global::Windows.Foundation.Rect(0, top, Markers.ActualWidth,
            Math.Max(0, Markers.ActualHeight - top - Body.Padding.Bottom - Body.BorderThickness.Bottom));
        if (Markers.Clip?.Rect != clip) Markers.Clip = new RectangleGeometry { Rect = clip };
        foreach (var (line, element) in markers)
        {
            if (line >= markup.Starts.Length) continue;
            var start = markup.Starts[line];
            Body.TextDocument.GetRange(start, start).GetRect(PointOptions.ClientCoordinates, out var rect, out _);
            double y = top - offset + rect.Y + (rect.Height - 24) / 2;
            var visible = y + 24 > top && y < clip.Bottom;
            element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible && Canvas.GetTop(element) != y) Canvas.SetTop(element, y);
        }
    }
}
