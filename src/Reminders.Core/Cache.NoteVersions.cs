using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed partial class Cache
{
    private void Archive(string id, string source, string? nextTag = null)
    {
        Execute("""
            INSERT OR IGNORE INTO note_versions(id,tag,title,document,captured,source)
            SELECT id,tag,title,document,@p1,@p2 FROM apple_notes
            WHERE id=@p0 AND kind='Note' AND editable=1 AND tag<>'' AND tag IS NOT @p3 AND document<>''
            """, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), source, nextTag);
    }

    internal bool PendingCreate(string scope, string id) => Transaction(() =>
    {
        NotesScope(scope);
        return Query("SELECT 1 FROM note_creates WHERE id=@p0 UNION ALL SELECT 1 FROM apple_notes WHERE id=@p0", id).Count != 0;
    });

    // Commit before contacting CloudKit, even if the response is lost.
    internal void BeforeNoteWrite(string scope, string id, NoteRow? remote, bool delete) => Transaction(() =>
    {
        NotesScope(scope);
        if (remote == null) Execute("INSERT OR IGNORE INTO note_creates VALUES(@p0)", id);
        else
        {
            Archive(id, "sync", remote.Tag);
            Execute("""
                INSERT OR IGNORE INTO note_versions(id,tag,title,document,captured,source)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                """, id, remote.Tag, remote.Title, remote.Document, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                delete ? "delete" : "save");
        }
        return true;
    });

    internal JsonNode NoteVersions(JsonObject p) => Transaction(() =>
    {
        NotesScope(p.Required("scope"));
        return Query("""
            SELECT seq,id,title,captured,source FROM note_versions
            WHERE (@p0 IS NULL OR id=@p0) AND (@p1=0 OR seq<@p1)
            ORDER BY seq DESC LIMIT 50
            """, p.Optional("id", 2048), p.Number("before"));
    });

    internal JsonNode NoteVersion(JsonObject p) => Transaction(() =>
    {
        NotesScope(p.Required("scope"));
        var row = Query("SELECT document FROM note_versions WHERE seq=@p0 AND id=@p1",
            p.Number("seq"), p.Required("id")).FirstOrDefault() ?? throw NotesSync.Conflict();
        var doc = AppleDocument.ParseNote(row.Text("document"));
        if (!doc.Editable || doc.Text == null) throw NotesSync.Conflict();
        return J.Node(new { body = doc.Text, spans = doc.Spans });
    });

    internal JsonNode NoteStorage(JsonObject p) => Transaction(() =>
    {
        var scope = NotesScope(p.Text("scope"));
        if (p.Flag("confirmed"))
        {
            NotesScope(p.Required("scope"));
            Execute("DELETE FROM note_versions");
        }
        var stats = Query("""
            SELECT COUNT(*) AS total,COALESCE(SUM(length(document)+length(CAST(title AS BLOB))+length(id)+length(tag)),0) AS bytes
            FROM note_versions
            """)[0]!;
        return J.Node(new { scope, total = stats.Number("total"), bytes = stats.Number("bytes") });
    });
}
