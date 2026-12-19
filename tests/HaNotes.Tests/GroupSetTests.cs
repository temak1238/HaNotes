using System.Net;
using System.Net.Http.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Eigene Gruppierungen (z. B. „Medien“ mit Filme/Serien), pro Liste wählbar.</summary>
public class GroupSetTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();
    private HttpClient C => _app.Client(Anna);

    private async Task<GroupSetDto> NewSet(string name, params string[] groups)
    {
        var set = (await (await C.PostAsJsonAsync("api/groupsets", new { name, icon = "🎬" })).Content.ReadFromJsonAsync<GroupSetDto>())!;
        foreach (var g in groups)
            (await C.PostAsJsonAsync($"api/groupsets/{set.Id}/groups", new { name = g })).EnsureSuccessStatusCode();
        return (await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!.Single(s => s.Id == set.Id);
    }

    private async Task<ItemDto> Add(long id, string text) =>
        (await (await C.PostAsJsonAsync($"api/notes/{id}/items", new { text })).Content.ReadFromJsonAsync<ItemDto>())!;

    private async Task<NoteDto> Get(long id) => (await C.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!;

    [Fact]
    public async Task Ladenbereiche_sind_eine_Gruppierung_und_nicht_loeschbar()
    {
        var sets = (await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!;
        var shop = Assert.Single(sets);
        Assert.Equal(("Ladenbereiche", "shop", 11), (shop.Name, shop.Kind, shop.Groups.Count));
        Assert.Equal(HttpStatusCode.BadRequest, (await C.DeleteAsync($"api/groupsets/{shop.Id}")).StatusCode);
    }

    [Fact]
    public async Task Liste_gruppieren_und_Zuordnung_lernen()
    {
        var medien = await NewSet("Medien", "Filme", "Serien");
        var serien = medien.Groups.Single(g => g.Name == "Serien").Id;

        var a = await C.CreateAsync(new { type = "list", title = "Schauen", groupSetId = medien.Id });
        Assert.Equal(medien.Id, a.GroupSetId);
        var dark = await Add(a.Id, "Dark");
        Assert.Null(dark.CategoryId);
        (await C.PatchAsJsonAsync($"api/notes/{a.Id}/items/{dark.Id}", new { categoryId = serien })).EnsureSuccessStatusCode();

        // Andere Liste mit derselben Gruppierung kennt die Zuordnung
        var b = await C.CreateAsync(new { type = "list", title = "Später", groupSetId = medien.Id });
        Assert.Equal(serien, (await Add(b.Id, "dark")).CategoryId);

        // Ladenbereiche wissen davon nichts (eigene Zuordnungen je Gruppierung)
        var shop = await C.CreateAsync(new { type = "shopping" });
        Assert.Null((await Add(shop.Id, "Dark")).CategoryId);

        // Gruppe einer fremden Gruppierung wird abgelehnt
        var kuehl = (await C.GetFromJsonAsync<List<CategoryDto>>("api/categories"))!.Single(x => x.Name == "Kühlregal").Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{a.Id}/items/{dark.Id}", new { categoryId = kuehl })).StatusCode);
    }

    [Fact]
    public async Task Gruppierung_wechseln_entfernen_und_loeschen()
    {
        var medien = await NewSet("Medien", "Filme", "Serien");
        var serien = medien.Groups.Single(g => g.Name == "Serien").Id;
        var note = await C.CreateAsync(new { type = "list", items = new[] { new { text = "Dark", done = false }, new { text = "Butter", done = false } } });
        Assert.Null(note.GroupSetId);

        // Gruppierung nachträglich wählen
        var r = (await (await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { groupSetId = medien.Id })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal(medien.Id, r.GroupSetId);
        await C.PatchAsJsonAsync($"api/notes/{note.Id}/items/{r.Items[0].Id}", new { categoryId = serien });

        // Wechsel auf Ladenbereiche: Medien-Gruppen fallen weg, Butter bekommt Kühlregal aus dem Startwörterbuch
        var shopId = (await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!.Single(s => s.Kind == "shop").Id;
        r = (await (await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { groupSetId = shopId })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Null(r.Items.Single(i => i.Text == "Dark").CategoryId);
        Assert.NotNull(r.Items.Single(i => i.Text == "Butter").CategoryId);

        // Keine Gruppierung
        r = (await (await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { groupSetId = 0 })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Null(r.GroupSetId);
        Assert.All(r.Items, i => Assert.Null(i.CategoryId));

        // Gruppierung löschen: Liste verliert sie
        await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { groupSetId = medien.Id });
        Assert.Equal(HttpStatusCode.NoContent, (await C.DeleteAsync($"api/groupsets/{medien.Id}")).StatusCode);
        r = await Get(note.Id);
        Assert.Null(r.GroupSetId);
        Assert.DoesNotContain(await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets") ?? [], s => s.Id == medien.Id);
    }

    [Fact]
    public async Task Typwechsel_mit_Gruppierung()
    {
        var medien = await NewSet("Medien", "Serien");
        var note = await C.CreateAsync(new { type = "list", groupSetId = medien.Id, items = new[] { new { text = "Milch", done = false } } });
        // Liste mit eigener Gruppierung → Einkaufsliste: Ladenbereiche
        var shop = (await (await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "shopping" })).Content.ReadFromJsonAsync<NoteDto>())!;
        var shopSet = (await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!.Single(s => s.Kind == "shop");
        Assert.Equal(shopSet.Id, shop.GroupSetId);
        Assert.Equal("Kühlregal", shopSet.Groups.Single(g => g.Id == shop.Items[0].CategoryId).Name);
        // Zurück in eine Liste: bleibt nach Ladenbereichen gruppiert
        var list = (await (await C.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "list" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal(shopSet.Id, list.GroupSetId);
        // Gruppieren nur bei normalen Listen
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{(await C.CreateAsync(new { title = "t" })).Id}", new { groupSetId = medien.Id })).StatusCode);
    }

    [Fact]
    public async Task Gruppierungen_pruefen_Namen_und_Familie()
    {
        await NewSet("Packliste", "Kleidung");
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PostAsJsonAsync("api/groupsets", new { name = "packliste" })).StatusCode);
        var set = (await C.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!.Single(s => s.Name == "Packliste");
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PostAsJsonAsync($"api/groupsets/{set.Id}/groups", new { name = "kleidung" })).StatusCode);
        // Gleicher Gruppenname in anderer Gruppierung ist erlaubt
        (await C.PostAsJsonAsync($"api/groupsets/{set.Id}/groups", new { name = "Getränke" })).EnsureSuccessStatusCode();

        await _app.Client(Anna, admin: true).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Anna, Ben } });
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Wandtablet).PostAsJsonAsync("api/groupsets", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Wandtablet).DeleteAsync($"api/groupsets/{set.Id}")).StatusCode);
    }
}
