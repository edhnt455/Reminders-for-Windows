using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Reminders.Core;

internal static class NotesChecks
{
    private static JsonObject Params(object value) => J.Node(value).AsObject();
    private static JsonNode Bytes(string value) => J.Node(new { type = "ENCRYPTED_BYTES", value = Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) });
    private static JsonObject Record(string id, string text, string tag) => Params(new
    {
        recordName = id, recordType = "Note", recordChangeTag = tag,
        fields = new
        {
            TitleEncrypted = Bytes(text.Split('\n')[0]),
            TextDataEncrypted = new { type = "ENCRYPTED_BYTES", value = AppleDocument.Encode(text) },
            Folder = CloudKit.Reference("folder"), CreationDate = CloudKit.Number(123), ModificationDate = CloudKit.Number(456)
        }
    });

    public static async Task RunAsync(Action<bool, string> check)
    {
        // REAL_PLAIN_NOTE from icloud-md. See THIRD-PARTY-NOTICES.md.
        const string captured =
            "eJzjYBA6wMTBIMAgtZNJyD0ktbhEwS+/JJUrJCOzWAGIEhVKQGJ5QDGF0uLUFIW0/CKwUGZeukJ+aYlCQmZyTn5pii5IRbFucWVecgKXlAAXC8hMoKlgWo" +
            "MRLMIIFOGWAtMaTFARcQEdqAgzVMRVgAMqwgIVCRZghIqwQkV8BdigImxSQmARZwEmiIgCowY7VIwbZhtQjAOqUwxuFqeUGBcH0HX/gYAf6FI4W0mGS4pL" +
            "YFegMuu3GeHWniE5925+eFEkxMQRAsSMWhwcXEIgX7EAWbZAFrMACwANjjft";
        var (capturedText, editable) = AppleDocument.ReadNote(captured);
        check(editable && capturedText!.StartsWith("Test Note\n"), "Read web-client title and body styles");
        var changed = AppleDocument.EditNote(captured, "改名" + capturedText![9..]);
        check(AppleDocument.ReadNote(changed) == ("改名" + capturedText[9..], true), "Edit a captured Notes document");
        var raw = new MemoryStream();
        using (var input = new System.IO.Compression.ZLibStream(new MemoryStream(Convert.FromBase64String(captured)), System.IO.Compression.CompressionMode.Decompress))
            input.CopyTo(raw);
        var heading = raw.ToArray();
        var style = heading.AsSpan().IndexOf(new byte[] { 0x12, 4, 8, 0, 16, 4 });
        heading[style + 3] = 1;
        check(AppleDocument.ReadNote(Convert.ToBase64String(heading)) == (capturedText, false), "Heading style previews without flattening");
        var blob = AppleDocumentEditingChecks.NativeDocument;
        check(AppleDocument.ReadNote(blob) == ("Old_Name", true), "Native document with history is editable");
        foreach (var text in new[] { "Old_📝Name", "Old_🛫Name", "Old_Name", "Old_Name\n第二行", "New_Name\n第二行", "标题\n\nCafé", "📚", "📖", "📖✨" })
        {
            blob = AppleDocument.EditNote(blob, text);
            check(AppleDocument.ReadNote(blob) == (text, true), "Notes retain valid UTF-16 history after multiple edits");
        }
        check(!AppleDocument.ReadNote("broken").Editable, "Unknown documents cannot be edited");
        check(!AppleDocument.ReadNote(AppleDocument.Encode("A\uFFFC")).Editable, "Inline objects are read-only");
        foreach (var field in new[] { "FirstAttachmentThumbnail", "TextDataAsset", "FirstAttachmentUTIEncrypted", "CryptoWrappedKey", "Attachments" })
        {
            var unsafeRecord = Record("unsafe", "body", "r1");
            unsafeRecord["fields"]![field] = Bytes("attachment");
            check(!NotesSync.Parse(unsafeRecord).Editable, "Protect " + field);
        }

        var directory = Directory.CreateTempSubdirectory("notes-tests-");
        try
        {
            var path = Path.Combine(directory.FullName, "cache.db");
            using (var legacy = new Cache(path))
            {
                legacy.Execute("ALTER TABLE apple_notes DROP COLUMN document");
                legacy.Execute("""
                    INSERT INTO apple_notes(id,kind,title,body,snippet,modified,tag,editable)
                    VALUES('phone','Note','旧标题','离线缓存','',0,'old',1)
                    """);
            }
            using var cache = new Cache(path);
            cache.SaveAccount("notes@example.invalid", ICloudRegion.Worldwide, "error");
            cache.SetMeta("sync_cursor", "reminders-only");
            var scope = cache.ReadNotes(new()).Required("scope");
            check(cache.NoteIndex().Count == 0, "Planner skips a legacy row without its protected-content status");
            var phone = Record("phone", "购物\n冬季手套", "phone1");
            var folder = J.Node(new { recordName = "folder", recordType = "Folder", fields = new { TitleEncrypted = Bytes("家庭") } });
            var rich = Record("rich", "image\uFFFC", "r1");
            var writes = 0;
            var failPage = true;
            var conflict = false;
            var expire = false;
            var loseAck = false;
            var offline = false;
            var lookups = 0;
            JsonNode? lastWrite = null, created = null;
            using var auth = new AppleAuth(Params(new { webservices = new { ckdatabasews = new { url = "https://p01.icloud.com" } } }),
                () => new ScriptHandler(async request =>
                {
                    var path = request.RequestUri!.AbsolutePath;
                    check(path.StartsWith("/database/1/com.apple.notes/production/private/"), "Only use the Notes container");
                    var body = J.Parse(await request.Content!.ReadAsStringAsync())!;
                    HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = new StringContent(J.Node(value).ToJsonString()) };
                    if (path.EndsWith("/changes/zone"))
                    {
                        var zone = body.Array("zones")[0]!;
                        check(zone["zoneID"].Text("zoneName") == "Notes" && zone.Flag("reverse"), "Private Notes zone");
                        if (expire)
                        {
                            expire = false;
                            return Reply(new { zones = new[] { new { serverErrorCode = "CHANGE_TOKEN_EXPIRED" } } });
                        }
                        var cursor = zone.Text("syncToken");
                        if (cursor == null)
                            return Reply(new { zones = new[] { new { records = new[] { folder, phone }, moreComing = true, syncToken = "p2" } } });
                        if (cursor == "p2" && failPage)
                            return Reply(new { zones = new[] { new { records = Array.Empty<object>(), moreComing = true, syncToken = "p2" } } });
                        var records = cursor == "p2" ? new[] { rich } : new[] { phone, J.Node(new { recordName = "rich", deleted = true }) };
                        return Reply(new { zones = new[] { new { records, syncToken = "done" } } });
                    }
                    check(body["zoneID"].Text("zoneName") == "Notes", "Notes write zone");
                    if (path.EndsWith("/records/lookup"))
                    {
                        lookups++;
                        if (offline) return new(HttpStatusCode.ServiceUnavailable);
                        var requested = body.Array("records")[0].Text("recordName");
                        if (requested != "phone" && created != null) return Reply(new { records = new[] { created } });
                        return Reply(new { records = new[] { phone } });
                    }
                    check(path.EndsWith("/records/modify") && body.Flag("atomic"), "Atomic Notes write");
                    writes++;
                    var op = body.Array("operations").Single()!;
                    lastWrite = op["record"]!;
                    check(!lastWrite["fields"]!.AsObject().Any(pair => pair.Key is "TextDataAsset" or "FirstAttachmentThumbnail"
                        or "FirstAttachmentUTIEncrypted" or "Attachments"), "Do not clear unrelated attachment or asset fields");
                    var id = lastWrite.Required("recordName");
                    check(op.Text("operationType") == (id == "phone" ? "update" : "create"), "Never force-update or hard-delete");
                    if (conflict) return Reply(new { records = new[] { new { recordName = id, serverErrorCode = "CONFLICT" } } });
                    if (loseAck)
                    {
                        created = lastWrite.DeepClone();
                        created["recordType"] = "Note";
                        created["recordChangeTag"] = "created";
                        return Reply(new { records = Array.Empty<object>() });
                    }
                    if (id == "phone")
                    {
                        check(lastWrite.Text("recordChangeTag") == phone.Text("recordChangeTag"), "Compare change tag during modify");
                        foreach (var entry in lastWrite["fields"]!.AsObject())
                            phone["fields"]![entry.Key] = entry.Value?.DeepClone();
                        phone["recordChangeTag"] = "saved" + writes;
                    }
                    return Reply(new { records = new[] { new { recordName = id, recordChangeTag = "saved" + writes } } });
                }));
            var sync = new NotesSync(new CloudKit(auth), cache);
            Task<JsonNode> Pull() => sync.Run("sync_notes", Params(new { scope }), default);
            async Task Reject(Task action, string code)
            {
                try { await action; check(false, "Unexpected Notes success " + code); }
                catch (CoreException ex) { check(ex.Code == code, "Expected Notes error " + code); }
            }

            var old = Params(new { scope, id = "phone" });
            var preview = cache.ReadNote(old);
            check(preview.Flag("needs_document") && preview.Text("body") == "离线缓存" &&
                !preview.Flag("editable") && !preview.Flag("can_trash"), "Old cache remains readable without unsafe writes");
            offline = true;
            try { await sync.Run("fetch_note", old, default); check(false, "Offline fetch succeeded"); }
            catch (CoreException) { check(cache.ReadNote(old).Text("body") == "离线缓存", "Failed migration lookup keeps old text"); }
            offline = false;
            var fetched = await sync.Run("fetch_note", old, default);
            var attempts = lookups;
            await sync.Run("fetch_note", old, default);
            check(fetched.Text("tag") == "phone1" && fetched.Flag("editable") && !fetched.Flag("needs_document") &&
                attempts == lookups, "Fetch original once on first online open");
            cache.Execute("DELETE FROM apple_notes");
            await Reject(Pull(), "NOTES_ERROR");
            check(cache.Meta("notes_cursor") == null && cache.ReadNotes(new()).Array("items").Count == 0, "Failed pagination commits nothing");
            failPage = false;
            await Pull();
            var list = cache.ReadNotes(Params(new { scope, folder = "folder", search = "冬季" }));
            check(list.Array("folders").Single().Text("title") == "家庭" && list.Array("items").Single().Text("id") == "phone", "Search cached body in folder");
            check(cache.ReadNotes(Params(new { search = "%" })).Array("items").Count == 0, "Literal search");
            var noteIndex = cache.NoteIndex();
            check(noteIndex.All(item => item is JsonObject row && row.Count == 3 &&
                row.ContainsKey("id") && row.ContainsKey("title") && row.ContainsKey("modified")) &&
                noteIndex.Any(item => item.Text("id") == "phone" && item.Text("title") == "购物" && item.Number("modified") == 456),
                "Planner exposes only cached note titles, IDs and modification dates");
            var locked = Record("locked", "Hidden title", "r1");
            locked["fields"]!["CryptoSalt"] = Bytes("locked");
            cache.ApplyNotes([NotesSync.Parse(locked)], null, false, default, scope);
            check(cache.NoteIndex().All(row => row.Text("id") != "locked"), "Locked titles do not appear on other pages");
            check(cache.ReadNotes(Params(new { calendar_only = true })).Array("items").Select(row => row.Text("id"))
                    .SequenceEqual(noteIndex.Select(row => row.Text("id"))) &&
                cache.ReadNotes(new()).Array("items").Any(row => row.Text("id") == "locked"),
                "Calendar results match the preview index while All notes keeps its usual contents");
            cache.Execute("DELETE FROM apple_notes WHERE id='locked'");
            await Reject(sync.Run("save_note", Params(new { scope, id = "rich", tag = "r1", body = "x" }), default), "READ_ONLY");
            phone = Record("phone", "Phone edit", "phone2");
            await Reject(sync.Run("save_note", Params(new { scope, id = "phone", tag = "phone1", body = "overwrite" }), default), "CONFLICT");
            check(writes == 0, "Read-only and stale drafts never reach modify");
            await Pull();
            check(cache.ReadNotes(new()).Array("items").Single().Text("title") == "Phone edit", "Delta replaces phone edits and removes tombstones");
            expire = true;
            await Pull();
            check(cache.ReadNotes(new()).Array("items").Count == 2 && cache.Meta("sync_cursor") == "reminders-only", "Expired Notes token refetch is isolated");
            var draft_id = Guid.NewGuid().ToString("D");
            var newNote = Params(new { scope, draft_id, folder = "folder", body = "标题\r\nHello 📝" });
            loseAck = true;
            await Reject(sync.Run("save_note", newNote, default), "NOTES_ERROR");
            check(cache.ReadNotes(new()).Array("items").Count == 2 && writes == 1, "Missing ack does not cache or replay a create");
            loseAck = false;
            await sync.Run("save_note", newNote, default);
            check(writes == 1, "Lost create acknowledgment is resolved by stable ID without another modify");
            check(cache.ReadNote(Params(new { scope, id = draft_id })).Text("body") == "标题\nHello 📝" &&
                CloudKit.Field(lastWrite!, "Folder").Text("recordName") == "folder", "Create in selected folder with LF text");
            var edit = Params(new { scope, id = "phone", tag = "phone2", body = "Windows\n编辑 📝" });
            conflict = true;
            await Reject(sync.Run("save_note", edit, default), "CONFLICT");
            check(cache.ReadNote(edit).Text("body") == "Phone edit", "Modify conflict preserves cached version");
            conflict = false;
            await sync.Run("save_note", edit, default);
            check(cache.ReadNote(edit).Text("body") == "Windows\n编辑 📝" && CloudKit.Int(phone, "CreationDate") == 123, "Edits retain creation time");
            var baseTag = phone.Text("recordChangeTag");
            var basis = AppleDocument.ParseNote(phone["fields"]!["TextDataEncrypted"].Text("value"));
            var changes = NoteChanges.Between(basis.Text!, basis.Spans, "Windows\n本地", []);
            var request = Params(new { scope, id = "phone", tag = baseTag, merge = true, changes });
            phone = Record("phone", "Windows\n云端", "overlap");
            var prior = writes;
            await Reject(sync.Run("save_note", request, default), "CONFLICT");
            check(writes == prior && (await sync.Run("latest_note", old, default)).Text("body") == "Windows\n云端",
                "Overlapping edits keep both versions available for comparison");
            phone = Record("phone", "手机\n编辑 📝", "separate");
            request["merge"] = false;
            await Reject(sync.Run("save_note", request, default), "CONFLICT");
            check(writes == prior, "Replacement never auto-merges a newer remote version");
            request["merge"] = true;
            await sync.Run("save_note", request, default);
            check(cache.ReadNote(old).Text("body") == "手机\n本地" && lastWrite!.Text("recordChangeTag") == "separate",
                "Disjoint paragraphs are merged with latest tag");
            var versions = cache.NoteVersions(old).AsArray();
            check(versions.Count >= 3 && versions[0].Text("source") == "save" &&
                cache.NoteVersion(Params(new { scope, id = "phone", seq = versions[0].Number("seq") })).Text("body") == "手机\n编辑 📝",
                "Capture both the base and remote version before merging");
            using (var reopened = new Cache(path))
                check(reopened.NoteVersions(old).AsArray().Count == versions.Count && reopened.NoteStorage(old).Number("bytes") > 0,
                    "History and usage survive restart");
            phone = Record("phone", NoteFormattingChecks.Text, "formatted");
            phone["fields"]!["TextDataEncrypted"]!["value"] = NoteFormattingChecks.Sample;
            await Pull();
            var richEdit = Params(new { scope, id = "phone", tag = "formatted",
                changes = new { edits = Array.Empty<object>(), formats = Array.Empty<object>() } });
            var count = writes;
            var cached = cache.ReadNote(richEdit);
            check(cached.Array("spans").Count == 5 && cached.Flag("editable") && cached["document"] == null &&
                cache.ReadNotes(Params(new { search = "中文" })).Array("items").Count == 1, "Cached styles and plain text search");
            await sync.Run("save_note", richEdit, default);
            check(writes == count, "No-op does not send records/modify");
            richEdit["changes"]!["edits"] = J.Node(new[] { new { start = 6, removed = 9, text = "新正文📝" } });
            phone["fields"]!["Attachments"] = Bytes("external");
            await Reject(sync.Run("save_note", richEdit, default), "READ_ONLY");
            phone["fields"]!.AsObject().Remove("Attachments");
            phone["fields"]!["TextDataEncrypted"]!["value"] = AppleDocument.Encode(NoteFormattingChecks.Text);
            await Reject(sync.Run("save_note", richEdit, default), "CONFLICT");
            phone["fields"]!["TextDataEncrypted"]!["value"] = NoteFormattingChecks.Sample;
            try { await sync.Run("save_note", richEdit, new CancellationToken(true)); check(false, "Cancelled save proceeded"); }
            catch (OperationCanceledException) { check(writes == count, "Unsafe, stale and cancelled saves never submit"); }
            await sync.Run("save_note", richEdit, default);
            var saved = AppleDocument.ParseNote(phone["fields"]!["TextDataEncrypted"].Text("value"));
            check(saved.Editable && saved.Text == "标题\n重要\n新正文📝\n总结\n" &&
                saved.Spans.Contains(new(3, 2, NoteStyle.Bold)) && saved.Spans[0].Style == NoteStyle.Title &&
                lastWrite!["fields"]!["TitleEncrypted"] == null && lastWrite["fields"]!["Folder"] == null &&
                cache.ReadNote(old).Text("folder") == "folder", "Rich body update leaves title and folder intact even with tag-only ack");
            phone["recordChangeTag"] = "newtitle";
            phone["fields"]!["TitleEncrypted"] = Bytes("手机新标题");
            phone["fields"]!["TextDataEncrypted"]!["value"] = AppleDocument.EditNote(
                phone["fields"]!["TextDataEncrypted"].Text("value"), saved.Text!.Replace("标题", "手机新标题"));
            await Pull();
            check(cache.ReadNote(old).Text("title") == "手机新标题" && cache.ReadNote(old).Text("tag") == "newtitle",
                "Incremental refresh picks up title edited on phone");
            var formatOnly = Params(new { scope, id = "phone", tag = "newtitle",
                changes = new { edits = Array.Empty<object>(), formats = new[] { new { start = 6, length = 2, style = 3 } } } });
            await sync.Run("save_note", formatOnly, default);
            check(lastWrite!["fields"]!.AsObject().Count == 2 &&
                AppleDocument.ParseNote(phone["fields"]!["TextDataEncrypted"].Text("value")).Spans
                    .Contains(new(6, 2, NoteStyle.Bold | NoteStyle.Italic)),
                "Format-only save updates document and modification date without rewriting title or snippet");
            phone = Record("phone", NoteFormattingChecks.ListText, "checklist");
            phone["fields"]!["TextDataEncrypted"]!["value"] = NoteFormattingChecks.ListSample;
            await Pull();
            var checklist = cache.ReadNote(old);
            check(checklist.Flag("can_check") && checklist.Flag("editable") && checklist.Flag("can_trash") &&
                checklist.Array("spans")[2]!["List"].Text("Id") == NoteFormattingChecks.Second,
                "Checklist can be checked but not replaced with plain text");
            count = writes;
            var tick = Params(new { scope, id = "phone", tag = "checklist",
                checks = new Dictionary<string, bool> { [NoteFormattingChecks.Second] = true } });
            await Reject(sync.Run("save_note", Params(new { scope, id = "phone", tag = "checklist", body = "plain" }), default), "READ_ONLY");
            await Reject(sync.Run("save_note", Params(new { scope, id = "phone", tag = "checklist", checks = new { missing = true } }), default), "READ_ONLY");
            phone["recordChangeTag"] = "changed";
            await Reject(sync.Run("save_note", tick, default), "CONFLICT");
            check(writes == count, "Old tags, missing items and plain text do not modify a checklist");
            phone["recordChangeTag"] = "checklist";
            await sync.Run("save_note", tick, default);
            var checkedNote = cache.ReadNote(old);
            check(checkedNote.Text("body") == NoteFormattingChecks.ListText && checkedNote.Array("spans")[2]!["List"].Flag("Done") &&
                checkedNote.Array("spans")[3]!["List"].Flag("Done") && lastWrite!["fields"]!.AsObject().Count == 2,
                "Checking an item submits only the updated document and time and survives a tag-only reply");
            tick["tag"] = phone.Text("recordChangeTag");
            await sync.Run("save_note", tick, default);
            check(writes == count + 1, "Reapplying the same check is a no-op");
            var mixed = AppleDocument.ParseNote(phone["fields"]!["TextDataEncrypted"].Text("value"));
            var editedRows = mixed.Spans.Select(span => span.List?.Id == NoteFormattingChecks.Second
                ? span with { List = span.List with { Level = 2, Done = false }, Link = span.Start == 5 ? "https://example.org/" : null }
                : span).ToArray();
            var mixedRequest = Params(new { scope, id = "phone", tag = phone.Text("recordChangeTag"),
                changes = NoteChanges.Between(mixed.Text!, mixed.Spans, mixed.Text!.Replace("乙", "改"), editedRows) });
            await sync.Run("save_note", mixedRequest, default);
            var savedRows = AppleDocument.ParseNote(phone["fields"]!["TextDataEncrypted"].Text("value"));
            check(savedRows.Text!.Contains("改📝") && savedRows.Spans.SequenceEqual(editedRows) &&
                cache.ReadNote(old).Array("spans")[2].Text("Link") == "https://example.org/",
                "Save checklist text, link, indentation and check state together and reread from SQLite");
            var oldCopy = cache.NoteVersions(old).AsArray()[0]!;
            var restored = cache.NoteVersion(Params(new { scope, id = "phone", seq = oldCopy.Number("seq") }));
            var newId = Guid.NewGuid().ToString("D");
            var originalPhone = phone.ToJsonString();
            await sync.Run("save_note", Params(new { scope, draft_id = newId, folder = "folder",
                changes = NoteChanges.Between("", [], restored.Text("body")!, mixed.Spans) }), default);
            check(phone.ToJsonString() == originalPhone && cache.ReadNote(Params(new { scope, id = newId }))
                .Array("spans")[2]!["List"].Flag("Done"), "Restoring a checked version as copy preserves the original");
            var trash = Params(new { scope, id = "phone", tag = phone.Text("recordChangeTag"), confirmed = true });
            await sync.Run("delete_note", trash, default);
            check(lastWrite!["fields"]!["TextDataEncrypted"] == null, "Trash moves only, without rewriting the document");
            check(CloudKit.Field(phone, "Folder").Text("recordName") == NotesSync.Trash && CloudKit.Int(phone, "Deleted") == 0, "Delete moves to Recently Deleted");
            await Reject(Task.Run(() => cache.ReadNote(trash)), "CONFLICT");
            var archived = cache.NoteVersions(old).AsArray();
            var lastVersion = cache.NoteVersion(Params(new { scope, id = "phone", seq = archived[0].Number("seq") }));
            check(archived[0].Text("source") == "delete" && lastVersion.Array("spans")[2].Text("Link") == "https://example.org/",
                "Deleting a note keeps a restorable local rich version");
            check(cache.NoteStorage(old).Number("total") == archived.Count, "Snapshots are deduplicated by note and version");
            cache.SetMeta("signed_out", "1");
            await Reject(Task.Run(() => cache.ReadNotes(new())), "AUTH_REQUIRED");
            await Reject(Task.Run(() => cache.NoteIndex()), "AUTH_REQUIRED");
            cache.SetMeta("signed_out", null);
            cache.SaveAccount("other@example.invalid", ICloudRegion.Worldwide, "error");
            check(cache.ReadNotes(new()).Array("items").Count == 0 && cache.Meta("notes_cursor") == null, "Account switch purges Notes");
            check(cache.Query("SELECT * FROM note_versions").Count == 0, "Account switch purges versions");
            await Reject(Task.Run(() => cache.NoteVersions(old)), "CONFLICT");
            await Reject(sync.Run("save_note", newNote, default), "CONFLICT");
            var versionScope = cache.NotesScope();
            var limits = Params(new { scope = versionScope });
            for (int i = 0; i < 53; i++)
                cache.ApplyNotes([NotesSync.Parse(Record("paged", $"note{i}", $"tag{i}"))], "region", i % 2 == 0, default);
            var page = cache.NoteVersions(limits).AsArray();
            check(page.Count == 50 && cache.NoteVersions(Params(new { scope = versionScope, before = page[^1].Number("seq") }))
                .AsArray().Count == 2, "Full and incremental pulls preserve distinct versions and support paging");
            await Reject(Task.Run(() => cache.NoteStorage(Params(new { scope, confirmed = true }))), "CONFLICT");
            check(cache.NoteStorage(limits).Number("total") == 52, "Stale scope cannot clear history");
            check(cache.NoteStorage(Params(new { scope = versionScope, confirmed = true })).Number("total") == 0 &&
                cache.ReadNote(Params(new { scope = versionScope, id = "paged" })).Text("body") == "note52",
                "Explicitly clear only versions without changing notes");
            cache.ApplyNotes([NotesSync.Parse(Record("paged", "new", "next"))], "region", false, default);
            var shared = Record("paged", "restricted", "private");
            shared["share"] = new JsonObject();
            cache.ApplyNotes([NotesSync.Parse(shared)], "region", false, default);
            check(cache.NoteStorage(limits).Number("total") == 0, "Shared transition removes old private history");
            cache.ApplyNotes([NotesSync.Parse(rich)], "region", false, default);
            var oldScope = cache.NotesScope();
            cache.SaveAccount("other@example.invalid", ICloudRegion.MainlandChina, "error");
            check(cache.Query("SELECT document FROM apple_notes").Count == 0 && cache.NotesScope() != oldScope,
                "Region switch removes cached originals and changes scope");
            await Reject(Task.Run(() => cache.ApplyNotes([NotesSync.Parse(rich)], "late", false, default, oldScope)), "CONFLICT");
            cache.ApplyNotes([NotesSync.Parse(rich)], "another", false, default);
            cache.Clear(false);
            check(cache.ReadNotes(new()).Array("items").Count == 0 && cache.Meta("notes_cursor") == null, "Clear app cache includes Notes");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(true);
        }
    }
}
