using Dapper;

namespace HaNotes;

/// <summary>Eine Gruppe innerhalb einer Gruppierung (z. B. „Kühlregal“ in „Ladenbereiche“, „Serien“ in „Medien“).</summary>
public sealed class CategoryDto
{
    public long Id { get; set; }
    public long SetId { get; set; }
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public double Position { get; set; }
}

/// <summary>Gruppierung: „Ladenbereiche“ (kind = shop, mit Startwörterbuch, nicht löschbar) oder eigene (kind = custom).</summary>
public sealed class GroupSetDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Kind { get; set; } = "custom";
    public double Position { get; set; }
    public List<CategoryDto> Groups { get; set; } = [];
}

/// <summary>
/// Gruppierungen und ihre Gruppen – gemeinsam für die ganze Familie, frei bearbeitbar.
/// Die Reihenfolge der Gruppen ist die Anzeigereihenfolge (bei Ladenbereichen: Weg durch den Laden).
/// </summary>
public sealed class CategoryStore(Db db)
{
    public const int MaxName = 40, MaxIcon = 8, MaxCount = 60, MaxSets = 30;
    public const string Shop = "shop", Custom = "custom";

    // ---------- Gruppierungen ----------

    public long ShopSetId()
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("SELECT id FROM group_sets WHERE kind = 'shop' ORDER BY id LIMIT 1");
    }

    public List<GroupSetDto> Sets()
    {
        using var c = db.Open();
        var sets = c.Query<GroupSetDto>("SELECT id, name, icon, kind, position FROM group_sets ORDER BY kind = 'custom', position, id").ToList();
        var groups = c.Query<CategoryDto>("SELECT id, set_id, name, icon, position FROM shop_categories ORDER BY position, id").ToList();
        foreach (var s in sets) s.Groups = groups.Where(g => g.SetId == s.Id).ToList();
        return sets;
    }

    public GroupSetDto? Set(long setId) => Sets().FirstOrDefault(s => s.Id == setId);

    public bool SetNameTaken(string name, long? exceptId = null) =>
        Sets().Any(s => s.Id != exceptId && string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase));

    public GroupSetDto AddSet(string name, string icon)
    {
        using var c = db.Open();
        var pos = (c.ExecuteScalar<double?>("SELECT max(position) FROM group_sets") ?? 0) + 1;
        var id = c.ExecuteScalar<long>("INSERT INTO group_sets (name, icon, kind, position) VALUES (@name, @icon, 'custom', @pos) RETURNING id",
            new { name, icon, pos });
        return new GroupSetDto { Id = id, Name = name, Icon = icon, Position = pos };
    }

    public bool UpdateSet(long setId, string? name, string? icon)
    {
        using var c = db.Open();
        return c.Execute("UPDATE group_sets SET name = coalesce(@name, name), icon = coalesce(@icon, icon) WHERE id = @setId",
            new { setId, name, icon }) == 1;
    }

    /// <summary>Nur eigene Gruppierungen; Listen verlieren ihre Gruppierung (SET NULL), Gruppen und Zuordnungen verschwinden.</summary>
    public bool DeleteSet(long setId)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM group_sets WHERE id = @setId AND kind = 'custom'", new { setId }) == 1;
    }

    // ---------- Gruppen ----------

    /// <summary>Gruppen einer Gruppierung (ohne Angabe: Ladenbereiche).</summary>
    public List<CategoryDto> List(long? setId = null)
    {
        var sid = setId ?? ShopSetId();
        using var c = db.Open();
        return c.Query<CategoryDto>("SELECT id, set_id, name, icon, position FROM shop_categories WHERE set_id = @sid ORDER BY position, id", new { sid }).ToList();
    }

    public long? SetOf(long categoryId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long?>("SELECT set_id FROM shop_categories WHERE id = @categoryId", new { categoryId });
    }

    public bool Exists(long id) => SetOf(id) is not null;

    public bool NameTaken(long setId, string name, long? exceptId = null) =>
        List(setId).Any(x => x.Id != exceptId && string.Equals(x.Name, name, StringComparison.CurrentCultureIgnoreCase));

    public CategoryDto Add(long setId, string name, string icon)
    {
        using var c = db.Open();
        var pos = (c.ExecuteScalar<double?>("SELECT max(position) FROM shop_categories WHERE set_id = @setId", new { setId }) ?? -1) + 1;
        var id = c.ExecuteScalar<long>("INSERT INTO shop_categories (set_id, name, icon, position) VALUES (@setId, @name, @icon, @pos) RETURNING id",
            new { setId, name, icon, pos });
        return new CategoryDto { Id = id, SetId = setId, Name = name, Icon = icon, Position = pos };
    }

    public bool Update(long id, string? name, string? icon)
    {
        using var c = db.Open();
        return c.Execute("UPDATE shop_categories SET name = coalesce(@name, name), icon = coalesce(@icon, icon) WHERE id = @id",
            new { id, name, icon }) == 1;
    }

    /// <summary>Löschen: Einträge kommen nach „Ohne Gruppe“ (ON DELETE SET NULL), gelernte Zuordnungen verschwinden (CASCADE).</summary>
    public bool Delete(long id)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM shop_categories WHERE id = @id", new { id }) == 1;
    }

    public void Reorder(long setId, IReadOnlyList<long> ids)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        for (var i = 0; i < ids.Count; i++)
            c.Execute("UPDATE shop_categories SET position = @i WHERE id = @id AND set_id = @setId", new { id = ids[i], i, setId }, tx);
        tx.Commit();
    }
}
