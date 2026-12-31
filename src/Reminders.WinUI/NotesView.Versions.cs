using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Reminders.Core;
using Reminders.Windows.Services;

namespace Reminders.Windows;

public sealed partial class NotesView
{
    public sealed record VersionEntry(long Seq, string Id, string Title, long Captured, string Source)
    {
        public string Label => $"{DateTimeOffset.FromUnixTimeMilliseconds(Captured).LocalDateTime:g} · " +
            L10n.Get(Source switch { "save" => "Save", "delete" => "Delete", _ => "NotesSyncSource" }) + " · " + Title;
    }

    private sealed record VersionContent(string Body, NoteSpan[] Spans);
    private bool replacing;

    private static Button ActionButton(string key) => new()
    {
        Content = new TextBlock { Text = L10n.Get(key), TextWrapping = TextWrapping.Wrap },
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    internal static void ConfirmAction(Button anchor, string key, Action action)
    {
        var button = ActionButton(key);
        var flyout = new Flyout { Content = button };
        button.Click += (_, _) => { flyout.Hide(); action(); };
        flyout.ShowAt(anchor);
    }

    private Flyout ShowPanel(FrameworkElement anchor, StackPanel panel)
    {
        var flyout = new Flyout
        {
            Content = new ScrollViewer
            {
                Content = panel, Width = Math.Clamp(ActualWidth - 56, 160, 400),
                MaxHeight = Math.Clamp(ActualHeight - 48, 140, 550),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        flyout.ShowAt(anchor);
        return flyout;
    }

    private static TextBlock Caption(string key) => new() { Text = L10n.Get(key), TextWrapping = TextWrapping.Wrap };

    // Keep URLs visible as text in comparisons. Previewing history never
    // launches a browser or loads any external content.
    private static UIElement Preview(string key, VersionContent version)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var layout = new NoteMarkup(version.Body, version.Spans);
        var counters = new int[33];
        int cursor = 0;
        foreach (var span in version.Spans)
        {
            if (cursor < span.Start) block.Inlines.Add(new Run { Text = version.Body[cursor..span.Start] });
            if (span.Start == 0 || version.Body[span.Start - 1] == '\n')
            {
                var list = span.List;
                var level = list?.Level ?? 0;
                Array.Clear(counters, level + 1, 32 - level);
                if (list?.Kind != NoteListKind.Number) counters[level] = 0;
                if (list != null)
                {
                    var marker = list.Kind switch
                    {
                        NoteListKind.Checklist => list.Done ? "☑" : "☐",
                        NoteListKind.Number => $"{++counters[level]}.",
                        NoteListKind.Dash => "–", _ => "•"
                    };
                    block.Inlines.Add(new Run { Text = new string(' ', level * 2) + marker + " " });
                }
            }
            cursor = span.Start + span.Length;
            var run = new Run { Text = version.Body[span.Start..cursor] };
            if (span.Style.HasFlag(NoteStyle.Bold)) run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
            if (span.Style.HasFlag(NoteStyle.Title)) run.FontSize = 21;
            if (span.Style.HasFlag(NoteStyle.Italic)) run.FontStyle = global::Windows.UI.Text.FontStyle.Italic;
            if (span.Style.HasFlag(NoteStyle.Underline)) run.TextDecorations = global::Windows.UI.Text.TextDecorations.Underline;
            block.Inlines.Add(run);
            if (span.Link != null && (cursor == layout.Links.Length || layout.Links[cursor] != span.Link))
                block.Inlines.Add(new Run { Text = " (" + span.Link + ")" });
        }
        if (cursor < version.Body.Length) block.Inlines.Add(new Run { Text = version.Body[cursor..] });
        return new StackPanel { Spacing = 4, Children = { Caption(key), new ScrollViewer { MaxHeight = 165, Content = block } } };
    }

    private async void VersionsClicked(object sender, RoutedEventArgs e)
    {
        if (conflict) { await CompareConflictAsync(); return; }
        var note = ReferenceEquals(sender, Library) ? null : current;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Caption("NotesHistoryInfo"));
        var picker = new ComboBox { DisplayMemberPath = nameof(VersionEntry.Label), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = L10n.Get("NotesEmpty") };
        var more = ActionButton("Next");
        var detail = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        panel.Children.Add(more);
        panel.Children.Add(detail);
        Flyout popup;
        try { popup = ShowPanel((FrameworkElement)sender, panel); }
        catch (ArgumentException ex) { Error(ex); return; }
        var open = true;
        popup.Closed += (_, _) => open = false;
        long before = 0;
        async Task Page()
        {
            more.IsEnabled = false;
            try
            {
                var items = await client.CallAsync<VersionEntry[]>("note_versions", new { scope, id = note?.Id, before }, token);
                if (!open) return;
                int first = picker.Items.Count;
                foreach (var item in items) picker.Items.Add(item);
                if (items.Length > 0) { before = items[^1].Seq; picker.SelectedIndex = first; }
                more.Visibility = items.Length == 50 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { Error(ex); }
            finally { more.IsEnabled = true; }
        }
        more.Click += async (_, _) => await Page();
        picker.SelectionChanged += async (_, _) =>
        {
            detail.Children.Clear();
            if (picker.SelectedItem is not VersionEntry item) return;
            try
            {
                var version = await client.CallAsync<VersionContent>("note_version", new { scope, item.Id, item.Seq }, token);
                if (!open || !Equals(picker.SelectedItem, item) || token.IsCancellationRequested) return;
                detail.Children.Add(Preview("NotesVersions", version));
                if (note != null) detail.Children.Add(Preview("NotesCurrent", new(note.Body, note.Spans)));
                var copy = ActionButton("NotesSaveCopy");
                copy.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                copy.Click += (_, _) => { popup.Hide(); Stage(version, null); };
                detail.Children.Add(copy);
                if (note?.Editable == 1)
                {
                    var replace = ActionButton("NotesReplace");
                    replace.Click += (_, _) => ConfirmAction(replace, "NotesReplace", () =>
                    {
                        popup.Hide();
                        Stage(version, note);
                    });
                    detail.Children.Add(replace);
                }
            }
            catch (Exception ex) { Error(ex); }
        };
        await Page();
    }

    private void Stage(VersionContent version, Note? target)
    {
        if (token.IsCancellationRequested || writing || Dirty || selecting || pulling || draft != null ||
            (target != null && current != target)) return;
        if (target == null) NewNote();
        replacing = target != null;
        binding = true;
        try
        {
            LoadDocument(new("", null, version.Body, null, 1, false, false, version.Spans));
            if (previewOnly) { Display(target); Status.Text = L10n.Get("NotesReadOnly"); return; }
        }
        finally { binding = false; }
        RecordChange();
        UpdateControls();
        Body.Focus(FocusState.Programmatic);
    }

    private async Task CompareConflictAsync()
    {
        var note = current;
        if (note == null) return;
        try
        {
            var cloud = await client.CallAsync<VersionContent>("latest_note", new { scope, note.Id }, token);
            if (note != current || !conflict || token.IsCancellationRequested) return;
            var local = Capture();
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(Preview("NotesDraft", new(local.Text, local.Spans)));
            panel.Children.Add(Preview("ICloudSync", cloud));
            panel.Children.Add(Preview("NotesCurrent", new(note.Body, note.Spans)));
            var copy = ActionButton("NotesSaveCopy");
            var discard = ActionButton("DiscardChanges");
            panel.Children.Add(copy);
            panel.Children.Add(discard);
            var popup = ShowPanel(Versions, panel);
            copy.Click += async (_, _) =>
            {
                if (!conflict || !Save.IsEnabled) return;
                popup.Hide();
                await WriteAsync(false);
            };
            discard.Click += (_, _) => ConfirmAction(discard, "DiscardChanges", async () =>
            {
                if (!conflict || writing) return;
                popup.Hide();
                await DiscardAsync();
            });
        }
        catch (Exception ex) when (ex is SyncException or OperationCanceledException or InvalidDataException or ArgumentException)
        {
            // A removed or inaccessible note still permits saving the local draft separately.
            if (!token.IsCancellationRequested) Status.Text = L10n.Get("NotesConflict");
        }
    }
}
