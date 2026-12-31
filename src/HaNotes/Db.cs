using Dapper;
using Microsoft.Data.Sqlite;

namespace HaNotes;

/// <summary>SQLite-Datei (im Add-on /data/hanotes.db → in HA-Backups enthalten) mit einfachen Migrationen über user_version.</summary>
public sealed class Db
{
    private readonly string _path;
    private readonly string _cs;

    static Db() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    public Db(string path)
    {
        _path = path;
        _cs = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    /// <summary>Ordner neben der Datenbank (Anhänge) – im Add-on /data, also in HA-Backups enthalten.</summary>
    public string DataDir => Path.GetDirectoryName(Path.GetFullPath(_path))!;

    public static string Now() => DateTime.UtcNow.ToString("o");

    private static string[] Migrations =>
    [
        ..BaseMigrations,
        // 5 – Ladenbereiche bearbeitbar: eigene Tabelle, Artikel und gelernte Zuordnung verweisen per ID
        $"""
        CREATE TABLE shop_categories (
            id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, icon TEXT NOT NULL DEFAULT '',
            position REAL NOT NULL, seed_key TEXT NULL);
        {string.Join("\n", Shopping.DefaultCategories.Select((c, i) =>
            $"INSERT INTO shop_categories (name, icon, position, seed_key) VALUES ('{c.Name}', '{c.Icon}', {i}, '{c.Name}');"))}
        ALTER TABLE note_items ADD COLUMN category_id INTEGER NULL REFERENCES shop_categories(id) ON DELETE SET NULL;
        UPDATE note_items SET category_id = (SELECT c.id FROM shop_categories c WHERE c.seed_key = note_items.category)
            WHERE category IS NOT NULL;
        UPDATE note_items SET category = NULL;
        CREATE TABLE category_map_new (
            key TEXT PRIMARY KEY, category_id INTEGER NOT NULL REFERENCES shop_categories(id) ON DELETE CASCADE);
        INSERT INTO category_map_new (key, category_id)
            SELECT m.key, c.id FROM category_map m JOIN shop_categories c ON c.seed_key = m.category;
        DROP TABLE category_map;
        ALTER TABLE category_map_new RENAME TO category_map;
        """,
        // 6 – Unterpunkte (eine Ebene, wie Google Keep); Löschen des Oberpunkts löscht die Unterpunkte
        """
        ALTER TABLE note_items ADD COLUMN parent_id INTEGER NULL REFERENCES note_items(id) ON DELETE CASCADE;
        """,
        // 7 – Gruppierungen: Ladenbereiche sind eine von mehreren; normale Listen wählen eine Gruppierung;
        //     gelernte Zuordnung je Gruppierung
        """
        CREATE TABLE group_sets (
            id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, icon TEXT NOT NULL DEFAULT '',
            kind TEXT NOT NULL DEFAULT 'custom', position REAL NOT NULL);
        INSERT INTO group_sets (name, icon, kind, position) VALUES ('Ladenbereiche', '🛒', 'shop', 0);
        ALTER TABLE shop_categories ADD COLUMN set_id INTEGER NULL REFERENCES group_sets(id) ON DELETE CASCADE;
        UPDATE shop_categories SET set_id = (SELECT id FROM group_sets WHERE kind = 'shop');
        CREATE TABLE category_map_new (
            set_id INTEGER NOT NULL REFERENCES group_sets(id) ON DELETE CASCADE, key TEXT NOT NULL,
            category_id INTEGER NOT NULL REFERENCES shop_categories(id) ON DELETE CASCADE, PRIMARY KEY (set_id, key));
        INSERT INTO category_map_new (set_id, key, category_id)
            SELECT c.set_id, m.key, m.category_id FROM category_map m JOIN shop_categories c ON c.id = m.category_id;
        DROP TABLE category_map;
        ALTER TABLE category_map_new RENAME TO category_map;
        ALTER TABLE notes ADD COLUMN group_set_id INTEGER NULL REFERENCES group_sets(id) ON DELETE SET NULL;
        UPDATE notes SET group_set_id = (SELECT id FROM group_sets WHERE kind = 'shop') WHERE type = 'shopping';
        """,
        // 8 – Kanban-Boards: Spalten, Karten (Beschreibung, Fälligkeit, Zuständige), Unteraufgaben
        """
        CREATE TABLE board_columns (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            name TEXT NOT NULL, position REAL NOT NULL);
        CREATE INDEX ix_bcol_note ON board_columns(note_id);
        CREATE TABLE board_cards (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            column_id INTEGER NOT NULL REFERENCES board_columns(id) ON DELETE CASCADE,
            title TEXT NOT NULL, description TEXT NOT NULL DEFAULT '', due TEXT NULL,
            position REAL NOT NULL, created TEXT NOT NULL, updated TEXT NOT NULL);
        CREATE INDEX ix_bcard_note ON board_cards(note_id);
        CREATE TABLE board_card_assignees (
            card_id INTEGER NOT NULL REFERENCES board_cards(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, PRIMARY KEY (card_id, user_id));
        CREATE TABLE board_subtasks (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            card_id INTEGER NOT NULL REFERENCES board_cards(id) ON DELETE CASCADE,
            text TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0, position REAL NOT NULL);
        CREATE INDEX ix_bsub_card ON board_subtasks(card_id);
        """,
        // 9 – Kanban wieder entfernt (Aufgaben laufen in OpenTodo): vorhandene Boards werden zu normalen Listen –
        //     Spalte = Oberpunkt, Karte = Unterpunkt (erledigt, wenn sie in der letzten Spalte lag).
        //     Beschreibung, Fälligkeit, Zuständige und Unteraufgaben der Karten fallen weg.
        """
        INSERT INTO note_items (note_id, text, done, position, qty)
            SELECT col.note_id, col.name, 0, col.position, 1 FROM board_columns col;
        INSERT INTO note_items (note_id, text, done, position, qty, parent_id)
            SELECT card.note_id, card.title,
                   CASE WHEN col.id = (SELECT c2.id FROM board_columns c2 WHERE c2.note_id = col.note_id ORDER BY c2.position DESC, c2.id DESC LIMIT 1)
                        THEN 1 ELSE 0 END,
                   card.position, 1,
                   (SELECT i.id FROM note_items i
                     WHERE i.note_id = col.note_id AND i.parent_id IS NULL AND i.text = col.name AND i.position = col.position
                     ORDER BY i.id LIMIT 1)
            FROM board_cards card JOIN board_columns col ON col.id = card.column_id;
        UPDATE notes SET type = 'list' WHERE type = 'board';
        DROP TABLE board_subtasks;
        DROP TABLE board_card_assignees;
        DROP TABLE board_cards;
        DROP TABLE board_columns;
        """,
        // 10 – Sync nach OpenTodo: Einstellungen je Liste, Zuordnung Eintrag ↔ Aufgabe, Protokoll der Läufe
        """
        CREATE TABLE IF NOT EXISTS sync_lists (
            note_id INTEGER PRIMARY KEY REFERENCES notes(id) ON DELETE CASCADE,
            enabled INTEGER NOT NULL DEFAULT 0, project_id TEXT NULL, project_name TEXT NULL,
            cleanup INTEGER NOT NULL DEFAULT 0, due_days INTEGER NULL, due_time TEXT NULL,
            section_map TEXT NOT NULL DEFAULT '{}');
        CREATE TABLE IF NOT EXISTS sync_items (
            item_id INTEGER PRIMARY KEY REFERENCES note_items(id) ON DELETE CASCADE,
            note_id INTEGER NOT NULL, task_id TEXT NOT NULL, last_done INTEGER NOT NULL DEFAULT 0,
            last_title TEXT NOT NULL DEFAULT '', synced_at TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_sync_items_note ON sync_items(note_id);
        CREATE TABLE IF NOT EXISTS sync_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT, started TEXT NOT NULL, finished TEXT NULL, trigger TEXT NOT NULL,
            ok INTEGER NOT NULL DEFAULT 0, summary TEXT NOT NULL DEFAULT '', errors TEXT NOT NULL DEFAULT '[]');
        """,
        // 11 – Anhänge (Bilder, PDFs): Dateien liegen neben der Datenbank unter attachments/, hier nur die Angaben
        """
        CREATE TABLE IF NOT EXISTS attachments (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            file_name TEXT NOT NULL, content_type TEXT NOT NULL, size INTEGER NOT NULL,
            stored TEXT NOT NULL, has_thumb INTEGER NOT NULL DEFAULT 0, width INTEGER NULL, height INTEGER NULL,
            position REAL NOT NULL, created TEXT NOT NULL, created_by TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_attachments_note ON attachments(note_id);
        """,
        // 12 – Mengenfeld der Einkaufsliste („400 g“, „2 Dosen“) neben der Stückzahl → SplitAmounts
        "",
    ];

    private const int AmountVersion = 12;

    /// <summary>Migration 12: Mengen, die bisher im Text standen („400 g Mehl“, 2× „Dosen Tomaten“), ins Mengenfeld lösen.</summary>
    private static void SplitAmounts(SqliteConnection c, SqliteTransaction tx)
    {
        if (c.ExecuteScalar<long>("SELECT count(*) FROM pragma_table_info('note_items') WHERE name = 'amount'", transaction: tx) == 0)
            c.Execute("ALTER TABLE note_items ADD COLUMN amount TEXT NOT NULL DEFAULT ''", transaction: tx);
        foreach (var (id, text, qty) in c.Query<(long, string, long)>("""
                     SELECT i.id, i.text, i.qty FROM note_items i JOIN notes n ON n.id = i.note_id WHERE n.type = 'shopping'
                     """, transaction: tx).ToList())
        {
            var p = Amounts.Parse(qty > 1 ? $"{qty}x {text}" : text);
            if (p.Text != text || p.Amount.Length > 0)
                c.Execute("UPDATE note_items SET text = @Text, qty = @Qty, amount = @Amount WHERE id = @id", new { p.Text, p.Qty, p.Amount, id }, tx);
        }
        // Vorschläge ohne Menge anbieten; der Schlüssel (und damit die Zählung) bleibt
        foreach (var (note, key, text) in c.Query<(long, string, string)>("SELECT note_id, key, text FROM item_history", transaction: tx).ToList())
            if (Amounts.Parse(text).Text is var clean && clean != text && Shopping.Key(clean) == key)
                c.Execute("UPDATE item_history SET text = @clean WHERE note_id = @note AND key = @key", new { clean, note, key }, tx);
    }

    private static readonly string[] BaseMigrations =
    [
        // 1 – Prototyp 0.0.1
        """
        CREATE TABLE IF NOT EXISTS users (
            id TEXT PRIMARY KEY, name TEXT NOT NULL, display_name TEXT NOT NULL,
            first_seen TEXT NOT NULL, last_seen TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS notes (
            id INTEGER PRIMARY KEY AUTOINCREMENT, owner_id TEXT NOT NULL REFERENCES users(id),
            title TEXT NOT NULL, body TEXT NOT NULL, created TEXT NOT NULL, updated TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_notes_owner ON notes(owner_id);
        """,
        // 2 – Phase 1: Notiztypen, Farben, Freigaben, Listen, persönlicher Zustand, Einstellungen
        """
        ALTER TABLE notes ADD COLUMN type TEXT NOT NULL DEFAULT 'text';
        ALTER TABLE notes ADD COLUMN color TEXT NOT NULL DEFAULT '';
        ALTER TABLE notes ADD COLUMN visibility TEXT NOT NULL DEFAULT 'private';
        CREATE TABLE note_items (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            text TEXT NOT NULL, done INTEGER NOT NULL DEFAULT 0, position REAL NOT NULL);
        CREATE INDEX ix_items_note ON note_items(note_id);
        CREATE TABLE note_shares (
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, PRIMARY KEY (note_id, user_id));
        CREATE TABLE note_user_state (
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            user_id TEXT NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, archived INTEGER NOT NULL DEFAULT 0,
            labels TEXT NOT NULL DEFAULT '[]', PRIMARY KEY (note_id, user_id));
        CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,
        // 3 – Phase 2: Einkaufsliste (Kategorien, Verlauf für Vorschläge, gelernte Zuordnung) und Zähler
        """
        ALTER TABLE note_items ADD COLUMN category TEXT NULL;
        CREATE TABLE item_history (
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            key TEXT NOT NULL, text TEXT NOT NULL, uses INTEGER NOT NULL DEFAULT 0, last_used TEXT NOT NULL,
            PRIMARY KEY (note_id, key));
        CREATE TABLE category_map (key TEXT PRIMARY KEY, category TEXT NOT NULL);
        CREATE TABLE counters (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            name TEXT NOT NULL, value INTEGER NOT NULL DEFAULT 0, position REAL NOT NULL);
        CREATE INDEX ix_counters_note ON counters(note_id);
        CREATE TABLE counter_events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
            counter_name TEXT NOT NULL, user_id TEXT NOT NULL, kind TEXT NOT NULL,
            delta INTEGER NOT NULL DEFAULT 0, snapshot TEXT NULL, at TEXT NOT NULL);
        CREATE INDEX ix_cevents_note ON counter_events(note_id, id);
        """,
        // 4 – Menge je Artikel auf der Einkaufsliste
        """
        ALTER TABLE note_items ADD COLUMN qty INTEGER NOT NULL DEFAULT 1;
        """,
    ];

    public void Init()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        using var c = Open();
        c.Execute("PRAGMA journal_mode = WAL;");
        var version = c.ExecuteScalar<long>("PRAGMA user_version;");
        var migrations = Migrations;
        for (var v = (int)version; v < migrations.Length; v++)
        {
            using var tx = c.BeginTransaction();
            if (migrations[v].Length > 0) c.Execute(migrations[v], transaction: tx);
            if (v + 1 == AmountVersion) SplitAmounts(c, tx);
            c.Execute($"PRAGMA user_version = {v + 1};", transaction: tx);
            tx.Commit();
        }
    }

    public void TouchUser(HaUser u)
    {
        using var c = Open();
        c.Execute("""
            INSERT INTO users (id, name, display_name, first_seen, last_seen) VALUES (@Id, @Name, @DisplayName, @t, @t)
            ON CONFLICT(id) DO UPDATE SET name = @Name, display_name = @DisplayName, last_seen = @t;
            """, new { u.Id, u.Name, u.DisplayName, t = Now() });
    }

    public List<KnownUser> Users()
    {
        using var c = Open();
        return c.Query<KnownUser>("SELECT id, name, display_name, first_seen, last_seen FROM users ORDER BY display_name").ToList();
    }

    public string? GetSetting(string key)
    {
        using var c = Open();
        return c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key = @key", new { key });
    }

    public void SetSetting(string key, string? value)
    {
        using var c = Open();
        if (value is null) c.Execute("DELETE FROM settings WHERE key = @key", new { key });
        else c.Execute("INSERT INTO settings (key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = @value", new { key, value });
    }
}

public sealed class KnownUser
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string FirstSeen { get; set; } = "";
    public string LastSeen { get; set; } = "";
}
