using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace HaNotes;

public static class NoteTypes
{
    public const string Text = "text", List = "list", ShoppingList = "shopping", Counter = "counter";
    public static bool Valid(string t) => t is Text or List or ShoppingList or Counter;
    /// <summary>Zähler haben eine eigene Struktur und lassen sich nicht umwandeln.</summary>
    public static bool Convertible(string? t) => t is Text or List or ShoppingList;
    public static bool HasItems(string? t) => t is List or ShoppingList;
}

public static class Visibilities
{
    public const string Private = "private", Family = "family", Users = "users";
    public static bool Valid(string v) => v is Private or Family or Users;
}

public static class NoteColors
{
    public static readonly string[] All = ["", "red", "orange", "yellow", "green", "teal", "blue", "purple", "pink", "brown", "gray"];
    public static bool Valid(string c) => All.Contains(c);
}

public sealed class ItemDto
{
    public long Id { get; set; }
    public long NoteId { get; set; }
    public string Text { get; set; } = "";
    public bool Done { get; set; }
    public double Position { get; set; }
    public long? CategoryId { get; set; }
    /// <summary>Unterpunkt von (nur normale Listen, eine Ebene).</summary>
    public long? ParentId { get; set; }
    /// <summary>Einkaufsliste: Stückzahl (1 = keine Angabe).</summary>
    public int Qty { get; set; } = 1;
    /// <summary>Einkaufsliste: Maße und Packungen („400 g“, „2 Dosen“, „400 g + 1 Packung“).</summary>
    public string Amount { get; set; } = "";
    /// <summary>Menge zum Anzeigen neben dem Artikel („“, „3“, „400 g“).</summary>
    public string AmountLabel => Amounts.Label(Qty, Amount);
    /// <summary>Nur beim Hinzufügen zur Einkaufsliste: added | exists | increased | revived.</summary>
    public string? Result { get; set; }
}

public sealed class CounterDto
{
    public long Id { get; set; }
    public long NoteId { get; set; }
    public string Name { get; set; } = "";
    public long Value { get; set; }
    public double Position { get; set; }
}

public sealed class CounterEventDto
{
    public long Id { get; set; }
    public string CounterName { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Kind { get; set; } = "";
    public long Delta { get; set; }
    public string? Snapshot { get; set; }
    public string At { get; set; } = "";
}

public sealed record Suggestion(string Text, long? CategoryId, long Uses);

public sealed class NoteDto
{
    public long Id { get; set; }
    public string OwnerId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string Type { get; set; } = NoteTypes.Text;
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Color { get; set; } = "";
    public string Visibility { get; set; } = Visibilities.Private;
    public List<string> ShareUserIds { get; set; } = [];
    public List<ItemDto> Items { get; set; } = [];
    public List<CounterDto> Counters { get; set; } = [];
    public List<AttachmentDto> Attachments { get; set; } = [];
    /// <summary>Gruppierung der Liste (Einkaufsliste: immer Ladenbereiche).</summary>
    public long? GroupSetId { get; set; }
    public bool Pinned { get; set; }
    public bool Archived { get; set; }
    public List<string> Labels { get; set; } = [];
    public string Created { get; set; } = "";
    public string Updated { get; set; } = "";
    public bool CanManage { get; set; }

    internal string LabelsJson { set => Labels = JsonSerializer.Deserialize<List<string>>(value) ?? []; }
}

/// <summary>Benutzerkontext für Sichtbarkeitsprüfungen.</summary>
public record Viewer(string Id, bool IsFamily);

/// <summary>
/// Notizen mit Rechten: Inhalt (Titel, Text, Liste, Farbe, Typ) teilen sich alle, die die Notiz sehen –
/// alle dürfen ihn ändern. Freigabe und Löschen nur der Besitzer. Angeheftet, archiviert und Labels sind je Benutzer.
/// </summary>
public sealed class NoteStore(Db db)
{
    private const string Visible = """
        (n.owner_id = @u
         OR (n.visibility = 'family' AND @fam = 1)
         OR (n.visibility = 'users' AND EXISTS (SELECT 1 FROM note_shares sh WHERE sh.note_id = n.id AND sh.user_id = @u)))
        """;

    private const string SelectNotes = $"""
        SELECT n.id, n.owner_id, coalesce(o.display_name, n.owner_id) AS owner_name, n.type, n.title, n.body, n.color,
               n.visibility, n.created, n.updated, n.group_set_id,
               coalesce(s.pinned, 0) AS pinned, coalesce(s.archived, 0) AS archived, coalesce(s.labels, '[]') AS labels_json
        FROM notes n
        LEFT JOIN users o ON o.id = n.owner_id
        LEFT JOIN note_user_state s ON s.note_id = n.id AND s.user_id = @u
        WHERE {Visible}
        """;

    private static object P(Viewer v, object? extra = null)
    {
        var p = new DynamicParameters(extra);
        p.Add("u", v.Id);
        p.Add("fam", v.IsFamily ? 1 : 0);
        return p;
    }

    public List<NoteDto> List(Viewer v)
    {
        using var c = db.Open();
        var notes = c.Query<NoteDto>(SelectNotes + " ORDER BY n.updated DESC", P(v)).ToList();
        Fill(c, v, notes, $"JOIN notes n ON n.id = x.note_id WHERE {Visible}", P(v));
        return notes;
    }

