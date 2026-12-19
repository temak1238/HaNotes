using Microsoft.Data.Sqlite;

namespace HaNotes.Tests;

/// <summary>Kanban wurde entfernt: vorhandene Boards werden beim Update zu normalen Listen (Migration 9).</summary>
public class BoardRemovalTests
{
    [Fact]
    public void Boards_werden_zu_Listen_mit_Unterpunkten()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hanotes-boardmig-{Guid.NewGuid():N}.db");
        try
        {
            new Db(path).Init();
            // Stand 0.4.x nachbauen: Board-Tabellen mit einem Board, Version auf 8 zurück
            using (var c = new SqliteConnection($"Data Source={path};Foreign Keys=True"))
            {
                c.Open();
                var cmd = c.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE board_columns (id INTEGER PRIMARY KEY AUTOINCREMENT, note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
                        name TEXT NOT NULL, position REAL NOT NULL);
                    CREATE TABLE board_cards (id INTEGER PRIMARY KEY AUTOINCREMENT, note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
                        column_id INTEGER NOT NULL REFERENCES board_columns(id) ON DELETE CASCADE, title TEXT NOT NULL, description TEXT NOT NULL DEFAULT '',
                        due TEXT NULL, position REAL NOT NULL, created TEXT NOT NULL, updated TEXT NOT NULL);
                    CREATE TABLE board_card_assignees (card_id INTEGER NOT NULL REFERENCES board_cards(id) ON DELETE CASCADE, user_id TEXT NOT NULL,
                        PRIMARY KEY (card_id, user_id));
                    CREATE TABLE board_subtasks (id INTEGER PRIMARY KEY AUTOINCREMENT, card_id INTEGER NOT NULL REFERENCES board_cards(id) ON DELETE CASCADE,
                        text TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0, position REAL NOT NULL);
                    INSERT INTO users VALUES ('u', 'u', 'U', 'x', 'x');
                    INSERT INTO notes (id, owner_id, title, body, created, updated, type) VALUES (1, 'u', 'Haushalt', '', 'x', 'x', 'board');
                    INSERT INTO board_columns (id, note_id, name, position) VALUES (1, 1, 'Zu erledigen', 0), (2, 1, 'In Arbeit', 1), (3, 1, 'Erledigt', 2);
                    INSERT INTO board_cards (note_id, column_id, title, position, created, updated) VALUES
                        (1, 1, 'Keller', 0, 'x', 'x'), (1, 1, 'Fenster', 1, 'x', 'x'), (1, 3, 'Müll', 0, 'x', 'x');
                    INSERT INTO board_subtasks (card_id, text, position) VALUES (1, 'Regale', 0);
                    PRAGMA user_version = 8;
                    """;
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            new Db(path).Init();

            using var db = new SqliteConnection($"Data Source={path}");
            db.Open();
            string Q(string sql) { var q = db.CreateCommand(); q.CommandText = sql; return Convert.ToString(q.ExecuteScalar()) ?? ""; }
            Assert.Equal("list", Q("SELECT type FROM notes WHERE id = 1"));
            Assert.Equal("Zu erledigen|In Arbeit|Erledigt", Q("SELECT group_concat(text, '|') FROM (SELECT text FROM note_items WHERE parent_id IS NULL ORDER BY position)"));
            Assert.Equal("Keller|Fenster", Q("""
                SELECT group_concat(i.text, '|') FROM (SELECT i.text FROM note_items i JOIN note_items p ON p.id = i.parent_id
                WHERE p.text = 'Zu erledigen' ORDER BY i.position) i
                """));
            Assert.Equal("1", Q("SELECT done FROM note_items WHERE text = 'Müll'"));
            Assert.Equal("0", Q("SELECT done FROM note_items WHERE text = 'Keller'"));
            Assert.Equal("0", Q("SELECT count(*) FROM sqlite_master WHERE name LIKE 'board_%'"));
            Assert.True(int.Parse(Q("PRAGMA user_version")) >= 9);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { path, path + "-wal", path + "-shm" }) try { File.Delete(f); } catch { }
        }
    }
}
