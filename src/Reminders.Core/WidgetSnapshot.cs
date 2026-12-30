using Microsoft.Data.Sqlite;

namespace Reminders.Core;

// The widget process never starts the sync engine or opens the credential vault.
public sealed record WidgetSnapshot(bool Enabled, IReadOnlyList<string> Titles)
{
    public static WidgetSnapshot Read(string directory)
    {
        var path = Path.Combine(directory, "cache.db");
        if (!File.Exists(path)) return new(false, []);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH allowed AS (
                SELECT 1 WHERE COALESCE((SELECT value FROM meta WHERE key='signed_out'),'0')!='1'
                AND (SELECT json_extract(value,'$.widget') FROM meta WHERE key='settings')=1
            )
            SELECT r.title FROM allowed LEFT JOIN reminders r ON r.deleted=0 AND r.completed=0
              AND r.due_date < @tomorrow ORDER BY r.due_date, r.title LIMIT 4
            """;
        command.Parameters.AddWithValue("@tomorrow", TimeUtil.Tomorrow);
        using var reader = command.ExecuteReader();
        var enabled = false;
        var titles = new List<string>();
        while (reader.Read())
        {
            enabled = true;
            if (!reader.IsDBNull(0)) titles.Add(reader.GetString(0));
        }
        return new(enabled, titles);
    }
}
