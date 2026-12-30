namespace Reminders.Core;

// Lists belong to paragraphs (including the final empty insertion line).
// Links belong to characters. Neither inserts markers into the note text.
public sealed class NoteMarkup
{
    public string Text { get; }
    public int[] Starts { get; }
    public NoteList?[] Rows { get; }
    public string?[] Links { get; }

    public NoteMarkup(string text, NoteSpan[] spans)
    {
        Text = text;
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') starts.Add(i + 1);
        Starts = starts.ToArray();
        Rows = new NoteList?[Starts.Length];
        Links = new string?[text.Length];
        foreach (var span in spans)
        {
            if (span.List != null) Rows[Line(span.Start)] = span.List;
            if (span.Link != null) Array.Fill(Links, span.Link, span.Start, span.Length);
        }
    }

    public int Line(int offset)
    {
        var index = Array.BinarySearch(Starts, offset);
        return index >= 0 ? index : ~index - 1;
    }

    public static NoteList Create(NoteListKind kind, int level) =>
        new(kind, level, kind == NoteListKind.Checklist ? Guid.NewGuid().ToString("N").ToUpperInvariant() : null);

    public NoteMarkup Rebase(string text, int caret)
    {
        if (text == Text) return this;
        caret = Math.Clamp(caret, 0, text.Length);
        var result = new NoteMarkup(text, []);
        // Prefer the actual insertion point for repeated text and blank lines.
        int end = Text.Length, next = text.Length, start = 0;
        while (end > 0 && next > caret && Text[end - 1] == text[next - 1]) { end--; next--; }
        while (start < end && start < next && Text[start] == text[start]) start++;
        while (end > start && next > start && Text[end - 1] == text[next - 1]) { end--; next--; }

        if (start > 0 && (!NoteChanges.Boundary(Text, start) || !NoteChanges.Boundary(text, start))) start--;
        if (!NoteChanges.Boundary(Text, end) || !NoteChanges.Boundary(text, next)) { end++; next++; }
        Array.Copy(Links, result.Links, start);
        Array.Copy(Links, end, result.Links, next, Text.Length - end);
        var link = start < end ? Links[start] : start > 0 ? Links[start - 1] : null;
        if (link != null && (start < end ? !Links.AsSpan(start, end - start).ContainsAnyExcept(link)
            : end < Text.Length && Links[end] == link))
            for (int i = start; i < next; i++)
                if (text[i] != '\n') result.Links[i] = link;

        int first = Line(start), last = Line(end), final = result.Line(next);
        Array.Copy(Rows, result.Rows, first);
        Array.Copy(Rows, last + 1, result.Rows, final + 1, Rows.Length - last - 1);
        var original = Rows[first];
        // Inserting a line above an existing item, or deleting whole lines,
        // must keep the surviving item's identity and completion state.
        bool keepLast = start == Starts[first] && (last != first || final != first) && end == Starts[last];
        for (int i = first; i <= final; i++)
        {
            if (i == final && (keepLast || last != first && final != first)) result.Rows[i] = Rows[last];
            else if (i == first && !keepLast) result.Rows[i] = original;
            else if (original != null) result.Rows[i] = Create(original.Kind, original.Level);
        }
        return result;
    }

    public NoteSpan[] Combine(NoteSpan[] styles)
    {
        var result = new List<NoteSpan>();
        int line = 0, index = 0;
        for (int i = 0; i < Text.Length;)
        {
            while (index < styles.Length && styles[index].Start + styles[index].Length <= i) index++;
            int end = line + 1 < Starts.Length ? Starts[line + 1] : Text.Length;
            var style = NoteStyle.Plain;
            if (index < styles.Length)
            {
                var span = styles[index];
                if (span.Start > i) end = Math.Min(end, span.Start);
                else { end = Math.Min(end, span.Start + span.Length); style = span.Style; }
            }
            var list = Rows[line];
            if (list != null) style &= ~NoteStyle.Title;
            var start = i++;
            while (i < end && Links[i] == Links[start]) i++;
            if (style != 0 || list != null || Links[start] != null)
                result.Add(new(start, i - start, style, list, Links[start]));
            if (Text[i - 1] == '\n') line++;
        }
        return result.ToArray();
    }
}
