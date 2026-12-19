namespace HaNotes;

/// <summary>
/// Die Haupt-Einkaufsliste der Familie: Ziel des 🛒-Knopfs und später der Sprachbefehle
/// („Milch auf die Einkaufsliste“). Gespeichert als Einstellung „main_shopping“ (Notiz-ID).
/// </summary>
public sealed class MainShopping(Db db, NoteStore store)
{
    private const string Key = "main_shopping";
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>ID der Haupt-Einkaufsliste, falls sie existiert, eine Einkaufsliste ist und der Betrachter sie sieht.</summary>
    public long? IdFor(Viewer v)
    {
        if (!long.TryParse(db.GetSetting(Key), out var id)) return null;
        return store.TypeOf(id) == NoteTypes.ShoppingList && store.CanSee(v, id) ? id : null;
    }

    /// <summary>Festlegen (nur sichtbare Einkaufslisten). Rückgabe: Fehlertext oder null.</summary>
    public string? Set(Viewer v, long id)
    {
        if (store.TypeOf(id) != NoteTypes.ShoppingList) return "Das ist keine Einkaufsliste.";
        if (!store.CanSee(v, id)) return "Liste nicht gefunden.";
        db.SetSetting(Key, id.ToString());
        return null;
    }

    /// <summary>
    /// Haupt-Einkaufsliste holen oder anlegen (für die Familie freigegeben). Gesperrt, damit zwei gleichzeitige
    /// Klicks nicht zwei Listen erzeugen. Wer nicht zur Familie gehört, bekommt seine eigene neueste Einkaufsliste.
    /// </summary>
    public async Task<(long Id, bool Created)> EnsureAsync(Viewer v)
    {
        await _lock.WaitAsync();
        try
        {
            if (IdFor(v) is { } existing) return (existing, false);
            if (v.IsFamily)
            {
                // Noch keine (gültige) Hauptliste: vorhandene Familien-Einkaufsliste übernehmen statt eine weitere anzulegen
                var family = store.List(v).Where(n => n.Type == NoteTypes.ShoppingList && n.Visibility == Visibilities.Family && !n.Archived)
                                  .OrderByDescending(n => n.Updated).FirstOrDefault();
                if (family is not null)
                {
                    db.SetSetting(Key, family.Id.ToString());
                    return (family.Id, false);
                }
            }
            else
            {
                var own = store.List(v).Where(n => n.Type == NoteTypes.ShoppingList && n.CanManage)
                               .OrderByDescending(n => n.Updated).FirstOrDefault();
                if (own is not null) return (own.Id, false);
            }
            var id = store.Create(v, new NewNote
            {
                Type = NoteTypes.ShoppingList,
                Title = "Einkaufsliste",
                Visibility = v.IsFamily ? Visibilities.Family : Visibilities.Private,
            });
            if (v.IsFamily) db.SetSetting(Key, id.ToString());
            return (id, true);
        }
        finally { _lock.Release(); }
    }
}