    public NoteDto? Get(Viewer v, long id)
    {
        using var c = db.Open();
        var note = c.QuerySingleOrDefault<NoteDto>(SelectNotes + " AND n.id = @id", P(v, new { id }));
        if (note is null) return null;
        Fill(c, v, [note], "WHERE x.note_id = @id", new { id });
        return note;
    }

    private static void Fill(SqliteConnection c, Viewer v, List<NoteDto> notes, string where, object p)
    {
        var byId = notes.ToDictionary(n => n.Id);
        foreach (var it in c.Query<ItemDto>($"SELECT x.id, x.note_id, x.text, x.done, x.position, x.category_id, x.qty, x.amount, x.parent_id FROM note_items x {where} ORDER BY x.position, x.id", p))
            if (byId.TryGetValue(it.NoteId, out var n)) n.Items.Add(it);
        foreach (var ct in c.Query<CounterDto>($"SELECT x.id, x.note_id, x.name, x.value, x.position FROM counters x {where} ORDER BY x.position, x.id", p))
            if (byId.TryGetValue(ct.NoteId, out var n)) n.Counters.Add(ct);
        foreach (var (noteId, userId) in c.Query<(long, string)>($"SELECT x.note_id, x.user_id FROM note_shares x {where}", p))
            if (byId.TryGetValue(noteId, out var n)) n.ShareUserIds.Add(userId);
        foreach (var at in c.Query<AttachmentDto>($"SELECT x.id, x.note_id, x.file_name, x.content_type, x.size, x.has_thumb, x.width, x.height, x.created, x.stored FROM attachments x {where} ORDER BY x.position, x.id", p))
            if (byId.TryGetValue(at.NoteId, out var n)) n.Attachments.Add(at);
        foreach (var n in notes) n.CanManage = n.OwnerId == v.Id;
    }

    public bool CanSee(Viewer v, long id)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>($"SELECT count(*) FROM notes n WHERE n.id = @id AND {Visible}", P(v, new { id })) > 0;
    }

    /// <summary>Wer die Notiz sehen darf (ohne Familien-Auflösung): Besitzer, Sichtbarkeit, gezielte Freigaben.</summary>
    public (string Owner, string Visibility, List<string> Shares)? AccessOf(long id)
    {
        using var c = db.Open();
        var row = c.QuerySingleOrDefault<(string, string)?>("SELECT owner_id, visibility FROM notes WHERE id = @id", new { id });
        if (row is not { } r) return null;
        return (r.Item1, r.Item2, c.Query<string>("SELECT user_id FROM note_shares WHERE note_id = @id", new { id }).ToList());
    }

    public string? OwnerOf(long id)
    {
        using var c = db.Open();
        return c.ExecuteScalar<string?>("SELECT owner_id FROM notes WHERE id = @id", new { id });
    }

