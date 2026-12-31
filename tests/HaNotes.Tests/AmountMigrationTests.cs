using Microsoft.Data.Sqlite;

namespace HaNotes.Tests;

/// <summary>Migration 12: Mengen im Text vorhandener Einkaufslisten wandern ins Mengenfeld, normale Listen bleiben unberührt.</summary>
public class AmountMigrationTests
{
    [Fact]
    public void Vorhandene_Eintraege_werden_umgestellt()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hanotes-mig-{Guid.NewGuid():N}.db");
        try
        {
            new Db(path).Init();
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                var cmd = c.CreateCommand();
                // Stand vor 0.10.0: Spalte „amount“ gibt es noch nicht
                cmd.CommandText = """
                    ALTER TABLE note_items DROP COLUMN amount;
                    INSERT INTO users VALUES ('u', 'u', 'U', 'x', 'x');
                    INSERT INTO notes (id, owner_id, type, title, body, created, updated) VALUES (1, 'u', 'shopping', 'E', '', 'x', 'x'), (2, 'u', 'list', 'L', '', 'x', 'x');
                    INSERT INTO note_items (id, note_id, text, position, qty) VALUES
                        (1, 1, '400 g Mehl', 0, 1), (2, 1, 'Ei, Größe L', 1, 3), (3, 1, 'Dosen Tomaten', 2, 2), (4, 1, '1 Prise Salz', 3, 1),
                        (5, 1, '500 g Hack', 4, 2), (6, 1, 'Sand (Hamtaro)', 5, 1), (7, 1, 'Butter', 6, 4), (8, 2, '400 g Mehl', 0, 1);
                    INSERT INTO item_history (note_id, key, text, uses, last_used) VALUES (1, 'mehl', '400 g Mehl', 5, 'x'), (1, 'butter', 'Butter', 2, 'x');
                    PRAGMA user_version = 11;
                    """;
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            new Db(path).Init();

            using var db = new SqliteConnection($"Data Source={path}");
            db.Open();
            string Row(string sql) { var q = db.CreateCommand(); q.CommandText = sql; return q.ExecuteScalar()!.ToString()!; }
            string Item(int id) => Row($"SELECT qty || '|' || amount || '|' || text FROM note_items WHERE id = {id}");
            Assert.Equal("1|400 g|Mehl", Item(1));
            Assert.Equal("3||Ei, Größe L", Item(2));
            Assert.Equal("1|2 Dosen|Tomaten", Item(3));
            Assert.Equal("1||Salz", Item(4));
            Assert.Equal("1|2 × 500 g|Hack", Item(5));
            Assert.Equal("1||Sand (Hamtaro)", Item(6));
            Assert.Equal("4||Butter", Item(7));
            Assert.Equal("1||400 g Mehl", Item(8));
            Assert.Equal("Mehl5", Row("SELECT text || uses FROM item_history WHERE key = 'mehl'"));
            Assert.True(long.Parse(Row("PRAGMA user_version")) >= 12);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
