using System.IO.Compression;
using System.Text;

namespace Reminders.Core;

internal sealed record NoteDocument(string? Text, bool Valid, NoteSpan[] Spans)
{
    public bool Editable => Valid;
    public bool CanCheck => Valid && Spans.Any(s => s.List?.Kind == NoteListKind.Checklist);
}

internal static partial class AppleDocument
{
    internal static (string? Text, bool Editable) ReadNote(string? blob)
    {
        var doc = ParseNote(blob);
        return (doc.Text, doc.Editable);
    }

    internal static NoteDocument ParseNote(string? blob)
    {
        string? text = null;
        NoteSpan[] spans = [];
        try
        {
            if (blob == null) return new(null, false, []);
            var root = WireMessage.Read(Expand(blob));
            var version = root.Message(2);
            var str = version.Message(3);
            text = new UTF8Encoding(false, true).GetString(str.Blob(2));
            spans = ReadStyles(str, text);
            if (!ValidNoteText(text) || !root.Only(8, 18) || root.Integer(1) != 0 ||
                !version.Only(8, 16, 26) || version.Integer(1) != 0 || version.Integer(2) != 0 ||
                !str.Only(18, 26, 34, 42)) return new(text, false, spans);
            ValidateNoteHistory(str, text.Length);
            return new(text, true, spans);
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or OverflowException or IOException
            or InvalidOperationException or DecoderFallbackException) { return new(text, false, spans); }
    }

    private static bool ValidNoteText(string text) =>
        text.IndexOfAny(['\uFFFC', '\0', '\r', '\u2028', '\u2029', '\u0085', '\v']) < 0;

    private static NoteSpan[] ReadStyles(WireMessage str, string text)
    {
        var result = new List<NoteSpan>();
        var position = 0;
        foreach (var attr in str.Messages(5))
        {
            // Keep each source run, even if adjacent runs look identical.
            // Field 13 is per-run metadata, paragraph field 9 is a UUID.
            if (!attr.Only(8, 18, 40, 48, 74, 104) || attr.Integer(5) > 3 || attr.Integer(6) > 1 ||
                attr.Integer(13) > uint.MaxValue) throw new InvalidDataException();
            var count = checked((int)attr.Integers(1).Single());
            if (count <= 0 || !NoteChanges.Boundary(text, checked(position + count))) throw new InvalidDataException();
            var style = (NoteStyle)(attr.Integer(5) | attr.Integer(6) << 2);
            NoteList? list = null;
            if (attr.Messages(2).SingleOrDefault() is { } paragraph)
            {
                var kind = paragraph.Integers(1).SingleOrDefault(3UL);
                if (!paragraph.Only(8, 16, 24, 42, 74) || paragraph.Integers(2).SingleOrDefault(4UL) != 4 ||
                    (!paragraph.Only(8, 16, 24, 42) && paragraph.Blob(9).Length != 16)) throw new InvalidDataException();
                switch (kind)
                {
                    case 0:
                    case 3:
                        if (!paragraph.Only(8, 16, 74)) throw new InvalidDataException();
                        if (kind == 0) style |= NoteStyle.Title;
                        break;
                    case >= 100 and <= 103:
                        if (paragraph.Integer(3) > 32) throw new InvalidDataException();
                        list = new((NoteListKind)kind, (int)paragraph.Integer(3));
                        if (list.Kind == NoteListKind.Checklist)
                        {
                            var item = paragraph.Message(5);
                            var id = item.Blob(1);
                            if (!item.Only(10, 16) || id.Length != 16 || id.All(b => b == 0) || item.Integer(2) > 1)
                                throw new InvalidDataException();
                            list = list with { Id = Convert.ToHexString(id), Done = item.Integer(2) == 1 };
                        }
                        else if (!paragraph.Only(8, 16, 24, 74)) throw new InvalidDataException();
                        break;
                    default: throw new InvalidDataException();
                }
            }
            var link = attr.Only(8, 18, 40, 48, 104) ? null : new UTF8Encoding(false, true).GetString(attr.Blob(9));
            if (link != null && (!NoteChanges.SafeLink(link) || text.AsSpan(position, count).Contains('\n')))
                throw new InvalidDataException();
            result.Add(new(position, count, style, list, link));
            position += count;
        }
        if (position != text.Length) throw new InvalidDataException();
        ValidateTitle(text, result);
        ValidateLists(text, result);
        return result.ToArray();
    }

