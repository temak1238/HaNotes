using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Persönliche Ansicht der Einkaufsliste: nach Ladenbereichen oder als einfache Liste mit Unterpunkten.</summary>
public class ShoppingViewTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Eingeklappte_Gruppen_sind_persoenlich_und_je_Liste()
    {
        var anna = _app.Client(Anna);
        static async Task<string[]> Get(HttpClient c) => JsonDocument.Parse(await c.GetStringAsync("api/me")).RootElement
            .GetProperty("prefs").GetProperty("collapsed").EnumerateArray().Select(x => x.GetString()!).Order().ToArray();
        Task Put(long note, long group, bool on) => anna.PutAsJsonAsync("api/me/collapsed", new { noteId = note, groupId = group, collapsed = on });

        Assert.Empty(await Get(anna));
        await Task.WhenAll(Put(1, 3, true), Put(1, 0, true), Put(2, 3, true)); // gleichzeitig: nichts geht verloren
        await Put(1, 3, true); // doppelt → ein Eintrag
        Assert.Equal(["1:0", "1:3", "2:3"], await Get(anna));
        Assert.Empty(await Get(_app.Client(Ben)));
        await Put(1, 3, false);
        Assert.Equal(["1:0", "2:3"], await Get(anna));
    }

    [Fact]
    public async Task Ansicht_ohne_Ladenbereiche_ist_persoenlich_und_erlaubt_Unterpunkte()
    {
        var anna = _app.Client(Anna);
        var me = JsonDocument.Parse(await anna.GetStringAsync("api/me")).RootElement;
        Assert.True(me.GetProperty("prefs").GetProperty("shopAreas").GetBoolean()); // Standard: nach Bereichen

        (await anna.PutAsJsonAsync("api/me/prefs", new { shopAreas = false })).EnsureSuccessStatusCode();
        Assert.False(JsonDocument.Parse(await anna.GetStringAsync("api/me")).RootElement.GetProperty("prefs").GetProperty("shopAreas").GetBoolean());
        Assert.True(JsonDocument.Parse(await _app.Client(Ben).GetStringAsync("api/me")).RootElement.GetProperty("prefs").GetProperty("shopAreas").GetBoolean());

        // Tastatur beim Öffnen: Standard an, persönlich abschaltbar, ändert die Ladenbereiche nicht
        Assert.True(me.GetProperty("prefs").GetProperty("openKeyboard").GetBoolean());
        (await anna.PutAsJsonAsync("api/me/prefs", new { openKeyboard = false })).EnsureSuccessStatusCode();
        var prefs = JsonDocument.Parse(await anna.GetStringAsync("api/me")).RootElement.GetProperty("prefs");
        Assert.False(prefs.GetProperty("openKeyboard").GetBoolean());
        Assert.False(prefs.GetProperty("shopAreas").GetBoolean());
        Assert.True(JsonDocument.Parse(await _app.Client(Ben).GetStringAsync("api/me")).RootElement.GetProperty("prefs").GetProperty("openKeyboard").GetBoolean());

        // Unterpunkt in der Einkaufsliste: „Kuchen“ → „Mehl“ eingerückt
        var list = (await (await anna.PostAsync("api/shopping/main", null)).Content.ReadFromJsonAsync<NoteDto>())!;
        var kuchen = (await (await anna.PostAsJsonAsync($"api/notes/{list.Id}/items", new { text = "Kuchen" })).Content.ReadFromJsonAsync<ItemDto>())!;
        var mehl = (await (await anna.PostAsJsonAsync($"api/notes/{list.Id}/items", new { text = "Mehl" })).Content.ReadFromJsonAsync<ItemDto>())!;
        (await anna.PutAsJsonAsync($"api/notes/{list.Id}/items/order", new { itemIds = new[] { kuchen.Id, mehl.Id }, parentIds = new long?[] { null, kuchen.Id } })).EnsureSuccessStatusCode();
        var items = (await anna.GetFromJsonAsync<NoteDto>($"api/notes/{list.Id}"))!.Items;
        Assert.Equal(kuchen.Id, items.Single(i => i.Id == mehl.Id).ParentId);
    }
}

