using Reminders.Core;

namespace Reminders.Windows;

public sealed partial class NotesView
{
    private sealed record Snapshot(string Text, NoteSpan[] Spans, NoteList? Tail, int Start, int End);
    private Snapshot snapshot = new("", [], null, 0, 0);
    private readonly List<Snapshot> undo = [], redo = [];

    private Snapshot Capture()
    {
        var selection = Body.TextDocument.Selection;
        var tail = markup.Starts[^1] == markup.Text.Length ? markup.Rows[^1] : null;
        return new(markup.Text, markup.Combine(ReadStyles(markup.Text)), tail, selection.StartPosition, selection.EndPosition);
    }

    private void RecordChange()
    {
        if (binding || Body.IsReadOnly) return;
        binding = true;
        try
        {
            var text = Text;
            if (markup.Text != text)
            {
                var previous = markup;
                markup = markup.Rebase(text, Body.TextDocument.Selection.EndPosition);
                if (!previous.Rows.SequenceEqual(markup.Rows)) RenderMarkup(false);
                else
                {
                    if (previous.Links.Any(l => l != null)) PaintLinks();
                    foreach (var (line, element) in markers)
                    {
                        if (element is Microsoft.UI.Xaml.Controls.CheckBox) LabelItem(element, line);
                    }
                }
            }
            var next = Capture();
            if (snapshot.Text != next.Text || snapshot.Tail != next.Tail || !snapshot.Spans.SequenceEqual(next.Spans))
            {
                positionsDirty = true;
                undo.Add(snapshot);
                redo.Clear();
                // Bound memory for large notes as well as the number of steps.
                while (undo.Count > 1 && (undo.Count > 100 || undo.Sum(s => (long)s.Text.Length * 2 + 64L * s.Spans.Length) > 8_000_000))
                    undo.RemoveAt(0);
            }
            snapshot = next;
        }
        catch (InvalidDataException) { /* Mixed range during IME composition. Retry on the next change. */ }
        finally { binding = false; }
        UpdateControls();
    }

    private void Restore(bool backwards)
    {
        if (Body.IsReadOnly) return;
        RecordChange();
        var from = backwards ? undo : redo;
        if (from.Count == 0) return;
        (backwards ? redo : undo).Add(snapshot);
        snapshot = from[^1];
        from.RemoveAt(from.Count - 1);
        binding = true;
        try
        {
            LoadDocument(new("", null, snapshot.Text, null, 1, false, false, snapshot.Spans), snapshot.Tail);
            Body.TextDocument.Selection.SetRange(snapshot.Start, snapshot.End);
        }
        finally { binding = false; }
        UpdateControls();
    }
}
