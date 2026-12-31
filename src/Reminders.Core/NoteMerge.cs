using System.Text;

namespace Reminders.Core;

internal static class NoteMerge
{
    internal static bool Equivalent(NoteDocument a, NoteDocument b) =>
        a.Editable && b.Editable && a.Text != null && a.Text == b.Text &&
        NoteChanges.Expand(a.Text, a.Spans).AsSpan().SequenceEqual(NoteChanges.Expand(a.Text, b.Spans));

    // Paragraphs are the unit of conflict. Never infer an alignment across
    // inserted/deleted lines, reordered checklist IDs or unsupported objects.
    internal static NoteChanges Merge(NoteDocument basis, NoteDocument local, NoteDocument cloud)
    {
        var docs = new[] { basis, local, cloud };
        if (docs.Any(d => !d.Editable || d.Text == null)) throw NotesSync.Conflict();
        var layouts = docs.Select(d => new NoteMarkup(d.Text!, d.Spans)).ToArray();
        var count = layouts[0].Rows.Length;
        if (layouts.Any(l => l.Rows.Length != count)) throw NotesSync.Conflict();
        var styles = docs.Select(d => NoteChanges.Expand(d.Text!, d.Spans)).ToArray();
        var text = new StringBuilder();
        var spans = new List<NoteSpan>();
        for (int line = 0; line < count; line++)
        {
            Range Slice(int i) => new(layouts[i].Starts[line],
                line + 1 < count ? layouts[i].Starts[line + 1] : layouts[i].Text.Length);
            bool Same(int a, int b) =>
                layouts[a].Text.AsSpan(Slice(a)).SequenceEqual(layouts[b].Text.AsSpan(Slice(b))) &&
                styles[a].AsSpan(Slice(a)).SequenceEqual(styles[b].AsSpan(Slice(b)));
            if (layouts.Any(l => l.Rows[line]?.Id != layouts[0].Rows[line]?.Id)) throw NotesSync.Conflict();
            int side = Same(0, 1) || Same(1, 2) ? 2 : Same(0, 2) ? 1 : throw NotesSync.Conflict();
            var range = Slice(side);
            var formats = styles[side].AsSpan(range);
            for (int i = 0; i < formats.Length;)
            {
                var start = i++;
                var format = formats[start];
                while (i < formats.Length && formats[i] == format) i++;
                if (format != default) spans.Add(new(text.Length + start, i - start, format.Style, format.List, format.Link));
            }
            text.Append(layouts[side].Text.AsSpan(range));
        }
        return NoteChanges.Between(cloud.Text!, cloud.Spans, text.ToString(), spans.ToArray());
    }
}
