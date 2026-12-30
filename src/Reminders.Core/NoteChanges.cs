namespace Reminders.Core;

[Flags]
public enum NoteStyle : byte { Plain = 0, Bold = 1, Italic = 2, Underline = 4, Title = 8 }

public enum NoteListKind { Bullet = 100, Dash = 101, Number = 102, Checklist = 103 }
public sealed record NoteList(NoteListKind Kind, int Level, string? Id = null, bool Done = false);
public sealed record NoteSpan(int Start, int Length, NoteStyle Style, NoteList? List = null, string? Link = null);
internal readonly record struct NoteFormat(NoteStyle Style, NoteList? List, string? Link);
public sealed record NoteSplice(int Start, int Removed, string Text);

// Text coordinates refer to the original document. Formatting coordinates
// refer to the result, including explicitly cleared formatting. All are UTF-16.
public sealed record NoteChanges(NoteSplice[] Edits, NoteSpan[] Formats)
{
    public static NoteChanges Between(string before, NoteSpan[] original, string text, NoteSpan[] formats)
    {
        var edits = Diff(before, text);
        var (_, baseline) = ApplyText(before, original, edits);
        var desired = Expand(text, formats);
        var delta = new List<NoteSpan>();
        for (int i = 0; i < text.Length;)
        {
            if (baseline[i] == desired[i]) { i++; continue; }
            var start = i++;
            while (i < text.Length && desired[i] == desired[start] && baseline[i] != desired[i]) i++;
            delta.Add(new(start, i - start, desired[start].Style, desired[start].List, desired[start].Link));
        }
        return new(edits, delta.ToArray());
    }

    internal static bool Boundary(string text, int index) =>
        index >= 0 && index <= text.Length && (index == text.Length || !char.IsLowSurrogate(text[index]));

    public static bool SafeLink(string url) =>
        url is { Length: <= 4096 } && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) && !url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\') &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.Host.Length != 0 && uri.UserInfo.Length == 0;

    internal static bool ValidFormat(NoteSpan span)
    {
        if (span.Link != null && !SafeLink(span.Link)) return false;
        if (span.List is not { } list) return true;
        if (span.Style.HasFlag(NoteStyle.Title) || list.Level is < 0 or > 32) return false;
        return list.Kind == NoteListKind.Checklist
            ? Guid.TryParseExact(list.Id, "N", out var id) && id != Guid.Empty && list.Id == id.ToString("N").ToUpperInvariant()
            : Enum.IsDefined(list.Kind) && list.Id == null && !list.Done;
    }

    internal static NoteFormat[] Expand(string text, NoteSpan[] formats, NoteFormat[]? target = null)
    {
        target ??= new NoteFormat[text.Length];
        int end = 0;
        foreach (var span in formats)
        {
            if (span == null || !ValidFormat(span) || span.Start < end || span.Length <= 0 || span.Length > text.Length - span.Start ||
                !Boundary(text, span.Start) || !Boundary(text, span.Start + span.Length) || (byte)span.Style > 15)
                throw new InvalidDataException();
            Array.Fill(target, new NoteFormat(span.Style, span.List, span.Link), span.Start, span.Length);
            end = span.Start + span.Length;
        }
        return target;
    }

    internal static (string Text, NoteFormat[] Styles) ApplyText(string before, NoteSpan[] original, NoteSplice[] edits)
    {
        var styles = Expand(before, original);
        int end = 0;
        var length = before.Length;
        foreach (var edit in edits)
        {
            if (edit == null || edit.Text == null || edit.Start < end || edit.Removed < 0 ||
                edit.Removed > before.Length - edit.Start || !Boundary(before, edit.Start) ||
                !Boundary(before, edit.Start + edit.Removed)) throw new InvalidDataException();
            end = edit.Start + edit.Removed;
            length = checked(length - edit.Removed + edit.Text.Length);
        }
        if (length > 512 * 1024) throw new InvalidDataException();
        var text = new System.Text.StringBuilder(length);
        var result = new NoteFormat[length];
        int position = 0;
        void CopyTo(int next)
        {
            Array.Copy(styles, position, result, text.Length, next - position);
            text.Append(before, position, next - position);
        }
        foreach (var edit in edits)
        {
            CopyTo(edit.Start);
            text.Append(edit.Text);
            position = edit.Start + edit.Removed;
        }
        CopyTo(before.Length);
        return (text.ToString(), result);
    }

    // Keep untouched paragraphs between independent changes. Never split
    // UTF-16 surrogate pairs, even when two emoji share the same high half.
    internal static NoteSplice[] Diff(string before, string text)
    {
        if (text == before) return [];
        var edits = new List<NoteSplice>();
        void Compare(int a, int b, int endA, int endB)
        {
            while (a < endA && b < endB && before[a] == text[b]) { a++; b++; }
            if (!Boundary(before, a)) { a--; b--; }
            while (endA > a && endB > b && before[endA - 1] == text[endB - 1]) { endA--; endB--; }
            if (!Boundary(before, endA)) { endA++; endB++; }
            if (a != endA || b != endB) edits.Add(new(a, endA - a, text[b..endB]));
        }
        if (before.Count(c => c == '\n') == text.Count(c => c == '\n'))
        {
            int a = 0, b = 0;
            while (before.IndexOf('\n', a) is var end && end >= 0)
            {
                var other = text.IndexOf('\n', b);
                Compare(a, b, end, other);
                a = end + 1;
                b = other + 1;
            }
            Compare(a, b, before.Length, text.Length);
        }
        else Compare(0, 0, before.Length, text.Length);
        return edits.ToArray();
    }
}
