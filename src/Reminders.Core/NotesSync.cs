using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed record NoteRow(string Id, string Kind, string? Folder, string Title, string Body, string Snippet,
    long Modified, string? Tag, bool Editable, bool Removed, string Document = "", bool Restricted = false);

internal sealed class NotesSync(CloudKit cloud, Cache cache)
{
    internal const string DefaultFolder = "DefaultFolder-CloudKit";
    internal const string Trash = "TrashFolder-CloudKit";
    private const int MaxTextBytes = 512 * 1024;
    private static JsonNode Zone => J.Node(new { zoneName = "Notes" });
    private static readonly JsonSerializerOptions ChangeJson = new() { PropertyNameCaseInsensitive = true };

    internal static CoreException Conflict() =>
        new CoreException("CONFLICT", "The note changed in iCloud.").WithPresentation("NotesConflict");
    private static CoreException Invalid() =>
        new CoreException("NOTES_ERROR", "Invalid Notes response.").WithPresentation("NotesError");
    private static CoreException ReadOnlyNote() =>
        new CoreException("READ_ONLY", "This note is read-only.").WithPresentation("NotesReadOnly");

    internal async Task<JsonNode> Run(string method, JsonObject p, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scope = cache.NotesScope(p.Required("scope"));
        try
        {
            if (method == "latest_note")
            {
                var row = Parse(await Lookup(p.Required("id"), token));
                cache.NotesScope(scope);
                if (row.Removed || !row.Editable) throw Conflict();
                return J.Node(new { body = row.Body, spans = AppleDocument.ParseNote(row.Document).Spans });
            }
            if (method == "fetch_note")
            {
                var cached = cache.ReadNote(p);
                if (!cached.Flag("needs_document")) return cached;
                var remote = Parse(await Lookup(p.Required("id"), token));
                if (remote.Kind != "Note" || remote.Removed) throw Conflict();
                if (cache.ReadNote(p).Flag("needs_document"))
                    cache.ApplyNotes([remote], null, false, token, scope);
                return cache.ReadNote(p);
            }
            if (method == "sync_notes")
            {
                var cursor = cache.Meta("notes_cursor");
                try { await Pull(cursor, scope, token); }
                catch (CoreException ex) when (ex.Code == "NOTES_CURSOR" && cursor != null)
                {
                    await Pull(null, scope, token);
                }
                return J.Node(new { synced = true });
            }
            return await Write(p, method == "delete_note", token);
        }
        catch (CoreException ex) when (ex.Code == "CONFLICT") { throw Conflict(); }
    }

    private static JsonNode Check(JsonNode? record)
    {
        if (record is not JsonObject) throw Invalid();
        switch (record.Text("serverErrorCode"))
        {
            case null: return record;
            case "CHANGE_TOKEN_EXPIRED": case "SYNC_TOKEN_EXPIRED": case "INVALID_SYNC_TOKEN":
                throw new CoreException("NOTES_CURSOR", "Expired Notes cursor.").WithPresentation("NotesError");
            case "CONFLICT": case "SERVER_RECORD_CHANGED": case "NOT_FOUND": case "UNKNOWN_ITEM": throw Conflict();
            case "AUTHENTICATION_REQUIRED": case "AUTHENTICATION_FAILED":
                throw new CoreException("AUTH_REQUIRED", "iCloud session expired.").WithPresentation("ErrorICloudSessionExpired");
            default: throw Invalid();
        }
    }

