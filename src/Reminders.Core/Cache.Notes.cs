using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed partial class Cache
{
    // A view from a previous account must never be able to submit a draft
    // to a newly signed-in account (including a different iCloud region).
    internal string NotesScope(string? expected = null)
    {
        if (Meta("signed_out") == "1" || string.IsNullOrEmpty(Meta("apple_id")))
            throw new CoreException("AUTH_REQUIRED", "Sign in to iCloud.").WithPresentation("ErrorNotSignedInToICloud");
        var scope = Meta("notes_scope");
        if (expected != null && expected != scope) throw NotesSync.Conflict();
        if (scope == null) SetMeta("notes_scope", scope = Guid.NewGuid().ToString("N"));
        return scope;
    }

    internal JsonNode ReadNotes(JsonObject p) => Transaction(() =>
    {
        var scope = NotesScope(p.Text("scope"));
        var folder = p.Optional("folder", 2048);
        var search = p.Optional("search", 4096)?.Trim() ?? "";
        var items = Query("""
            SELECT id,folder,title,snippet,modified FROM apple_notes
            WHERE kind='Note' AND (@p0 IS NULL OR folder=@p0)
              AND (@p1='' OR instr(lower(title),lower(@p1))>0 OR instr(lower(body),lower(@p1))>0)
              AND (@p2=0 OR document<>'')
            ORDER BY modified DESC, id
            """, folder, search, p.Flag("calendar_only") ? 1 : 0);
        return new JsonObject
        {
            ["scope"] = scope, ["items"] = items,
            ["folders"] = Query("SELECT id,title,folder AS folder_id,editable FROM apple_notes WHERE kind='Folder' ORDER BY title COLLATE NOCASE")
        };
    });

    // The planner only needs titles and timestamps from readable, cached documents.
    // Never fetch missing documents or expose protected previews outside Notes.
    internal JsonArray NoteIndex() => Transaction(() =>
    {
        NotesScope();
        return Query("""
            SELECT id,title,modified FROM apple_notes
            WHERE kind='Note' AND document IS NOT NULL AND document<>''
            ORDER BY modified DESC,id
            """);
    });

    internal JsonNode ReadNote(JsonObject p) => Transaction(() =>
    {
        NotesScope(p.Required("scope"));
        var row = Query("SELECT id,folder,title,body,tag,editable,document FROM apple_notes WHERE kind='Note' AND id=@p0",
            p.Required("id")).FirstOrDefault() ?? throw NotesSync.Conflict();
        // NULL marks a pre-migration row. An empty string means the server
        // supplied no usable inline document and must not cause a fetch loop.
        var blob = row.Text("document");
        row.AsObject().Remove("document");
        var doc = AppleDocument.ParseNote(blob);
        var matches = doc.Text != null && doc.Text == row.Text("body");
        var writable = matches && row.Flag("editable");
        row["needs_document"] = blob == null;
        row["editable"] = writable && doc.Editable ? 1 : 0;
        row["can_check"] = writable && doc.CanCheck;
        row["can_trash"] = writable && (doc.Editable || doc.CanCheck);
        row["spans"] = J.Node(matches ? doc.Spans : Array.Empty<NoteSpan>());
        return row;
    });

    internal void ClearNotes() => Transaction(() =>
    {
        Execute("DELETE FROM apple_notes; DELETE FROM note_versions; DELETE FROM note_creates;");
        SetMeta("notes_cursor", null);
        SetMeta("notes_scope", null);
        return true;
    });

    internal void ApplyNotes(IEnumerable<NoteRow> rows, string? cursor, bool replace, CancellationToken token,
        string? scope = null) => Transaction(() =>
    {
        if (scope != null) NotesScope(scope);
        var incoming = rows.ToArray();
        if (replace)
        {
            var retained = incoming.Where(r => !r.Removed).Select(r => r.Id).ToHashSet();
            foreach (var old in Query("SELECT id FROM apple_notes WHERE kind='Note' AND editable=1"))
            {
                var id = old!.Required("id");
                if (!retained.Contains(id)) Archive(id, "sync");
            }
        }
        foreach (var row in incoming)
        {
            token.ThrowIfCancellationRequested();
            if (row.Restricted) Execute("DELETE FROM note_versions WHERE id=@p0", row.Id);
            else if (row.Kind == "Note" || row.Removed)
                Archive(row.Id, "sync", row.Removed ? null : row.Tag);
        }
        if (replace) Execute("DELETE FROM apple_notes");
        foreach (var row in incoming)
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind == "Note") Execute("DELETE FROM note_creates WHERE id=@p0", row.Id);
            if (row.Removed) Execute("DELETE FROM apple_notes WHERE id=@p0", row.Id);
            else Execute("""
                INSERT OR REPLACE INTO apple_notes(id,kind,folder,title,body,snippet,modified,tag,editable,document)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9)
                """, row.Id, row.Kind, row.Folder, row.Title, row.Body, row.Snippet, row.Modified, row.Tag, row.Editable, row.Document);
        }
        token.ThrowIfCancellationRequested();
        if (cursor != null) SetMeta("notes_cursor", cursor);
        return true;
    });
}
