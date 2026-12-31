using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

public class CategoryTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private async Task<List<CategoryDto>> List(HttpClient c) => (await c.GetFromJsonAsync<List<CategoryDto>>("api/categories"))!;

    private static async Task<ItemDto> Add(HttpClient c, long id, string text) =>
        (await (await c.PostAsJsonAsync($"api/notes/{id}/items", new { text })).Content.ReadFromJsonAsync<ItemDto>())!;

    [Fact]
    public async Task Startbereiche_in_Ladenreihenfolge()
    {
        var cats = await List(_app.Client(Anna));
        Assert.Equal(Shopping.DefaultCategories.Select(d => d.Name), cats.Select(c => c.Name));
        Assert.Equal("🧀", cats.Single(c => c.Name == "Kühlregal").Icon);
    }

    [Fact]
    public async Task Umbenennen_behaelt_Startwoerterbuch()
    {
        var c = _app.Client(Anna);
        var kuehl = (await List(c)).Single(x => x.Name == "Kühlregal");
        (await c.PatchAsJsonAsync($"api/categories/{kuehl.Id}", new { name = "Milchprodukte", icon = "🥛" })).EnsureSuccessStatusCode();
        var note = await c.CreateAsync(new { type = "shopping" });
        Assert.Equal(kuehl.Id, (await Add(c, note.Id, "Butter")).CategoryId);
        var renamed = (await List(c)).Single(x => x.Id == kuehl.Id);
        Assert.Equal(("Milchprodukte", "🥛"), (renamed.Name, renamed.Icon));
    }

    [Fact]
    public async Task Neu_anlegen_zuordnen_und_loeschen()
    {
        var c = _app.Client(Anna);
        var tier = (await (await c.PostAsJsonAsync("api/categories", new { name = "Tierbedarf", icon = "🐶" })).Content.ReadFromJsonAsync<CategoryDto>())!;
        Assert.Equal("Tierbedarf", (await List(c)).Last().Name);

        var note = await c.CreateAsync(new { type = "shopping" });
        var futter = await Add(c, note.Id, "Hundefutter");
        (await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{futter.Id}", new { categoryId = tier.Id })).EnsureSuccessStatusCode();
        await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{futter.Id}", new { done = true });
        Assert.Equal(tier.Id, (await Add(c, note.Id, "Hundefutter")).CategoryId); // gelernt

        // Löschen: Artikel ohne Bereich, gelernte Zuordnung weg
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"api/categories/{tier.Id}")).StatusCode);
        var n = (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Null(Assert.Single(n.Items).CategoryId);
        var other = await c.CreateAsync(new { type = "shopping" });
        Assert.Null((await Add(c, other.Id, "Hundefutter")).CategoryId);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{futter.Id}", new { categoryId = tier.Id })).StatusCode);
    }

    [Fact]
    public async Task Reihenfolge_aendern()
    {
        var c = _app.Client(Anna);
        var ids = (await List(c)).Select(x => x.Id).ToList();
        ids.Reverse();
        (await c.PutAsJsonAsync("api/categories/order", new { ids })).EnsureSuccessStatusCode();
        Assert.Equal(ids, (await List(c)).Select(x => x.Id));
    }

    [Fact]
    public async Task Pruefungen_Name_und_Familie()
    {
        var c = _app.Client(Anna);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("api/categories", new { name = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("api/categories", new { name = "kühlregal" })).StatusCode);
        var vorrat = (await List(c)).Single(x => x.Name == "Vorrat");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/categories/{vorrat.Id}", new { name = "Getränke" })).StatusCode);

        // Technische Konten (nicht Familie) dürfen nichts ändern
        await _app.Client(Anna, admin: true).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Anna, Ben } });
        var wandtablet = _app.Client(Wandtablet);
        Assert.Equal(HttpStatusCode.Forbidden, (await wandtablet.PostAsJsonAsync("api/categories", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await wandtablet.DeleteAsync($"api/categories/{vorrat.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _app.Client(Ben).PatchAsJsonAsync($"api/categories/{vorrat.Id}", new { icon = "🍝" })).StatusCode);
    }
}

/// <summary>Migration einer Datenbank aus 0.2.1 (Kategorien als Namen) auf Bereichs-IDs.</summary>
public class CategoryMigrationTests
{
    [Fact]
    public void Alte_Kategorienamen_werden_zu_IDs()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hanotes-mig-{Guid.NewGuid():N}.db");
        try
        {
            // Stand 0.2.1 nachbauen: Migrationen 1–4, dann Daten mit Kategorienamen
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                var cmd = c.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE users (id TEXT PRIMARY KEY, name TEXT NOT NULL, display_name TEXT NOT NULL, first_seen TEXT NOT NULL, last_seen TEXT NOT NULL);
                    CREATE TABLE notes (id INTEGER PRIMARY KEY AUTOINCREMENT, owner_id TEXT NOT NULL, title TEXT NOT NULL, body TEXT NOT NULL, created TEXT NOT NULL, updated TEXT NOT NULL,
                        type TEXT NOT NULL DEFAULT 'text', color TEXT NOT NULL DEFAULT '', visibility TEXT NOT NULL DEFAULT 'private');
                    CREATE TABLE note_items (id INTEGER PRIMARY KEY AUTOINCREMENT, note_id INTEGER NOT NULL, text TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0,
                        position REAL NOT NULL, category TEXT NULL, qty INTEGER NOT NULL DEFAULT 1);
                    CREATE TABLE category_map (key TEXT PRIMARY KEY, category TEXT NOT NULL);
                    CREATE TABLE item_history (note_id INTEGER NOT NULL, key TEXT NOT NULL, text TEXT NOT NULL, uses INTEGER NOT NULL DEFAULT 0,
                        last_used TEXT NOT NULL, PRIMARY KEY (note_id, key));
                    INSERT INTO users VALUES ('u', 'u', 'U', 'x', 'x');
                    INSERT INTO notes (owner_id, title, body, created, updated, type) VALUES ('u', 'E', '', 'x', 'x', 'shopping');
                    INSERT INTO note_items (note_id, text, position, category) VALUES (1, 'Butter', 0, 'Kühlregal'), (1, 'Schraube', 1, NULL);
                    INSERT INTO category_map VALUES ('hundefutter', 'Haushalt');
                    PRAGMA user_version = 4;
                    """;
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();

            new Db(path).Init();

            using var db = new SqliteConnection($"Data Source={path}");
            db.Open();
            long? Scalar(string sql) { var q = db.CreateCommand(); q.CommandText = sql; return q.ExecuteScalar() is long l ? l : null; }
            Assert.Equal(Scalar("SELECT id FROM shop_categories WHERE name = 'Kühlregal'"), Scalar("SELECT category_id FROM note_items WHERE text = 'Butter'"));
            Assert.Null(Scalar("SELECT category_id FROM note_items WHERE text = 'Schraube'"));
            Assert.Equal(Scalar("SELECT id FROM shop_categories WHERE name = 'Haushalt'"), Scalar("SELECT category_id FROM category_map WHERE key = 'hundefutter'"));
            Assert.True(Scalar("PRAGMA user_version") >= 5);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { path, path + "-wal", path + "-shm" }) try { File.Delete(f); } catch { }
        }
    }
}
