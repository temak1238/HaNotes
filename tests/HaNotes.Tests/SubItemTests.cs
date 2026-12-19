using System.Net;
using System.Net.Http.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Unterpunkte wie bei Google Keep: eine Ebene, Abhaken über die Ebenen.</summary>
public class SubItemTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private HttpClient C => _app.Client(Anna);

    private async Task<NoteDto> Get(long id) => (await C.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!;
    private static ItemDto I(NoteDto n, string text) => n.Items.Single(i => i.Text == text);

    /// <summary>Liste: Serien (mit Breaking Bad, Dark), Filme.</summary>
    private async Task<NoteDto> Medien()
    {
        var n = await C.CreateAsync(new { type = "list", title = "Medien", items = new[] {
            new { text = "Serien", done = false }, new { text = "Breaking Bad", done = false },
            new { text = "Dark", done = false }, new { text = "Filme", done = false } } });
        foreach (var t in new[] { "Breaking Bad", "Dark" })
            (await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, t).Id}", new { parentId = I(n, "Serien").Id })).EnsureSuccessStatusCode();
        return await Get(n.Id);
    }

    [Fact]
    public async Task Einruecken_und_herausholen()
    {
        var n = await Medien();
        var serien = I(n, "Serien").Id;
        Assert.Equal((serien, serien), (I(n, "Breaking Bad").ParentId, I(n, "Dark").ParentId));
        Assert.Null(I(n, "Filme").ParentId);

        (await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Breaking Bad").Id}", new { parentId = 0 })).EnsureSuccessStatusCode();
        n = await Get(n.Id);
        Assert.Null(I(n, "Breaking Bad").ParentId);
        // steht direkt hinter „Serien“ und vor „Filme“
        Assert.True(I(n, "Breaking Bad").Position > I(n, "Serien").Position && I(n, "Breaking Bad").Position < I(n, "Filme").Position);
    }

    [Fact]
    public async Task Nur_eine_Ebene_und_nur_normale_Listen()
    {
        var n = await Medien();
        // Unterpunkt unter einen Unterpunkt
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Filme").Id}", new { parentId = I(n, "Dark").Id })).StatusCode);
        // Oberpunkt mit Unterpunkten einrücken
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Serien").Id}", new { parentId = I(n, "Filme").Id })).StatusCode);
        // sich selbst
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Filme").Id}", new { parentId = I(n, "Filme").Id })).StatusCode);

        var shop = await C.CreateAsync(new { type = "shopping", items = new[] { new { text = "Milch", done = false }, new { text = "Brot", done = false } } });
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PatchAsJsonAsync($"api/notes/{shop.Id}/items/{shop.Items[1].Id}", new { parentId = shop.Items[0].Id })).StatusCode);
    }

    [Fact]
    public async Task Abhaken_ueber_die_Ebenen()
    {
        var n = await Medien();
        // Oberpunkt abhaken → alle Unterpunkte
        await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Serien").Id}", new { done = true });
        n = await Get(n.Id);
        Assert.True(I(n, "Breaking Bad").Done && I(n, "Dark").Done);

        // Ein Unterpunkt wieder offen → Oberpunkt offen
        await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Dark").Id}", new { done = false });
        n = await Get(n.Id);
        Assert.False(I(n, "Serien").Done);
        Assert.True(I(n, "Breaking Bad").Done);

        // Letzter Unterpunkt abgehakt → Oberpunkt abgehakt
        await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Dark").Id}", new { done = true });
        Assert.True(I(await Get(n.Id), "Serien").Done);

        // Oberpunkt wieder öffnen → Unterpunkte offen
        await C.PatchAsJsonAsync($"api/notes/{n.Id}/items/{I(n, "Serien").Id}", new { done = false });
        n = await Get(n.Id);
        Assert.False(I(n, "Breaking Bad").Done || I(n, "Dark").Done);
    }

    [Fact]
    public async Task Oberpunkt_loeschen_loescht_Unterpunkte()
    {
        var n = await Medien();
        Assert.Equal(HttpStatusCode.NoContent, (await C.DeleteAsync($"api/notes/{n.Id}/items/{I(n, "Serien").Id}")).StatusCode);
        Assert.Equal(["Filme"], (await Get(n.Id)).Items.Select(i => i.Text));
    }

    [Fact]
    public async Task Sortieren_mit_Struktur()
    {
        var n = await Medien();
        long Id(string t) => I(n, t).Id;
        // Filme nach oben, Dark unter Filme
        var ok = await C.PutAsJsonAsync($"api/notes/{n.Id}/items/order", new
        {
            itemIds = new[] { Id("Filme"), Id("Dark"), Id("Serien"), Id("Breaking Bad") },
            parentIds = new long?[] { null, Id("Filme"), null, Id("Serien") },
        });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        n = await Get(n.Id);
        Assert.Equal(Id("Filme"), I(n, "Dark").ParentId);
        Assert.Equal(["Filme", "Dark", "Serien", "Breaking Bad"], n.Items.OrderBy(i => i.Position).Select(i => i.Text));

        // Unterpunkt vor seinem Oberpunkt / zwei Ebenen → abgelehnt
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PutAsJsonAsync($"api/notes/{n.Id}/items/order", new
        {
            itemIds = new[] { Id("Dark"), Id("Filme"), Id("Serien"), Id("Breaking Bad") },
            parentIds = new long?[] { Id("Filme"), null, null, Id("Serien") },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await C.PutAsJsonAsync($"api/notes/{n.Id}/items/order", new
        {
            itemIds = new[] { Id("Filme"), Id("Dark"), Id("Serien"), Id("Breaking Bad") },
            parentIds = new long?[] { null, Id("Filme"), Id("Filme"), Id("Serien") },
        })).StatusCode);
    }

    [Fact]
    public async Task Umwandeln_Text_Liste_behaelt_Einrueckung()
    {
        var n = await Medien();
        var text = (await (await C.PatchAsJsonAsync($"api/notes/{n.Id}", new { type = "text" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal("Serien\n  Breaking Bad\n  Dark\nFilme", text.Body);

        var list = (await (await C.PatchAsJsonAsync($"api/notes/{n.Id}", new { type = "list" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal(I(list, "Serien").Id, I(list, "Dark").ParentId);
        Assert.Null(I(list, "Filme").ParentId);

        // In eine Einkaufsliste: flach
        var shop = (await (await C.PatchAsJsonAsync($"api/notes/{n.Id}", new { type = "shopping" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.All(shop.Items, i => Assert.Null(i.ParentId));
    }
}