    // A single item can span multiple attributes (including a separate
    // newline). Its UUID, level and completion state must agree throughout.
    private static void ValidateLists(string text, List<NoteSpan> spans)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        NoteList? previous = null;
        foreach (var span in spans)
        {
            if (span.Start == 0 || text[span.Start - 1] == '\n')
            {
                if (span.List?.Id is { } id && !seen.Add(id)) throw new InvalidDataException();
            }
            else if (previous != span.List) throw new InvalidDataException();
            if (span.List != null && text.AsSpan(span.Start, span.Length - 1).Contains('\n'))
                throw new InvalidDataException();
            previous = span.List;
        }
    }

    private static void ValidateTitle(string text, List<NoteSpan> spans)
    {
        int titleEnd = spans.Count > 0 && spans[0].Style.HasFlag(NoteStyle.Title) ? TitleLength(text) : 0;
        foreach (var span in spans)
            if (span.Style.HasFlag(NoteStyle.Title) != (span.Start < titleEnd) ||
                (span.Start < titleEnd && span.Start + span.Length > titleEnd)) throw new InvalidDataException();
    }

    private static int TitleLength(string text)
    {
        var newline = text.IndexOf('\n');
        return newline < 0 ? text.Length : newline + 1;
    }

    private static void ValidateNoteHistory(WireMessage str, int length)
    {
        var vector = str.Message(4);
        var rows = vector.Messages(1);
        var runs = str.Messages(3);
        if (!vector.Only(10) || rows.Count == 0 || runs.Count < 2) throw new InvalidDataException();
        var clocks = new SortedDictionary<string, (ulong Text, ulong Style)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var counters = row.Messages(2);
            var uuid = row.Blob(1);
            if (!row.Only(10, 18) || uuid.Length != 16 || counters.Count != 2 ||
                counters.Any(c => !c.Only(8) || c.Integers(1).Single() >= uint.MaxValue) ||
                !clocks.TryAdd(Convert.ToHexString(uuid), (counters[0].Integer(1), counters[1].Integer(1))))
                throw new InvalidDataException();
        }
        var limits = clocks.Values.ToArray();
        var reachable = new bool[runs.Count];
        reachable[0] = true;
        var ranges = new List<(ulong Rank, ulong Offset, ulong End)>();
        ulong visible = 0;
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var coord = run.Message(1);
            var stamp = run.Message(3);
            var rank = coord.Integers(1).Single();
            var offset = coord.Integers(2).Single();
            var count = run.Integers(2).Single();
            var next = run.Integers(5).ToArray();
            if (!reachable[i] || !run.Only(10, 16, 26, 32, 40) || !coord.Only(8, 16) || !stamp.Only(8, 16) ||
                stamp.Integers(1).Single() > (ulong)limits.Length || stamp.Integers(2).Single() > uint.MaxValue ||
                run.Integer(4) > 1 || next.Any(n => n <= (ulong)i || n >= (ulong)runs.Count) ||
                (next.Length == 0) != (i == runs.Count - 1)) throw new InvalidDataException();
            foreach (var child in next) reachable[child] = true;
            if (i == 0 || i == runs.Count - 1)
            {
                if (rank != 0 || count != 0 || offset != (i == 0 ? 0UL : uint.MaxValue)) throw new InvalidDataException();
                continue;
            }
            var styleRank = stamp.Integer(1);
            if (rank == 0 || rank > (ulong)limits.Length || count == 0 ||
                checked(offset + count) > limits[rank - 1].Text ||
                styleRank == 0 || stamp.Integer(2) >= limits[styleRank - 1].Style) throw new InvalidDataException();
            ranges.Add((rank, offset, offset + count));
            if (run.Integer(4) == 0) visible = checked(visible + count);
        }
        if (visible != (ulong)length) throw new InvalidDataException();
        ranges.Sort();
        for (int i = 1; i < ranges.Count; i++)
            if (ranges[i - 1].Rank == ranges[i].Rank && ranges[i - 1].End > ranges[i].Offset)
                throw new InvalidDataException();
    }

    // Text-only callers inherit the original surrounding character style.
    internal static string EditNote(string? original, string text)
    {
        if (original == null) return Encode(text);
        var doc = ParseNote(original);
        if (!doc.Editable || doc.Text == null || doc.Spans.Any(s => s.List != null || s.Link != null)) throw new InvalidDataException();
        var edits = NoteChanges.Diff(doc.Text, text);
        var old = NoteChanges.Expand(doc.Text, doc.Spans);
        var (_, formats) = NoteChanges.ApplyText(doc.Text, doc.Spans, edits);
        var styles = formats.Select(f => f.Style).ToArray();
        var shift = 0;
        foreach (var edit in edits)
        {
            int anchor = edit.Removed > 0 ? edit.Start : edit.Start - 1;
            if (anchor >= 0 && doc.Text[anchor] != '\n')
                Array.Fill(styles, old[anchor].Style & ~NoteStyle.Title, edit.Start + shift, edit.Text.Length);
            shift += edit.Text.Length - edit.Removed;
        }
        if (old.Length != 0 && old[0].Style.HasFlag(NoteStyle.Title))
        {
            var end = TitleLength(text);
            for (int i = 0; i < styles.Length; i++)
                styles[i] = i < end ? styles[i] | NoteStyle.Title : styles[i] & ~NoteStyle.Title;
        }
        return EditNote(original, new NoteChanges(edits, CompactStyles(styles)));
    }

    private static NoteSpan[] CompactStyles(NoteStyle[] styles)
    {
        var spans = new List<NoteSpan>();
        for (var i = 0; i < styles.Length;)
        {
            var start = i++;
            while (i < styles.Length && styles[i] == styles[start]) i++;
            if (styles[start] != NoteStyle.Plain) spans.Add(new(start, i - start, styles[start]));
        }
        return spans.ToArray();
    }

    internal static string EditNote(string? original, NoteChanges changes)
    {
        var doc = original == null ? new NoteDocument("", true, []) : ParseNote(original);
        if (!doc.Editable || doc.Text == null || changes.Edits == null || changes.Formats == null)
            throw new InvalidDataException();
        var (text, baseline) = NoteChanges.ApplyText(doc.Text, doc.Spans, changes.Edits);
        if (!ValidNoteText(text)) throw new InvalidDataException();
        var desired = NoteChanges.Expand(text, changes.Formats, (NoteFormat[])baseline.Clone());
        var before = NoteChanges.Expand(doc.Text, doc.Spans);
        if (original != null && doc.Text == text && before.AsSpan().SequenceEqual(desired)) return original;

        var root = WireMessage.Read(Expand(original ?? Encode(text)));
        var version = root.Message(2);
        var str = version.Message(3);
        var attrs = str.Messages(5);
        var source = new int[text.Length];
        Array.Fill(source, -1);
        if (original != null)
        {
            var indexes = new int[doc.Text.Length];
            for (int i = 0; i < doc.Spans.Length; i++)
                Array.Fill(indexes, i, doc.Spans[i].Start, doc.Spans[i].Length);
            int a = 0, b = 0;
            foreach (var edit in changes.Edits)
            {
                Array.Copy(indexes, a, source, b, edit.Start - a);
                b += edit.Start - a + edit.Text.Length;
                a = edit.Start + edit.Removed;
            }
            Array.Copy(indexes, a, source, b, indexes.Length - a);
            var restyled = new bool[text.Length];
            for (int i = 0; i < text.Length; i++)
                restyled[i] = source[i] >= 0 && baseline[i] != desired[i];
            ApplyHistory(str, changes.Edits, restyled);
        }
        var output = new List<WireMessage>();
        for (int i = 0; i < text.Length;)
        {
            int start = i++;
            while (i < text.Length && (desired[start].List == null || text[i - 1] != '\n') &&
                source[i] == source[start] && desired[i] == desired[start]) i++;
            var idx = source[start];
            var attr = idx < 0 ? new WireMessage() : WireMessage.Read(attrs[idx].Write());
            var (style, list, link) = desired[start];
            var oldSpan = idx < 0 ? null : doc.Spans[idx];
            var previous = idx < 0 ? NoteStyle.Plain : doc.Spans[idx].Style;
            if (idx < 0 || i - start != doc.Spans[idx].Length) attr.SetInteger(1, (ulong)(i - start));
            if (idx < 0 || list != oldSpan?.List || (style & NoteStyle.Title) != (previous & NoteStyle.Title))
            {
                var paragraph = attr.Messages(2).SingleOrDefault() ?? new WireMessage();
                paragraph.SetInteger(1, list != null ? (ulong)list.Kind : style.HasFlag(NoteStyle.Title) ? 0UL : 3UL);
                if (list == null) paragraph.Remove(3);
                else if (list.Level != oldSpan?.List?.Level) paragraph.SetInteger(3, (ulong)list.Level);
                if (list?.Id is { } id)
                {
                    var item = paragraph.Messages(5).SingleOrDefault() ?? new WireMessage();
                    if (id != oldSpan?.List?.Id) item.SetBlob(1, Convert.FromHexString(id));
                    item.SetInteger(2, list.Done ? 1UL : 0UL);
                    paragraph.SetMessage(5, item);
                }
                else paragraph.Remove(5);
                if (!paragraph.Integers(2).Any()) paragraph.SetInteger(2, 4);
                attr.SetMessage(2, paragraph);
            }
            if (((style ^ previous) & (NoteStyle.Bold | NoteStyle.Italic)) != 0)
                attr.SetInteger(5, (ulong)style & 3);
            if (((style ^ previous) & NoteStyle.Underline) != 0)
                attr.SetInteger(6, style.HasFlag(NoteStyle.Underline) ? 1UL : 0UL);
            if (link != oldSpan?.Link)
            {
                if (link == null) attr.Remove(9);
                else attr.SetBlob(9, new UTF8Encoding(false, true).GetBytes(link));
            }
            output.Add(attr);
        }
        str.SetBlob(2, new UTF8Encoding(false, true).GetBytes(text));
        str.SetMessages(5, output);
        return WriteNote(root, version, str, text);
    }

    internal static string CheckItems(string original, IReadOnlyDictionary<string, bool> changes)
    {
        var doc = ParseNote(original);
        if (!doc.CanCheck || doc.Text == null) throw new InvalidDataException();
        var root = WireMessage.Read(Expand(original));
        var version = root.Message(2);
        var str = version.Message(3);
        var attrs = str.Messages(5);
        var restyled = new bool[doc.Text.Length];
        var remaining = changes.Keys.ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < doc.Spans.Length; i++)
        {
            var span = doc.Spans[i];
            if (span.List?.Id is not { } id || !changes.TryGetValue(id, out var done)) continue;
            remaining.Remove(id);
            if (span.List.Done == done) continue;
            var paragraph = attrs[i].Message(2);
            var item = paragraph.Message(5);
            item.SetInteger(2, done ? 1UL : 0UL);
            paragraph.SetMessage(5, item);
            attrs[i].SetMessage(2, paragraph);
            Array.Fill(restyled, true, span.Start, span.Length);
        }
        if (remaining.Count > 0) throw new InvalidDataException();
        if (!restyled.Contains(true)) return original;
        ApplyHistory(str, [], restyled);
        str.SetMessages(5, attrs);
        return WriteNote(root, version, str, doc.Text);
    }

    private static string WriteNote(WireMessage root, WireMessage version, WireMessage str, string text)
    {
        ReadStyles(str, text);
        ValidateNoteHistory(str, text.Length);
        version.SetMessage(3, str);
        root.SetMessage(2, version);
        var data = root.Write();
        if (data.Length > MaxBytes) throw new InvalidDataException();
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.Optimal, true)) z.Write(data);
        return Convert.ToBase64String(buffer.ToArray());
    }

    private static void ApplyHistory(WireMessage str, NoteSplice[] edits, bool[] restyled)
    {
        var runs = str.Messages(3);
        var vector = str.Message(4);
        var rows = vector.Messages(1);
        var uuid = Guid.NewGuid().ToByteArray();
        var rank = (ulong)rows.Count(r => r.Blob(1).AsSpan().SequenceCompareTo(uuid) < 0) + 1;
        var stamp = runs.Skip(1).SkipLast(1).Select(r => r.Message(3).Integer(2)).DefaultIfEmpty().Max();
        var deletion = stamp + 8;
        var restyle = stamp + 1;
        ulong nextStyle = 1, inserted = 0;
        foreach (var run in runs)
        {
            foreach (var field in new ulong[] { 1, 3 })
            {
                var id = run.Message(field);
                if (id.Integer(1) >= rank) run.SetMessage(field, Identity(id.Integer(1) + 1, id.Integer(2)));
            }
        }

        // Splitting a run renumbers graph edges. Bound work for fragmented
        // documents instead of falling back to replacing their whole text.
        long work = 0;
        (int First, int After) Slice(int start, int end)
        {
            work += runs.Count;
            if (work > 2_000_000) throw new InvalidDataException();
            return (SplitAt(runs, start), SplitAt(runs, end));
        }
        var shift = 0;
        foreach (var edit in edits)
        {
            var start = edit.Start + shift;
            var (first, after) = Slice(start, start + edit.Removed);
            for (int i = first; i < after; i++)
            {
                if (runs[i].Integer(4) != 0) continue;
                runs[i].SetInteger(4, 1);
                runs[i].SetMessage(3, Identity(rank, deletion));
                nextStyle = deletion + 1;
            }
            if (edit.Text.Length > 0)
            {
                var added = new WireMessage();
                added.SetMessage(1, Identity(rank, inserted));
                added.SetInteger(2, (ulong)edit.Text.Length);
                added.SetMessage(3, Identity(rank, 0));
                InsertAfter(runs, after - 1, added, split: false);
                inserted += (ulong)edit.Text.Length;
            }
            shift += edit.Text.Length - edit.Removed;
        }
        // A formatting change advances the style clock, never the character ID.
        for (int i = 0; i < restyled.Length;)
        {
            if (!restyled[i]) { i++; continue; }
            var start = i++;
            while (i < restyled.Length && restyled[i]) i++;
            var (first, after) = Slice(start, i);
            for (int j = first; j < after; j++)
                if (runs[j].Integer(4) == 0) runs[j].SetMessage(3, Identity(rank, restyle));
            nextStyle = Math.Max(nextStyle, restyle + 1);
        }
        var clock = new WireMessage();
        clock.SetBlob(1, uuid);
        clock.SetMessages(2, [Counter(inserted), Counter(nextStyle)]);
        rows.Add(clock);
        vector.SetMessages(1, rows);
        str.SetMessages(3, runs);
        str.SetMessage(4, vector);
    }

    private static WireMessage Counter(ulong value)
    {
        var message = new WireMessage();
        message.SetInteger(1, value);
        return message;
    }

    private static int SplitAt(List<WireMessage> runs, int offset)
    {
        for (var i = 1; i < runs.Count - 1; i++)
        {
            var run = runs[i];
            if (run.Integer(4) != 0) continue;
            if (offset == 0) return i;
            var length = (int)run.Integer(2);
            if (offset >= length) { offset -= length; continue; }
            var id = run.Message(1);
            var right = new WireMessage();
            right.SetMessage(1, Identity(id.Integer(1), id.Integer(2) + (ulong)offset));
            right.SetInteger(2, (ulong)(length - offset));
            right.SetMessage(3, run.Message(3));
            run.SetInteger(2, (ulong)offset);
            InsertAfter(runs, i, right, split: true);
            return i + 1;
        }
        return runs.Count - 1;
    }

    private static void InsertAfter(List<WireMessage> runs, int index, WireMessage added, bool split)
    {
        // Child indexes are edges, including branches from simultaneous edits.
        var position = (ulong)index + 1;
        foreach (var run in runs)
        {
            var edges = run.Integers(5).ToArray();
            run.SetIntegers(5, edges.Select(n => n >= position ? n + 1 : n));
        }
        var previous = runs[index];
        var children = previous.Integers(5).ToArray();
        if (!split && children.Contains(position + 1))
        {
            previous.SetIntegers(5, children.Select(n => n == position + 1 ? position : n));
            added.SetIntegers(5, [position + 1]);
        }
        else
        {
            previous.SetIntegers(5, [position]);
            added.SetIntegers(5, children);
        }
        runs.Insert(index + 1, added);
    }
}