    private async Task Pull(string? cursor, string scope, CancellationToken token)
    {
        var seen = new HashSet<string>();
        var changes = new Dictionary<string, (NoteRow Row, long Timestamp, bool Tombstone)>();
        var marker = cursor;
        if (marker != null) seen.Add(marker);
        while (true)
        {
            // A field projection can hide password and attachment metadata.
            var zone = J.Node(new { zoneID = Zone, desiredRecordTypes = new[] { "Note", "Folder" }, reverse = true });
            if (marker != null) zone["syncToken"] = marker;
            var result = Check(await cloud.Post("changes/zone", new JsonObject { ["zones"] = new JsonArray(zone) }, token, notes: true));
            var zoneResult = result.Array("zones").FirstOrDefault();
            if (cursor != null && zoneResult.Text("serverErrorCode") == "BAD_REQUEST")
                throw new CoreException("NOTES_CURSOR", "Invalid Notes cursor.").WithPresentation("NotesError");
            var page = Check(zoneResult);
            if (page["records"] is not JsonArray records || string.IsNullOrEmpty(page.Text("syncToken"))) throw Invalid();
            foreach (var item in records)
            {
                token.ThrowIfCancellationRequested();
                var record = Check(item);
                var row = Parse(record);
                var timestamp = record["modified"].Number("timestamp", row.Modified);
                var tombstone = record.Flag("deleted");
                if (changes.TryGetValue(row.Id, out var old) && !tombstone &&
                    (old.Tombstone || old.Timestamp > timestamp)) continue;
                changes[row.Id] = (row, timestamp, tombstone);
            }
            marker = page.Text("syncToken");
            if (!page.Flag("moreComing")) break;
            if (seen.Count >= 1000 || !seen.Add(marker!)) throw Invalid();
        }
        // No cursor or cached content is changed if a later page fails.
        cache.ApplyNotes(changes.Values.Select(v => v.Row), marker, cursor == null, token, scope);
    }

