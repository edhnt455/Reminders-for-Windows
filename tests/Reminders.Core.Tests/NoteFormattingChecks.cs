using System.IO.Compression;
using Reminders.Core;
using static AppleDocumentEditingChecks;

internal static class NoteFormattingChecks
{
    // Hand-assembled protobuf with fixed UUIDs, three items, a nested
    // second item in two formatting runs, plus bullet and numbered lines.
    internal const string ListText = "清单\n甲\n乙📝\n丙\n后记\n条目\n序号\n";
    internal const string ListSample = "eJyVjzsKwkAQQGc3foZBcFiCyGJlFZYUwWPkHKInsfQDaiEi4gWC2Bg9Tz6WYmcVSQiC2/maNww8mEFQb4nAoF9S+Vk8S+dbyjcXSm6753F9oCTeUbpaPKIzZYdTvo8ovS/T5ZU0U6MMGXRlT1QbwcCuruxJ3SNE4KIoii6D/s7DAWnijoWS6CqJwrTQURLBBCiVj9M+GJdYWLAIuWlhRiiqQpSFtGAIuWXhCROg81/ze5djURZti/ojp/a49uQDCq01Eg==";
    internal const string Second = "02020202020202020202020202020202";

    private static void Lists(Action<bool, string> check)
    {
        var list = AppleDocument.ParseNote(ListSample);
        check(list.CanCheck && list.Editable && list.Text == ListText && list.Spans.Length == 8 &&
              list.Spans[1].List is { Done: true } &&
              list.Spans[2].List is { Id: Second, Done: false, Level: 1 } &&
              list.Spans[2].Style == NoteStyle.Bold && list.Spans[3].List == list.Spans[2].List &&
              list.Spans[6].List?.Kind == NoteListKind.Bullet && list.Spans[7].List?.Kind == NoteListKind.Number,
            "Checklist identity spans multiple runs. Nested lists remain separate from body edits");
        var toggled = list.Spans.Select(s => s.List?.Id == Second ? s with { List = s.List with { Done = true } } : s).ToArray();
        var structured = AppleDocument.EditNote(ListSample, NoteChanges.Between(ListText, list.Spans, ListText, toggled));
        var sourceChars = LiveCharacters(ListSample);
        check(AppleDocument.ParseNote(structured).Spans.SequenceEqual(toggled) &&
            LiveCharacters(structured).Select((c, i) => c.Id == sourceChars[i].Id &&
                (c.Stamp != sourceChars[i].Stamp) == (i >= 5 && i < 9)).All(v => v),
            "Structured checkbox edits change only target item timestamps");
        var states = new Dictionary<string, bool> { [Second] = true };
        var updated = AppleDocument.CheckItems(ListSample, states);
        var changed = AppleDocument.ParseNote(updated);
        check(changed.Text == ListText && changed.CanCheck && changed.Spans.SequenceEqual(list.Spans.Select(s =>
            s.List?.Id == Second ? s with { List = s.List with { Done = true } } : s)),
            "Only the second item changes across all its spans. IDs, order, styles and levels survive");
        var phoneText = ListText.Replace("后记", "手机");
        var phone = AppleDocument.EditNote(ListSample, NoteChanges.Between(ListText, list.Spans, phoneText, list.Spans));
        var merged = AppleDocument.ParseNote(AppleDocument.EditNote(phone,
            NoteMerge.Merge(list, changed, AppleDocument.ParseNote(phone))));
        // The rewritten phone text can be a separate run from its original newline.
        check(merged.Text == phoneText && NoteChanges.Expand(phoneText, merged.Spans)
                .SequenceEqual(NoteChanges.Expand(phoneText, toggled)) &&
            merged.Spans.Where(s => s.List?.Id == Second).SequenceEqual(toggled.Where(s => s.List?.Id == Second)),
            "Merge a check with a remote edit to another paragraph");
        foreach (var other in new[] {
            list with { Text = ListText.Replace("乙", "另") },
            list with { Spans = list.Spans.Select(s => s.List?.Id == Second ? s with { List = null } : s).ToArray() },
            AppleDocument.ParseNote(AppleDocument.Encode("one line")),
            list with { Valid = false }
        })
        {
            try { NoteMerge.Merge(list, changed, other); check(false, "Unsafe automatic merge"); }
            catch (CoreException ex) { check(ex.Code == "CONFLICT", "Reject overlapping, removed, restructured or unsupported items"); }
        }
        var before = LiveCharacters(ListSample);
        var after = LiveCharacters(updated);
        check(after.Select(x => x.Id).SequenceEqual(before.Select(x => x.Id)) &&
            after.Select((x, i) => (x.Stamp != before[i].Stamp) == (i >= 5 && i < 9)).All(x => x),
            "Only characters of the toggled item advance their style timestamps");
        check(AppleDocument.CheckItems(updated, states) == updated, "Already checked returns the original document");
        states[Second] = false;
        var restored = AppleDocument.ParseNote(AppleDocument.CheckItems(updated, states));
        check(restored.Spans.SequenceEqual(list.Spans), "Unchecking restores original checklist and styles");
        foreach (var action in new Action[] {
            () => AppleDocument.EditNote(ListSample, "flatten"),
            () => AppleDocument.CheckItems(ListSample, new Dictionary<string, bool> { ["unknown"] = true }),
            () => AppleDocument.CheckItems(Sample, states)
        })
        {
            try { action(); check(false, "Unsafe checklist edit accepted"); }
            catch (InvalidDataException) { check(true, "Unsupported checklist writes are blocked"); }
        }
        using var input = new ZLibStream(new MemoryStream(Convert.FromBase64String(ListSample)), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var item = bytes.AsSpan().IndexOf(Convert.FromHexString(Second));
        bytes[item + 17] = 1;
        check(!AppleDocument.ParseNote(Convert.ToBase64String(bytes)).CanCheck, "Contradictory item states block writing");
        bytes[item + 17] = 0;
        var third = bytes.AsSpan().IndexOf(Convert.FromHexString("03030303030303030303030303030303"));
        bytes.AsSpan(third, 16).Fill(1);
        check(!AppleDocument.ParseNote(Convert.ToBase64String(bytes)).CanCheck, "Repeated UUID in separate paragraphs blocks writing");
    }

    // Hand-assembled protobuf, independent of AppleDocument.Encode. One fixed
    // replica, title + bold + ordinary Unicode body + italic underlined tail.
    internal const string Text = "标题\n重要\n中文Cafe\u0301📝\n总结\n";
    internal const string Sample = "eJzjYBCax8TBIMAgNZ1JSO3ZgvaXi2ZwvWzvfbGskevJjrXPprU7J6alnmn8MH/yXK5nDbuf757MJSXAxQLSIsAgBaY1GMEijAIMAsJSYFqDSUqMi4ODQeD/////+QUYpOBsJRkuKS4BHjQgxMQhLMTEwaglxcEsJMbBIMDiJcCCBrTkOZiExDiYQXLsaECDMaOBSUuKgxuXAi05PJqZDEAWM+KSBwD7iyw9";

    internal static void Run(Action<bool, string> check)
    {
        Lists(check);
        var item = new NoteList(NoteListKind.Checklist, 2, Second, true);
        const string url = "https://example.org/中文?a=1&b=2";
        const string body = "甲\n乙\n看这里📝\n";
        NoteSpan[] runs = [new(0, 4, 0, new(NoteListKind.Dash, 0)),
            new(4, 3, NoteStyle.Bold, item, url), new(7, 3, 0, item)];
        var layout = new NoteMarkup(body, runs);
        var split = layout.Rebase(body.Insert(7, "\n"), 8);
        check(split.Rows[2] == item && split.Rows[3] is { Level: 2, Done: false, Id: not null } &&
            split.Rows[3]!.Id != Second && split.Links[7] == null, "Enter continues a checklist with a fresh unchecked ID");
        var above = layout.Rebase(body.Insert(4, "新\n新\n"), 8);
        check(above.Rows[4] == item && above.Rows[2]!.Id != above.Rows[3]!.Id && above.Rows[2]!.Id != Second &&
            above.Rebase(body, 4).Rows.SequenceEqual(layout.Rows), "Paste above a checked row and remove both lines without transferring its identity");
        check(layout.Rebase(body.Insert(5, "📝"), 7).Links.Count(x => x == url) == 5 &&
            layout.Rebase(body.Insert(7, "a"), 8).Links[7] == null, "Typing inside a link extends it, typing after it does not");
        var emoji = new NoteMarkup("📝", [new(0, 2, 0, null, url)]);
        check(emoji.Rebase("📖", 2).Links.All(l => l == url), "Replacing a linked emoji retains a full UTF-16 range");
        var rich = AppleDocument.EditNote(null, NoteChanges.Between("", [], body, runs));
        var parsed = AppleDocument.ParseNote(rich);
        check(parsed.Editable && parsed.CanCheck && parsed.Spans.Length == 4 &&
            parsed.Spans[2] == runs[1] && parsed.Spans[3] == runs[2] &&
            parsed.Spans.Take(2).All(s => s.List == runs[0].List), "Create separate dash paragraphs and a linked, nested checklist");
        var next = body.Replace("这里", "这边");
        var revised = AppleDocument.EditNote(rich, NoteChanges.Between(body, parsed.Spans, next, runs));
        var linked = AppleDocument.ParseNote(revised);
        check(linked.Text == next && linked.Spans.Where(s => s.Link == url && s.List == item).Sum(s => s.Length) == 3,
            "Typing in linked text preserves the URL, item identity, indentation and completion");
        var cleared = AppleDocument.EditNote(revised, new NoteChanges([], [new(4, 6, 0)]));
        check(AppleDocument.ParseNote(cleared).Spans.All(s => s.Link == null && s.List?.Id == null) &&
            LiveCharacters(cleared).Select(c => c.Id).SequenceEqual(LiveCharacters(revised).Select(c => c.Id)),
            "Clearing link and checklist retains character identities");
        foreach (var bad in new NoteSpan[] { new(4, 3, 0, item, "javascript:alert(1)"), new(4, 3, 0, item, "file:///x"),
            new(4, 3, 0, item, "https://user@example.org"), new(4, 6, 0, item, url),
            new(4, 6, 0, item with { Level = 33 }), new(4, 6, 0, item with { Id = null }),
            new(0, 4, 0, item), new(4, 1, 0, item with { Done = false }) })
        {
            try { AppleDocument.EditNote(rich, new NoteChanges([], [bad])); check(false, "Invalid list or URL accepted"); }
            catch (InvalidDataException) { check(true, "Reject unsafe links or inconsistent paragraph attributes"); }
        }
        var doc = AppleDocument.ParseNote(Sample);
        check(doc.Editable && doc.Text == Text && doc.Spans.SequenceEqual(new NoteSpan[] {
            new(0,3,NoteStyle.Title), new(3,2,NoteStyle.Bold), new(5,11,NoteStyle.Plain),
            new(16,2,NoteStyle.Italic | NoteStyle.Underline), new(18,1,NoteStyle.Plain)
        }), "Read independent rich Notes fixture with UTF-16 spans");
        var unchanged = NoteChanges.Between(Text, doc.Spans, Text, doc.Spans);
        check(unchanged.Edits.Length == 0 && unchanged.Formats.Length == 0 &&
            AppleDocument.EditNote(Sample, unchanged) == Sample, "No-op retains the exact document including unknown metadata");

        var original = LiveCharacters(Sample);
        var after = Text.Replace("中文Cafe\u0301📝", "新段落e\u0301📖");
        var styles = new NoteSpan[] { new(0, 3, NoteStyle.Title), new(3, 2, NoteStyle.Bold),
            new(after.Length - 3, 2, NoteStyle.Italic | NoteStyle.Underline) };
        var patch = NoteChanges.Between(Text, doc.Spans, after, styles);
        check(patch.Edits is [{ Start: 6, Removed: 9 }] && patch.Formats.Length == 0, "Only the changed body is submitted");
        var changed = AppleDocument.EditNote(Sample, patch);
        var result = AppleDocument.ParseNote(changed);
        var live = LiveCharacters(changed);
        check(result.Text == after && result.Editable && result.Spans.Where(s => s.Style != 0).SequenceEqual(styles),
            "Body edits retain first-line title, bold and formatted tail");
        check(live[..6].SequenceEqual(original[..6]) && live[^4..].SequenceEqual(original[^4..]),
            "Preserve unchanged characters and style timestamps across emoji edits");
        using var input = new ZLibStream(new MemoryStream(Convert.FromBase64String(changed)), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        check(bytes.ToArray().AsSpan().IndexOf(new byte[] { 40, 1, 104, 128, 2 }) >= 0,
            "Preserve bold and original per-run metadata");

        var restyled = AppleDocument.EditNote(Sample, new NoteChanges([], [new(3, 1, NoteStyle.Italic)]));
        var formatted = LiveCharacters(restyled);
        check(formatted.Select(c => c.Id).SequenceEqual(original.Select(c => c.Id)) && formatted[3].Stamp != original[3].Stamp &&
            formatted.Where((c, i) => i != 3 && c != original[i]).Count() == 0, "Only the restyled range advances its style timestamp");
        check(AppleDocument.ParseNote(restyled).Spans.Contains(new(4, 1, NoteStyle.Bold)), "A split run retains adjacent bold");
        var two = Text.Replace("标题", "修改").Replace("总结", "末尾");
        var edited = AppleDocument.EditNote(Sample, two);
        check(AppleDocument.ReadNote(edited) == (two, true) && LiveCharacters(edited)[3..16].SequenceEqual(original[3..16]),
            "Disjoint paragraph edits retain intervening character identities");
        var created = AppleDocument.EditNote(null, NoteChanges.Between("", [], after, styles));
        check(AppleDocument.ParseNote(created).Spans.Where(s => s.Style != 0).SequenceEqual(styles),
            "Formatted create and save-as-copy preserve styles");
        foreach (var bad in new NoteChanges[] {
            new([new(14, 0, "split")], []), new([], [new(13, 1, NoteStyle.Bold)]),
            new([], [new(4, 2, NoteStyle.Italic), new(5, 1, NoteStyle.Bold)]),
            new([], [new(2, 1, NoteStyle.Plain)]), new([], [new(3, 1, (NoteStyle)16)]),
            new([new(0, 0, "\uFFFC")], []), new([new(0, 10, ""), new(8, 1, "")], [])
        })
        {
            try { AppleDocument.EditNote(Sample, bad); check(false, "Invalid formatting patch accepted"); }
            catch (InvalidDataException) { check(true, "Reject unsafe UTF-16 offsets, styles or objects"); }
        }
    }
}