    public long Create(Viewer v, NewNote n)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var t = Db.Now();
        var id = c.ExecuteScalar<long>("""
            INSERT INTO notes (owner_id, type, title, body, color, visibility, created, updated, group_set_id)
            VALUES (@u, @type, @title, @body, @color, @vis, @t, @t, @set) RETURNING id
            """, new { u = v.Id, type = n.Type, title = n.Title, body = n.Body, color = n.Color, vis = n.Visibility, t,
                       set = n.Type == NoteTypes.ShoppingList ? ShopSet(c, tx) : n.Type == NoteTypes.List ? n.GroupSetId : null }, tx);
        var pos = 0;
        var shopping = n.Type == NoteTypes.ShoppingList;
        var groupSet = shopping ? ShopSet(c, tx) : n.Type == NoteTypes.List ? n.GroupSetId : null;
        var created = new List<(long Id, bool IsRoot)>();
        foreach (var it in n.Items)
        {
            var (qty, amount, text, _) = shopping ? Amounts.Parse(it.Text) : new ParsedItem(1, "", it.Text, false);
            var category = groupSet is null ? null : it.CategoryId ?? CategoryFor(c, tx, groupSet, Shopping.Key(text));
            long? parent = n.Type == NoteTypes.List && it.ParentIndex is { } pi && pi >= 0 && pi < created.Count && created[pi].IsRoot
                ? created[pi].Id : null;
            var itemId = c.ExecuteScalar<long>("INSERT INTO note_items (note_id, text, done, position, category_id, qty, amount, parent_id) VALUES (@id, @text, @Done, @pos, @category, @qty, @amount, @parent) RETURNING id",
                new { id, text, it.Done, pos = pos++, category, qty, amount, parent }, tx);
            created.Add((itemId, parent is null));
            if (shopping) Remember(c, tx, id, text);
        }
        if (n.Type == NoteTypes.Counter)
        {
            pos = 0;
            foreach (var ct in n.Counters)
                c.Execute("INSERT INTO counters (note_id, name, value, position) VALUES (@id, @Name, @Value, @pos)",
                    new { id, ct.Name, Value = Math.Max(0, ct.Value), pos = pos++ }, tx);
        }
        foreach (var u in n.ShareUserIds)
            c.Execute("INSERT OR IGNORE INTO note_shares (note_id, user_id) VALUES (@id, @u)", new { id, u }, tx);
        if (n.Pinned || n.Labels.Count > 0)
            c.Execute("INSERT INTO note_user_state (note_id, user_id, pinned, labels) VALUES (@id, @u, @p, @l)",
                new { id, u = v.Id, p = n.Pinned, l = JsonSerializer.Serialize(n.Labels) }, tx);
        tx.Commit();
        return id;
    }

    public void UpdateContent(long id, string? title, string? body, string? color)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE notes SET title = coalesce(@title, title), body = coalesce(@body, body),
                             color = coalesce(@color, color), updated = @t
            WHERE id = @id
            """, new { id, title, body, color, t = Db.Now() });
    }

    public string? TypeOf(long id)
    {
        using var c = db.Open();
        return c.ExecuteScalar<string?>("SELECT type FROM notes WHERE id = @id", new { id });
    }

    /// <summary>Text ↔ Liste ↔ Einkaufsliste: Zeilen werden zu Einträgen und umgekehrt. Zähler lassen sich nicht umwandeln.</summary>
    public void ChangeType(long id, string type)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var current = c.ExecuteScalar<string>("SELECT type FROM notes WHERE id = @id", new { id }, tx);
        if (current == type) return;
        var t = Db.Now();
        if (current == NoteTypes.Text && NoteTypes.HasItems(type))
        {
            // Eingerückte Zeilen (zwei Leerzeichen oder Tab am Anfang) werden zu Unterpunkten der Zeile davor (nur normale Liste)
            var body = c.ExecuteScalar<string>("SELECT body FROM notes WHERE id = @id", new { id }, tx) ?? "";
            var pos = MaxPos(c, tx, id);
            long? lastRoot = null;
            foreach (var raw in body.Split('\n').Where(l => l.Trim().Length > 0))
            {
                var indented = type == NoteTypes.List && lastRoot is not null && (raw.StartsWith("  ") || raw.StartsWith('\t'));
                var line = raw.Trim();
                if (indented && line.StartsWith("- ")) line = line[2..].Trim();
                var newId = c.ExecuteScalar<long>("INSERT INTO note_items (note_id, text, done, position, parent_id) VALUES (@id, @line, 0, @p, @parent) RETURNING id",
                    new { id, line, p = ++pos, parent = indented ? lastRoot : null }, tx);
                if (!indented) lastRoot = newId;
            }
            c.Execute("UPDATE notes SET body = '' WHERE id = @id", new { id }, tx);
        }
        else if (NoteTypes.HasItems(current) && type == NoteTypes.Text)
        {
            // Baum: Oberpunkte (offene zuerst) jeweils gefolgt von ihren eingerückten Unterpunkten
            var all = c.Query<(long Id, long? Parent, string Text, long Qty, string Amount, bool Done, double Pos)>(
                "SELECT id, parent_id, text, qty, amount, done, position FROM note_items WHERE note_id = @id", new { id }, tx).ToList();
            var lines = all.Where(x => x.Parent is null).OrderBy(x => x.Done).ThenBy(x => x.Pos).ThenBy(x => x.Id)
                .SelectMany(r => new[] { Amounts.Compose((int)r.Qty, r.Amount, r.Text) }
                    .Concat(all.Where(x => x.Parent == r.Id).OrderBy(x => x.Pos).ThenBy(x => x.Id).Select(ch => "  " + Amounts.Compose((int)ch.Qty, ch.Amount, ch.Text))));
            c.Execute("DELETE FROM note_items WHERE note_id = @id", new { id }, tx);
            c.Execute("UPDATE notes SET body = @body WHERE id = @id", new { id, body = string.Join('\n', lines) }, tx);
        }
        if (type == NoteTypes.ShoppingList)
            c.Execute("UPDATE note_items SET parent_id = NULL WHERE note_id = @id", new { id }, tx); // Einkaufslisten gruppieren nach Bereich
        if (type == NoteTypes.ShoppingList)
        {
            // Mengen aus dem Text lösen, Ladenbereiche zuordnen (Gruppen anderer Gruppierungen verwerfen), Vorschläge füllen
            var shop = ShopSet(c, tx);
            c.Execute("UPDATE notes SET group_set_id = @shop WHERE id = @id", new { id, shop }, tx);
            var shopCats = c.Query<long>("SELECT id FROM shop_categories WHERE set_id = @shop", new { shop }, tx).ToHashSet();
            foreach (var (itemId, raw, cat) in c.Query<(long, string, long?)>("SELECT id, text, category_id FROM note_items WHERE note_id = @id", new { id }, tx).ToList())
            {
                var (qty, amount, text, _) = Amounts.Parse(raw);
                c.Execute("UPDATE note_items SET text = @text, qty = @qty, amount = @amount, category_id = @cat WHERE id = @itemId",
                    new { itemId, text, qty, amount, cat = cat is { } k && shopCats.Contains(k) ? k : CategoryFor(c, tx, shop, Shopping.Key(text)) }, tx);
                Remember(c, tx, id, text);
            }
        }
        else if (current == NoteTypes.ShoppingList && type == NoteTypes.List)
        {
            // Normale Listen kennen keine Menge → in den Text zurückschreiben
            foreach (var (itemId, text, qty, amount) in c.Query<(long, string, long, string)>(
                         "SELECT id, text, qty, amount FROM note_items WHERE note_id = @id AND (qty > 1 OR amount <> '')", new { id }, tx).ToList())
                c.Execute("UPDATE note_items SET text = @full, qty = 1, amount = '' WHERE id = @itemId",
                    new { itemId, full = Amounts.Compose((int)qty, amount, text) }, tx);
        }
        c.Execute("UPDATE notes SET type = @type, updated = @t WHERE id = @id", new { id, type, t }, tx);
        tx.Commit();
    }

    public void SetPersonal(Viewer v, long id, bool? pinned, bool? archived, List<string>? labels)
    {
        using var c = db.Open();
        c.Execute("""
            INSERT INTO note_user_state (note_id, user_id, pinned, archived, labels)
            VALUES (@id, @u, coalesce(@pinned, 0), coalesce(@archived, 0), coalesce(@labels, '[]'))
            ON CONFLICT(note_id, user_id) DO UPDATE SET
                pinned = coalesce(@pinned, pinned), archived = coalesce(@archived, archived), labels = coalesce(@labels, labels)
            """, new { id, u = v.Id, pinned, archived, labels = labels is null ? null : JsonSerializer.Serialize(labels) });
    }

    public void SetSharing(long id, string visibility, IReadOnlyCollection<string> userIds)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE notes SET visibility = @visibility, updated = @t WHERE id = @id", new { id, visibility, t = Db.Now() }, tx);
        c.Execute("DELETE FROM note_shares WHERE note_id = @id", new { id }, tx);
        if (visibility == Visibilities.Users)
            foreach (var u in userIds)
                c.Execute("INSERT OR IGNORE INTO note_shares (note_id, user_id) VALUES (@id, @u)", new { id, u }, tx);
        tx.Commit();
    }

    /// <summary>Empfänger entfernt eine an ihn persönlich geteilte Notiz aus seiner Ansicht.</summary>
    public bool LeaveShare(Viewer v, long id)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM note_shares WHERE note_id = @id AND user_id = @u", new { id, u = v.Id }) == 1;
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM notes WHERE id = @id", new { id });
    }

    /// <param name="categoryId">Gruppe vorgeben (z. B. Eintrag direkt unter „Filme“); sonst gelernte Gruppe.</param>
    public ItemDto AddItem(long id, string text, bool done, long? afterItemId, long? categoryId = null)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        double pos;
        if (afterItemId is { } after)
        {
            var p = c.ExecuteScalar<double?>("SELECT position FROM note_items WHERE id = @after AND note_id = @id", new { id, after }, tx);
            var next = p is null ? null : c.ExecuteScalar<double?>(
                "SELECT min(position) FROM note_items WHERE note_id = @id AND position > @p", new { id, p }, tx);
            pos = p is null ? MaxPos(c, tx, id) + 1 : next is null ? p.Value + 1 : (p.Value + next.Value) / 2;
        }
        else pos = MaxPos(c, tx, id) + 1;
        // Gruppierte Liste: vorgegebene (wenn sie zur Gruppierung gehört) oder gelernte Gruppe
        long? category = null;
        if (c.ExecuteScalar<long?>("SELECT group_set_id FROM notes WHERE id = @id", new { id }, tx) is { } set)
            category = categoryId is > 0 && c.ExecuteScalar<long>("SELECT count(*) FROM shop_categories WHERE id = @categoryId AND set_id = @set", new { categoryId, set }, tx) > 0
                ? categoryId : CategoryFor(c, tx, set, Shopping.Key(text));
        var itemId = c.ExecuteScalar<long>("INSERT INTO note_items (note_id, text, done, position, category_id) VALUES (@id, @text, @done, @pos, @category) RETURNING id",
            new { id, text, done, pos, category }, tx);
        Touch(c, tx, id);
        tx.Commit();
        return new ItemDto { Id = itemId, NoteId = id, Text = text, Done = done, Position = pos, CategoryId = category };
    }

    private static double MaxPos(SqliteConnection c, SqliteTransaction tx, long id) =>
        c.ExecuteScalar<double?>("SELECT max(position) FROM note_items WHERE note_id = @id", new { id }, tx) ?? -1;

    /// <param name="categoryId">null = unverändert, 0 = kein Bereich. Wird für den Artikel gelernt.</param>
    /// <param name="qtyDelta">Stückzahl atomar ändern (1 … 999).</param>
    /// <param name="amount">Menge setzen wie im Mengenfeld eingegeben („3“, „400 g“, leer = keine); nur Einkaufsliste.</param>
    public bool UpdateItem(long id, long itemId, string? text, bool? done, long? categoryId = null, int? qtyDelta = null, string? amount = null)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        int? qtySet = null;
        string? amountSet = null;
        if ((text ?? amount) is not null && c.ExecuteScalar<string>("SELECT type FROM notes WHERE id = @id", new { id }, tx) == NoteTypes.ShoppingList)
        {
            if (text is not null)
            {
                // „3x Butter“ oder „500 g Hack“ im Textfeld setzt die Menge
                var parsed = Amounts.Parse(text);
                text = parsed.Text;
                if (parsed.Explicit) (qtySet, amountSet) = (parsed.Qty, parsed.Amount);
            }
            if (amount is not null && Amounts.Read(amount) is { } read) (qtySet, amountSet) = (read.Qty, read.Amount);
        }
        var n = c.Execute("""
            UPDATE note_items SET text = coalesce(@text, text), done = coalesce(@done, done),
                category_id = CASE WHEN @categoryId IS NULL THEN category_id WHEN @categoryId = 0 THEN NULL ELSE @categoryId END,
                qty = max(1, min(@max, coalesce(@qtySet, qty) + coalesce(@qtyDelta, 0))), amount = coalesce(@amountSet, amount)
            WHERE id = @itemId AND note_id = @id
            """, new { id, itemId, text, done, categoryId, qtySet, amountSet, qtyDelta, max = Shopping.MaxQty }, tx);
        if (n == 1)
        {
            if (categoryId is > 0)
            {
                var itemText = c.ExecuteScalar<string>("SELECT text FROM note_items WHERE id = @itemId", new { itemId }, tx)!;
                c.Execute("""
                    INSERT INTO category_map (set_id, key, category_id) SELECT set_id, @key, @categoryId FROM shop_categories WHERE id = @categoryId
                    ON CONFLICT(set_id, key) DO UPDATE SET category_id = excluded.category_id
                    """, new { key = Shopping.Key(itemText), categoryId }, tx);
            }
            if (text is not null && c.ExecuteScalar<string>("SELECT type FROM notes WHERE id = @id", new { id }, tx) == NoteTypes.ShoppingList)
                Remember(c, tx, id, text);
            if (done is { } d) SyncDone(c, tx, itemId, d);
            Touch(c, tx, id);
        }
        tx.Commit();
        return n == 1;
    }

    /// <summary>
    /// Abhaken über die Ebenen (wie Google Keep): Oberpunkt abhaken → alle Unterpunkte; alle Unterpunkte abgehakt →
    /// Oberpunkt abgehakt; ein Unterpunkt wieder offen → Oberpunkt wieder offen.
    /// </summary>
    private static void SyncDone(SqliteConnection c, SqliteTransaction tx, long itemId, bool done)
    {
        c.Execute("UPDATE note_items SET done = @done WHERE parent_id = @itemId", new { itemId, done }, tx);
        if (c.ExecuteScalar<long?>("SELECT parent_id FROM note_items WHERE id = @itemId", new { itemId }, tx) is not { } parent) return;
        var allDone = c.ExecuteScalar<long>("SELECT count(*) FROM note_items WHERE parent_id = @parent AND done = 0", new { parent }, tx) == 0;
        c.Execute("UPDATE note_items SET done = @allDone WHERE id = @parent", new { parent, allDone }, tx);
    }

    private sealed class TreeRow
    {
        public long Id { get; set; }
        public long? ParentId { get; set; }
        public bool Done { get; set; }
        public double Position { get; set; }
    }

    private static List<TreeRow> TreeRows(SqliteConnection c, SqliteTransaction? tx, long id) =>
        c.Query<TreeRow>("SELECT id, parent_id, done, position FROM note_items WHERE note_id = @id", new { id }, tx).ToList();

    /// <summary>
    /// Eintrag einrücken (parentId &gt; 0, wird letzter Unterpunkt) oder herausholen (parentId = 0, steht danach direkt
    /// hinter seinem bisherigen Oberpunkt). Nur normale Listen, nur eine Ebene. Rückgabe: Fehlertext oder null.
    /// </summary>
    public string? SetParent(long id, long itemId, long parentId)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        if (c.ExecuteScalar<string>("SELECT type FROM notes WHERE id = @id", new { id }, tx) != NoteTypes.List)
            return "Unterpunkte gibt es nur in normalen Listen.";
        var rows = TreeRows(c, tx, id);
        var item = rows.FirstOrDefault(r => r.Id == itemId);
        if (item is null) return "Eintrag nicht gefunden.";
        if (parentId > 0)
        {
            var parent = rows.FirstOrDefault(r => r.Id == parentId);
            if (parent is null || parent.Id == itemId) return "Ungültiger Oberpunkt.";
            if (parent.ParentId is not null) return "Nur eine Ebene Unterpunkte möglich.";
            if (rows.Any(r => r.ParentId == itemId)) return "Ein Eintrag mit Unterpunkten kann nicht eingerückt werden.";
            var pos = rows.Where(r => r.ParentId == parentId).Select(r => r.Position).DefaultIfEmpty(parent.Position).Max() + 1;
            c.Execute("UPDATE note_items SET parent_id = @parentId, position = @pos WHERE id = @itemId", new { itemId, parentId, pos }, tx);
            SyncDone(c, tx, itemId, item.Done);
        }
        else if (item.ParentId is { } oldParent)
        {
            var p = rows.First(r => r.Id == oldParent).Position;
            var next = rows.Where(r => r.ParentId is null && r.Position > p).Select(r => (double?)r.Position).Min();
            var pos = next is null ? p + 1 : (p + next.Value) / 2;
            c.Execute("UPDATE note_items SET parent_id = NULL, position = @pos WHERE id = @itemId", new { itemId, pos }, tx);
            // Der bisherige Oberpunkt richtet sich nach den verbliebenen Unterpunkten
            if (rows.Any(r => r.ParentId == oldParent && r.Id != itemId))
            {
                var allDone = c.ExecuteScalar<long>("SELECT count(*) FROM note_items WHERE parent_id = @oldParent AND done = 0", new { oldParent }, tx) == 0;
                c.Execute("UPDATE note_items SET done = @allDone WHERE id = @oldParent", new { oldParent, allDone }, tx);
            }
        }
        Touch(c, tx, id);
        tx.Commit();
        return null;
    }

    // ---------- Einkaufsliste ----------

    /// <summary>
    /// Artikel hinzufügen ohne Duplikate: steht er offen auf der Liste → mit Mengenangabe („2x …“, „400 g …“) wird addiert
    /// („increased“), ohne nur „exists“; ist er abgehakt → wieder offen mit der neuen Menge („revived“).
    /// Kategorie: gelernt (category_map) → Startwörterbuch → keine.
    /// </summary>
    /// <param name="categoryId">Ladenbereich vorgeben (Eingabe direkt unter „Kühlregal“): gilt für neue Artikel und wird gelernt.</param>
    public ItemDto AddShoppingItem(long id, string input, long? categoryId = null)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var parsed = Amounts.Parse(input);
        var (qty, amount, text, explicitQty) = parsed;
        var key = Shopping.Key(text);
        var shopSet = NoteSet(c, tx, id); // Gruppierung der Einkaufsliste: Ladenbereiche oder z. B. „Läden“
        if (categoryId is { } given && c.ExecuteScalar<long?>("SELECT set_id FROM shop_categories WHERE id = @given", new { given }, tx) != shopSet)
            categoryId = null;
        if (categoryId is not null)
            c.Execute("""
                INSERT INTO category_map (set_id, key, category_id) VALUES (@shopSet, @key, @categoryId)
                ON CONFLICT(set_id, key) DO UPDATE SET category_id = excluded.category_id
                """, new { shopSet, key, categoryId }, tx);
        var same = c.Query<ItemDto>("SELECT id, note_id, text, done, position, category_id, qty, amount FROM note_items WHERE note_id = @id", new { id }, tx)
                    .Where(i => Shopping.Key(i.Text) == key).ToList();
        ItemDto result;
        if (same.FirstOrDefault(i => !i.Done) is { } open)
        {
            if (!explicitQty)
            {
                open.Result = "exists";
                tx.Commit();
                return open;
            }
            (open.Qty, open.Amount) = Amounts.Sum(open.Qty, open.Amount, parsed);
            c.Execute("UPDATE note_items SET qty = @Qty, amount = @Amount WHERE id = @Id", new { open.Qty, open.Amount, open.Id }, tx);
            open.Result = "increased";
            result = open;
        }
        else if (same.FirstOrDefault() is { } done)
        {
            var pos = MaxPos(c, tx, id) + 1;
            c.Execute("UPDATE note_items SET done = 0, text = @text, position = @pos, qty = @qty, amount = @amount WHERE id = @iid", new { iid = done.Id, text, pos, qty, amount }, tx);
            result = new ItemDto { Id = done.Id, NoteId = id, Text = text, Position = pos, CategoryId = done.CategoryId, Qty = qty, Amount = amount, Result = "revived" };
        }
        else
        {
            var pos = MaxPos(c, tx, id) + 1;
            var category = categoryId ?? CategoryFor(c, tx, shopSet, key);
            var itemId = c.ExecuteScalar<long>("INSERT INTO note_items (note_id, text, done, position, category_id, qty, amount) VALUES (@id, @text, 0, @pos, @category, @qty, @amount) RETURNING id",
                new { id, text, pos, category, qty, amount }, tx);
            result = new ItemDto { Id = itemId, NoteId = id, Text = text, Position = pos, CategoryId = category, Qty = qty, Amount = amount, Result = "added" };
        }
        Remember(c, tx, id, text);
        Touch(c, tx, id);
        tx.Commit();
        return result;
    }

    private static long ShopSet(SqliteConnection c, SqliteTransaction? tx) =>
        c.ExecuteScalar<long>("SELECT id FROM group_sets WHERE kind = 'shop' ORDER BY id LIMIT 1", transaction: tx);

    /// <summary>Gruppierung einer Einkaufsliste: die gewählte (z. B. „Läden“), sonst die Ladenbereiche.</summary>
    private static long NoteSet(SqliteConnection c, SqliteTransaction? tx, long noteId) =>
        c.ExecuteScalar<long?>("SELECT group_set_id FROM notes WHERE id = @noteId AND group_set_id IN (SELECT id FROM group_sets)", new { noteId }, tx)
        ?? ShopSet(c, tx);

    /// <summary>
    /// Gruppe für einen Eintrag in einer Gruppierung: gelernt → (nur Ladenbereiche) Startwörterbuch über seed_key,
    /// das auch nach Umbenennen greift → keine.
    /// </summary>
    private static long? CategoryFor(SqliteConnection c, SqliteTransaction? tx, long? setId, string key)
    {
        if (setId is null) return null;
        var learned = c.ExecuteScalar<long?>("SELECT category_id FROM category_map WHERE set_id = @setId AND key = @key", new { setId, key }, tx);
        if (learned is not null) return learned;
        // „mehl, zum bestäuben“: der Hinweis nach dem Komma soll die Zuordnung nicht bestimmen
        if (key.IndexOf(',') is > 0 and var comma && CategoryFor(c, tx, setId, key[..comma].TrimEnd()) is { } main) return main;
        if (Shopping.Guess(key) is not { } seed) return null;
        return c.ExecuteScalar<long?>("""
            SELECT c.id FROM shop_categories c JOIN group_sets s ON s.id = c.set_id
            WHERE c.set_id = @setId AND s.kind = 'shop' AND c.seed_key = @seed ORDER BY c.id LIMIT 1
            """, new { setId, seed }, tx);
    }

    /// <summary>Darf diese Gruppe in dieser Notiz verwendet werden (gehört zu ihrer Gruppierung)?</summary>
    public bool CategoryAllowed(long id, long categoryId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("""
            SELECT count(*) FROM notes n JOIN shop_categories k ON k.set_id = n.group_set_id WHERE n.id = @id AND k.id = @categoryId
            """, new { id, categoryId }) > 0;
    }

    /// <summary>Gruppierung einer normalen Liste wählen (null = keine). Fremde Gruppen fallen weg, gelernte werden zugeordnet.</summary>
    public void SetGroupSet(long id, long? setId)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE notes SET group_set_id = @setId, updated = @t WHERE id = @id", new { id, setId, t = Db.Now() }, tx);
        c.Execute("""
            UPDATE note_items SET category_id = NULL WHERE note_id = @id AND category_id IS NOT NULL
              AND (@setId IS NULL OR category_id NOT IN (SELECT id FROM shop_categories WHERE set_id = @setId))
            """, new { id, setId }, tx);
        if (setId is not null)
            foreach (var (itemId, text) in c.Query<(long, string)>(
                         "SELECT id, text FROM note_items WHERE note_id = @id AND category_id IS NULL AND parent_id IS NULL", new { id }, tx).ToList())
                c.Execute("UPDATE note_items SET category_id = @cat WHERE id = @itemId", new { itemId, cat = CategoryFor(c, tx, setId, Shopping.Key(text)) }, tx);
        tx.Commit();
    }

    private static void Remember(SqliteConnection c, SqliteTransaction tx, long id, string text) =>
        c.Execute("""
            INSERT INTO item_history (note_id, key, text, uses, last_used) VALUES (@id, @key, @text, 1, @t)
            ON CONFLICT(note_id, key) DO UPDATE SET text = @text, uses = uses + 1, last_used = @t
            """, new { id, key = Shopping.Key(text), text, t = Db.Now() }, tx);

    public void ForgetSuggestion(long id, string text)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM item_history WHERE note_id = @id AND key = @key", new { id, key = Shopping.Key(text) });
    }

    /// <summary>Vorschläge aus früheren Einträgen dieser Liste, ohne die gerade offenen Artikel.</summary>
    public List<Suggestion> Suggestions(long id, string query, int max = 12)
    {
        using var c = db.Open();
        var q = Shopping.Key(query);
        var open = c.Query<string>("SELECT text FROM note_items WHERE note_id = @id AND done = 0", new { id }).Select(Shopping.Key).ToHashSet();
        return c.Query<(string Key, string Text, long Uses)>(
                "SELECT key, text, uses FROM item_history WHERE note_id = @id ORDER BY uses DESC, last_used DESC", new { id })
            .Where(h => !open.Contains(h.Key) && (q.Length == 0 || h.Key.Contains(q, StringComparison.Ordinal)))
            .OrderBy(h => q.Length > 0 && !h.Key.StartsWith(q, StringComparison.Ordinal)) // Wortanfang zuerst
            .Take(max)
            .ToList()
            .Select(h => new Suggestion(h.Text, CategoryFor(c, null, NoteSet(c, null, id), h.Key), h.Uses))
            .ToList();
    }

    // ---------- Zähler ----------

    public CounterDto AddCounter(long id, string name)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var pos = (c.ExecuteScalar<double?>("SELECT max(position) FROM counters WHERE note_id = @id", new { id }, tx) ?? -1) + 1;
        var cid = c.ExecuteScalar<long>("INSERT INTO counters (note_id, name, value, position) VALUES (@id, @name, 0, @pos) RETURNING id",
            new { id, name, pos }, tx);
        Touch(c, tx, id);
        tx.Commit();
        return new CounterDto { Id = cid, NoteId = id, Name = name, Position = pos };
    }

    public bool RenameCounter(long id, long cid, string name)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var n = c.Execute("UPDATE counters SET name = @name WHERE id = @cid AND note_id = @id", new { id, cid, name }, tx);
        if (n == 1) Touch(c, tx, id);
        tx.Commit();
        return n == 1;
    }

    public bool DeleteCounter(long id, long cid)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var n = c.Execute("DELETE FROM counters WHERE id = @cid AND note_id = @id", new { id, cid }, tx);
        if (n == 1) Touch(c, tx, id);
        tx.Commit();
        return n == 1;
    }

    /// <summary>Atomar hoch-/runterzählen (nie unter 0) und im Verlauf festhalten. null = Zähler unbekannt.</summary>
    public CounterDto? Count(Viewer v, long id, long cid, int delta)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var before = c.QuerySingleOrDefault<CounterDto>("SELECT id, note_id, name, value, position FROM counters WHERE id = @cid AND note_id = @id", new { id, cid }, tx);
        if (before is null) return null;
        var value = Math.Max(0, before.Value + delta);
        if (value != before.Value)
        {
            c.Execute("UPDATE counters SET value = @value WHERE id = @cid", new { cid, value }, tx);
            c.Execute("INSERT INTO counter_events (note_id, counter_name, user_id, kind, delta, at) VALUES (@id, @name, @u, 'count', @d, @t)",
                new { id, name = before.Name, u = v.Id, d = value - before.Value, t = Db.Now() }, tx);
            Touch(c, tx, id);
        }
        tx.Commit();
        before.Value = value;
        return before;
    }

    /// <summary>Alle Zähler auf 0; der alte Stand bleibt als Eintrag im Verlauf erhalten.</summary>
    public bool ResetCounters(Viewer v, long id)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var counters = c.Query<CounterDto>("SELECT id, note_id, name, value, position FROM counters WHERE note_id = @id ORDER BY position, id", new { id }, tx).ToList();
        if (counters.All(x => x.Value == 0)) return false;
        var snapshot = JsonSerializer.Serialize(counters.Select(x => new { x.Name, x.Value }));
        c.Execute("UPDATE counters SET value = 0 WHERE note_id = @id", new { id }, tx);
        c.Execute("INSERT INTO counter_events (note_id, counter_name, user_id, kind, delta, snapshot, at) VALUES (@id, '', @u, 'reset', 0, @snapshot, @t)",
            new { id, u = v.Id, snapshot, t = Db.Now() }, tx);
        Touch(c, tx, id);
        tx.Commit();
        return true;
    }

    public List<CounterEventDto> History(long id, int max = 200)
    {
        using var c = db.Open();
        return c.Query<CounterEventDto>("""
            SELECT e.id, e.counter_name, coalesce(u.display_name, e.user_id) AS user_name, e.kind, e.delta, e.snapshot, e.at
            FROM counter_events e LEFT JOIN users u ON u.id = e.user_id
            WHERE e.note_id = @id ORDER BY e.id DESC LIMIT @max
            """, new { id, max }).ToList();
    }

    public bool DeleteItem(long id, long itemId)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var n = c.Execute("DELETE FROM note_items WHERE id = @itemId AND note_id = @id", new { id, itemId }, tx);
        if (n == 1) Touch(c, tx, id);
        tx.Commit();
        return n == 1;
    }

    /// <summary>Erledigte Einträge auf einmal entfernen (z. B. nach dem Einkauf).</summary>
    public int DeleteDoneItems(long id)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var n = c.Execute("DELETE FROM note_items WHERE note_id = @id AND done = 1", new { id }, tx);
        if (n > 0) Touch(c, tx, id);
        tx.Commit();
        return n;
    }

    /// <summary>
    /// Neue Reihenfolge; optional mit Struktur (parentIds parallel zu itemIds, null = oberste Ebene).
    /// Rückgabe: Fehlertext oder null.
    /// </summary>
    public string? Reorder(long id, IReadOnlyList<long> itemIds, IReadOnlyList<long?>? parentIds = null)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        if (parentIds is not null)
        {
            if (parentIds.Count != itemIds.Count) return "Struktur passt nicht zur Reihenfolge.";
            // Einkaufsliste: Unterpunkte für die Ansicht ohne Ladenbereiche (persönliche Einstellung)
            if (!NoteTypes.HasItems(c.ExecuteScalar<string>("SELECT type FROM notes WHERE id = @id", new { id }, tx)) && parentIds.Any(p => p is not null))
                return "Unterpunkte gibt es nur in Listen.";
            var ids = TreeRows(c, tx, id).Select(r => r.Id).ToHashSet();
            var seenRoots = new HashSet<long>();
            var parentOf = new Dictionary<long, long?>();
            for (var i = 0; i < itemIds.Count; i++)
            {
                var (item, parent) = (itemIds[i], parentIds[i]);
                if (!ids.Contains(item)) return "Unbekannter Eintrag.";
                if (parent is { } p && (!seenRoots.Contains(p) || p == item)) return "Ein Oberpunkt muss vor seinen Unterpunkten stehen.";
                if (parent is null) seenRoots.Add(item);
                parentOf[item] = parent;
            }
            if (parentOf.Values.Any(p => p is { } pp && parentOf.GetValueOrDefault(pp) is not null)) return "Nur eine Ebene Unterpunkte möglich.";
            if (parentOf.Any(kv => kv.Value is not null && parentOf.Values.Contains(kv.Key))) return "Nur eine Ebene Unterpunkte möglich.";
        }
        for (var i = 0; i < itemIds.Count; i++)
            c.Execute(parentIds is null
                    ? "UPDATE note_items SET position = @i WHERE id = @itemId AND note_id = @id"
                    : "UPDATE note_items SET position = @i, parent_id = @parent WHERE id = @itemId AND note_id = @id",
                new { id, itemId = itemIds[i], i, parent = parentIds?[i] }, tx);
        if (parentIds is not null)
        {
            // Oberpunkte mit Unterpunkten nach diesen richten
            foreach (var p in parentIds.Where(p => p is not null).Distinct())
            {
                var allDone = c.ExecuteScalar<long>("SELECT count(*) FROM note_items WHERE parent_id = @p AND done = 0", new { p }, tx) == 0;
                c.Execute("UPDATE note_items SET done = @allDone WHERE id = @p", new { p, allDone }, tx);
            }
        }
        Touch(c, tx, id);
        tx.Commit();
        return null;
    }

    private static void Touch(SqliteConnection c, SqliteTransaction tx, long id) =>
        c.Execute("UPDATE notes SET updated = @t WHERE id = @id", new { id, t = Db.Now() }, tx);
}

public sealed class NewNote
{
    public string Type { get; set; } = NoteTypes.Text;
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Color { get; set; } = "";
    public string Visibility { get; set; } = Visibilities.Private;
    public List<string> ShareUserIds { get; set; } = [];
    public List<NewItem> Items { get; set; } = [];
    public List<NewCounter> Counters { get; set; } = [];
    public long? GroupSetId { get; set; }
    public bool Pinned { get; set; }
    public List<string> Labels { get; set; } = [];
}

/// <param name="ParentIndex">Index des Oberpunkts in derselben Liste (nur normale Listen, muss davor stehen).</param>
public sealed record NewItem(string Text, bool Done, long? CategoryId = null, int? ParentIndex = null);
public sealed record NewCounter(string Name, long Value = 0);