    private static string Decode(JsonNode record, string field)
    {
        if (record["fields"]?[field].Text("value") is not { } value) return "";
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value)); }
        catch (Exception e) when (e is FormatException or DecoderFallbackException) { return ""; }
    }

    internal static NoteRow Parse(JsonNode record)
    {
        var id = record.Text("recordName");
        if (string.IsNullOrEmpty(id)) throw Invalid();
        var kind = record.Text("recordType") ?? "";
        if (record.Flag("deleted") || id == Trash || CloudKit.Int(record, "Deleted") != 0)
            return new(id, kind, null, "", "", "", 0, null, false, true);
        if (kind is not ("Note" or "Folder") || record["fields"] is not JsonObject fields) throw Invalid();
        var folders = CloudKit.Field(record, "Folders") as JsonArray;
        var folder = kind == "Folder" ? CloudKit.Field(record, "ParentFolder").Text("recordName") :
            CloudKit.Field(record, "Folder").Text("recordName") ?? folders?.FirstOrDefault().Text("recordName") ?? DefaultFolder;
        var tag = record.Text("recordChangeTag");
        var title = Decode(record, "TitleEncrypted");
        var snippet = Decode(record, "SnippetEncrypted");
        var locked = fields.Any(f => (f.Key.StartsWith("Crypto", StringComparison.Ordinal) ||
            f.Key.Contains("Password", StringComparison.Ordinal)) && f.Value?["value"] != null && f.Value.Number("value", 1) != 0);
        var blob = fields["TextDataEncrypted"].Text("value");
        var doc = AppleDocument.ParseNote(locked ? null : blob);
        var text = doc.Text;
        if (title.Length == 0 && !string.IsNullOrWhiteSpace(text)) title = Limit(text.TrimStart().Split('\n', 2)[0], 76);
        var writable = !locked && record["share"] == null && (kind == "Folder" ||
            ((doc.Editable || doc.CanCheck) && Encoding.UTF8.GetByteCount(text!) <= MaxTextBytes && !string.IsNullOrEmpty(tag) && folders is not { Count: > 1 } &&
             CloudKit.Field(record, "TextDataAsset") == null && CloudKit.Field(record, "FirstAttachmentThumbnail") == null &&
             CloudKit.Field(record, "FirstAttachmentUTIEncrypted") == null &&
             CloudKit.Field(record, "Attachments") is null or JsonArray { Count: 0 }));
        return new(id, kind, folder, title, locked ? "" : text ?? snippet, locked ? "" : snippet,
            CloudKit.Int(record, "ModificationDate"), tag, writable,
            folder == Trash || folders?.Any(f => f.Text("recordName") == Trash) == true,
            locked || kind != "Note" || text == null ? "" : blob!, locked || record["share"] != null);
    }

    private async Task<JsonNode> Lookup(string id, CancellationToken token) =>
        await FindNote(id, token) ?? throw Conflict();

    private async Task<JsonNode?> FindNote(string id, CancellationToken token)
    {
        var response = Check(await cloud.Post("records/lookup", J.Node(new { zoneID = Zone, records = new[] { new { recordName = id } } }), token, notes: true));
        if (response.Array("records") is not [{ } result]) throw Invalid();
        if (result.Text("recordName") == id && result.Text("serverErrorCode") is "NOT_FOUND" or "UNKNOWN_ITEM")
            return null;
        var record = Check(result);
        if (record.Text("recordName") != id) throw Invalid();
        return record;
    }

    private async Task<JsonNode> Write(JsonObject p, bool delete, CancellationToken token)
    {
        var create = !delete && p["id"] == null;
        var checks = p["checks"];
        if (checks != null && (create || delete || p["changes"] != null || p["body"] != null)) throw ReadOnlyNote();
        var id = create ? p.Required("draft_id", 36) : p.Required("id");
        if (create && !Guid.TryParseExact(id, "D", out _)) throw Invalid();
        var tag = create ? null : p.Required("tag");
        var folder = create ? p.Required("folder") : Trash;
        JsonNode? current = null;
        NoteRow? remote = null;
        string? basis = null;
        var scope = p.Required("scope");
        if (create)
        {
            var target = cache.Query("SELECT editable FROM apple_notes WHERE kind='Folder' AND id=@p0", folder).FirstOrDefault();
            if (folder == Trash || (target == null ? folder != DefaultFolder : !target.Flag("editable"))) throw ReadOnlyNote();
        }
        else
        {
            if (delete && !p.Flag("confirmed")) throw CoreException.Bad("Confirm deletion.").WithPresentation("NotesTrash");
            var cached = cache.ReadNote(p);
            if (cached.Text("tag") != tag) throw Conflict();
            if (!cached.Flag(delete ? "can_trash" : checks != null ? "can_check" : "editable")) throw ReadOnlyNote();
            current = await Lookup(id, token);
            remote = Parse(current);
            if (remote.Kind != "Note" || remote.Removed) throw Conflict();
            if (!remote.Editable) throw ReadOnlyNote();
            var cachedBlob = cache.Query("SELECT document FROM apple_notes WHERE id=@p0 AND tag=@p1", id, tag)
                .FirstOrDefault().Text("document") ?? throw Conflict();
            if (remote.Tag != tag)
            {
                if (delete || p["changes"] == null || !p.Flag("merge") || remote.Folder != cached.Text("folder")) throw Conflict();
                basis = cachedBlob;
                tag = remote.Tag;
            }
            else if (remote.Document != cachedBlob || remote.Body != cached.Text("body")) throw Conflict();
        }

        string? submittedText = null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var fields = new JsonObject { ["ModificationDate"] = Value(now) };
        if (create || delete)
        {
            var reference = new { recordName = folder, action = "VALIDATE", zoneID = Zone };
            fields["Folder"] = Value(reference);
            fields["Folders"] = Value(new[] { reference });
            fields[create ? "CreationDate" : "FoldersModificationDate"] = Value(now);
        }
        if (!delete)
        {
            var original = current?["fields"]?["TextDataEncrypted"].Text("value");
            string document;
            try
            {
                if (checks != null)
                {
                    var states = checks.Deserialize<Dictionary<string, bool>>() ?? throw new InvalidDataException();
                    document = AppleDocument.CheckItems(original!, states);
                }
                else if (p["changes"] is { } changes)
                {
                    var patch = changes.Deserialize<NoteChanges>(ChangeJson) ?? throw new InvalidDataException();
                    if (basis != null)
                    {
                        var local = AppleDocument.ParseNote(AppleDocument.EditNote(basis, patch));
                        patch = NoteMerge.Merge(AppleDocument.ParseNote(basis), local, AppleDocument.ParseNote(original));
                    }
                    document = AppleDocument.EditNote(original, patch);
                }
                else
                {
                    var body = p.Required("body", MaxTextBytes).Replace("\r\n", "\n").Replace('\r', '\n');
                    document = AppleDocument.EditNote(original, body);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or OverflowException or EncoderFallbackException)
            { throw ReadOnlyNote(); }
            if (original == document)
            {
                if (basis != null) cache.ApplyNotes([remote!], null, false, token, scope);
                return J.Node(new { id });
            }
            var savedDoc = AppleDocument.ParseNote(document);
            var text = savedDoc.Text;
            if (!(checks != null ? savedDoc.CanCheck : savedDoc.Editable) || string.IsNullOrWhiteSpace(text) ||
                Encoding.UTF8.GetByteCount(text) > MaxTextBytes)
                throw ReadOnlyNote();
            if (create && cache.PendingCreate(scope, id))
            {
                if (await FindNote(id, token) is { } found)
                {
                    var existing = Parse(found);
                    if (existing.Removed || !existing.Editable || existing.Folder != folder ||
                        !NoteMerge.Equivalent(savedDoc, AppleDocument.ParseNote(existing.Document))) throw Conflict();
                    cache.ApplyNotes([existing], null, false, token, scope);
                    return J.Node(new { id });
                }
            }
            submittedText = text;
            var title = Limit(text.Split('\n', 2)[0], 76);
            var snippet = Limit(text[title.Length..].TrimStart().Split('\n', 2)[0], 500);
            if (remote == null || text.Split('\n', 2)[0] != remote.Body.Split('\n', 2)[0])
                fields["TitleEncrypted"] = Value(Convert.ToBase64String(Encoding.UTF8.GetBytes(title)));
            if (remote == null || (text != remote.Body && snippet != remote.Snippet))
                fields["SnippetEncrypted"] = Value(Convert.ToBase64String(Encoding.UTF8.GetBytes(snippet)));
            fields["TextDataEncrypted"] = Value(document);
        }
        token.ThrowIfCancellationRequested();
        cache.BeforeNoteWrite(scope, id, remote, delete);
        var operation = CloudKit.Operation(create ? "create" : "update", id, tag, fields, "Note", current?["parent"].Text("recordName"));
        var response = Check(await cloud.Post("records/modify", J.Node(new { zoneID = Zone, atomic = true, operations = new[] { operation } }), token, notes: true));
        var ack = Check(response.Array("records").FirstOrDefault());
        if (ack.Text("recordName") != id || string.IsNullOrEmpty(ack.Text("recordChangeTag"))) throw Invalid();
        if (ack.Flag("deleted") || ack.Text("recordType") is not (null or "Note")) throw Invalid();
        // CloudKit update changes only the fields sent. Some responses carry
        // just a new tag, others return part or all of the resulting record.
        var merged = current?["fields"]?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var entry in fields) merged[entry.Key] = entry.Value?.DeepClone();
        if (ack["fields"] is JsonObject returned)
            foreach (var entry in returned) merged[entry.Key] = entry.Value?.DeepClone();
        var saved = Parse(J.Node(new { recordName = id, recordType = "Note", recordChangeTag = ack.Text("recordChangeTag"),
            fields = merged, share = ack["share"] }));
        if (saved.Removed != delete || (!delete && (saved.Body != submittedText ||
            saved.Document != fields["TextDataEncrypted"].Text("value")))) throw Invalid();
        cache.ApplyNotes([saved], null, false, CancellationToken.None, p.Required("scope"));
        return J.Node(new { id });
    }

    private static JsonNode Value(object value) => J.Node(new { value });
    private static string Limit(string text, int max) => text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
}