/// <summary>Eine Haupt-Einkaufsliste für die Familie (🛒-Knopf, später Sprachbefehle).</summary>
public class MainShoppingTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private static async Task<NoteDto> OpenMain(HttpClient c) =>
        (await (await c.PostAsync("api/shopping/main", null)).Content.ReadFromJsonAsync<NoteDto>())!;

    private static async Task<long?> MainId(HttpClient c)
    {
        var me = await c.GetFromJsonAsync<JsonElement>("api/me");
        return me.GetProperty("mainShoppingId").ValueKind == JsonValueKind.Null ? null : me.GetProperty("mainShoppingId").GetInt64();
    }

    [Fact]
    public async Task Gleichzeitige_Klicks_ergeben_eine_Liste_fuer_die_Familie()
    {
        var anna = _app.Client(Anna);
        var ben = _app.Client(Ben);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).SelectMany(_ => new[] { OpenMain(anna), OpenMain(ben) }));
        Assert.Single(results.Select(r => r.Id).Distinct());
        var main = results[0];
        Assert.Equal(("shopping", "family", "Einkaufsliste"), (main.Type, main.Visibility, main.Title));
        Assert.Single(await anna.NotesAsync(), n => n.Type == "shopping");
        Assert.Equal(main.Id, await MainId(ben));
    }

    [Fact]
    public async Task Geloeschte_Hauptliste_wird_neu_angelegt()
    {
        var c = _app.Client(Anna);
        var first = await OpenMain(c);
        await c.DeleteAsync($"api/notes/{first.Id}");
        Assert.Null(await MainId(c));
        var second = await OpenMain(c);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task Vorhandene_Familien_Einkaufsliste_wird_uebernommen()
    {
        var c = _app.Client(Anna);
        var alt = await c.CreateAsync(new { type = "shopping", title = "Einkaufsliste", visibility = "family" });
        var neuer = await c.CreateAsync(new { type = "shopping", title = "Einkaufsliste", visibility = "family" });
        await c.CreateAsync(new { type = "shopping", title = "Privat" });
        var main = await OpenMain(c);
        Assert.Equal(neuer.Id, main.Id);
        Assert.Equal(3, (await c.NotesAsync()).Count(n => n.Type == "shopping")); // keine weitere angelegt
        Assert.NotEqual(alt.Id, main.Id);
    }

    [Fact]
    public async Task Hauptliste_umstellen()
    {
        var c = _app.Client(Anna);
        var main = await OpenMain(c);
        var other = await c.CreateAsync(new { type = "shopping", title = "Baumarkt", visibility = "family" });
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("api/shopping/main", new { noteId = other.Id })).StatusCode);
        Assert.Equal(other.Id, (await OpenMain(c)).Id);

        var text = await c.CreateAsync(new { title = "kein Einkauf" });
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("api/shopping/main", new { noteId = text.Id })).StatusCode);
        var privat = await _app.Client(Ben).CreateAsync(new { type = "shopping" });
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("api/shopping/main", new { noteId = privat.Id })).StatusCode);
        Assert.NotEqual(main.Id, (await OpenMain(c)).Id);
    }

    [Fact]
    public async Task Technisches_Konto_bekommt_eigene_Liste_und_aendert_nichts()
    {
        await _app.Client(Anna, admin: true).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Anna, Ben } });
        var familyMain = await OpenMain(_app.Client(Anna));
        var t = _app.Client(Wandtablet);
        var own = await OpenMain(t);
        Assert.NotEqual(familyMain.Id, own.Id);
        Assert.Equal("private", own.Visibility);
        Assert.Equal(own.Id, (await OpenMain(t)).Id); // keine weitere Liste
        Assert.Equal(HttpStatusCode.Forbidden, (await t.PutAsJsonAsync("api/shopping/main", new { noteId = own.Id })).StatusCode);
        Assert.Equal(familyMain.Id, await MainId(_app.Client(Ben)));
    }
}
