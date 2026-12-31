using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Endpunkte für die HA-Erweiterung (To-do-Entitäten für Assist): Token, sichtbare Listen, Einträge.</summary>
public class HaIntegrationTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private HttpClient Integration(string? token = null)
    {
        var c = _app.Factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            token ?? _app.Factory.Services.GetRequiredService<HaIntegration>().Token());
        return c;
    }

    private async Task<JsonElement> Lists(HttpClient c) => JsonDocument.Parse(await c.GetStringAsync("api/integration/lists")).RootElement;

    [Fact]
    public async Task Ohne_richtiges_Token_kein_Zugriff()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Factory.CreateClient().GetAsync("api/integration/lists")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Integration("falsch").GetAsync("api/integration/lists")).StatusCode);
        // Ingress-Header ersetzen das Token nicht
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Client(Anna, admin: true).GetAsync("api/integration/lists")).StatusCode);
        Assert.Equal(64, _app.Factory.Services.GetRequiredService<HaIntegration>().Token().Length);
    }

    [Fact]
    public async Task Haupt_Einkaufsliste_per_Sprachbefehl_befuellen()
    {
        var main = (await (await _app.Client(Anna).PostAsync("api/shopping/main", null)).Content.ReadFromJsonAsync<NoteDto>())!;
        var c = Integration();
        var list = Assert.Single((await Lists(c)).GetProperty("lists").EnumerateArray());
        Assert.Equal(main.Id, list.GetProperty("id").GetInt64());

        // „Füge 2 Milch zur Einkaufsliste hinzu“ → Menge, Bereich, Dublettenschutz wie in HaNotes
        var r = await c.PostAsJsonAsync($"api/integration/lists/{main.Id}/items", new { text = "2 Milch" });
        r.EnsureSuccessStatusCode();
        Assert.Equal("exists", JsonDocument.Parse(await (await c.PostAsJsonAsync($"api/integration/lists/{main.Id}/items", new { text = "Milch" })).Content.ReadAsStringAsync()).RootElement.GetProperty("result").GetString());
        var item = (await _app.Client(Anna).GetFromJsonAsync<NoteDto>($"api/notes/{main.Id}"))!.Items.Single();
        Assert.Equal(("Milch", 2), (item.Text, item.Qty));
        Assert.NotNull(item.CategoryId);
        var text = (await Lists(c)).GetProperty("lists")[0].GetProperty("items")[0].GetProperty("text").GetString();
        Assert.Equal("2× Milch", text);

        // Rezept-App: Artikel und Menge getrennt, der Kochhinweis bleibt weg
        await c.PostAsJsonAsync($"api/integration/lists/{main.Id}/items", new { text = "Ei", description = "3 Stück, Größe L" });
        var ei = (await _app.Client(Anna).GetFromJsonAsync<NoteDto>($"api/notes/{main.Id}"))!.Items.Single(i => i.Id != item.Id);
        Assert.Equal(("Eier", 3), (ei.Text, ei.Qty));
        await c.DeleteAsync($"api/integration/lists/{main.Id}/items/{ei.Id}");

        // Abhaken, umbenennen (mit Menge), löschen
        (await c.PatchAsJsonAsync($"api/integration/lists/{main.Id}/items/{item.Id}", new { done = true })).EnsureSuccessStatusCode();
        (await c.PatchAsJsonAsync($"api/integration/lists/{main.Id}/items/{item.Id}", new { text = "3× Hafermilch" })).EnsureSuccessStatusCode();
        item = (await _app.Client(Anna).GetFromJsonAsync<NoteDto>($"api/notes/{main.Id}"))!.Items.Single();
        Assert.Equal(("Hafermilch", 3, true), (item.Text, item.Qty, item.Done));
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"api/integration/lists/{main.Id}/items/{item.Id}")).StatusCode);
        Assert.Empty((await _app.Client(Anna).GetFromJsonAsync<NoteDto>($"api/notes/{main.Id}"))!.Items);
    }

    [Fact]
    public async Task Dashboard_Karte_Zaehler_und_Textnotiz()
    {
        var admin = _app.Client(Anna, admin: true);
        var txt = await admin.CreateAsync(new { type = "text", title = "WLAN", body = "Gast" });
        var cnt = await admin.CreateAsync(new { type = "counter", title = "Wasser" });
        var counter = await (await admin.PostAsJsonAsync($"api/notes/{cnt.Id}/counters", new { name = "Gläser" })).Content.ReadFromJsonAsync<CounterDto>();
        var c = Integration();
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"api/integration/lists/{cnt.Id}/counters/{counter!.Id}/count", new { delta = 1 })).StatusCode);

        (await admin.PutAsJsonAsync("api/ha-integration/lists", new { noteIds = new[] { txt.Id, cnt.Id } })).EnsureSuccessStatusCode();
        var r = await c.PostAsJsonAsync($"api/integration/lists/{cnt.Id}/counters/{counter.Id}/count", new { delta = 1 });
        r.EnsureSuccessStatusCode();
        await c.PostAsJsonAsync($"api/integration/lists/{cnt.Id}/counters/{counter.Id}/count", new { delta = 1 });

        var lists = (await Lists(c)).GetProperty("lists").EnumerateArray().ToList();
        Assert.Equal("Gast", lists.Single(l => l.GetProperty("id").GetInt64() == txt.Id).GetProperty("body").GetString());
        Assert.Equal(2, lists.Single(l => l.GetProperty("id").GetInt64() == cnt.Id).GetProperty("counters")[0].GetProperty("value").GetInt64());
        // Text/Zähler haben keine Einträge → keine Einträge per Integration anlegbar
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"api/integration/lists/{txt.Id}/items", new { text = "x" })).StatusCode);
    }

    [Theory]
    // Android/Chrome: Titel im subject, Link im text
    [InlineData(null, "Rezept Lasagne", "https://example.com/lasagne", null, "Rezept Lasagne", "https://example.com/lasagne")]
    // Android, App ohne subject: „Titel Link“ im text
    [InlineData(null, null, "Tolles Video https://example.com/v/1", null, "Tolles Video", "https://example.com/v/1")]
    // iOS: url + dazu getippter Text
    [InlineData("https://example.com/a", null, null, "für später", "", "für später\n\nhttps://example.com/a")]
    // reiner Text
    [InlineData(null, null, "Milch nicht vergessen", null, "", "Milch nicht vergessen")]
    public void Geteilter_Inhalt_wird_zur_Notiz(string? url, string? subject, string? text, string? entered, string title, string body)
    {
        var n = HaIntegrationApi.SharedNote(new ShareInput("u", subject, text, url, entered))!;
        Assert.Equal((title, body), (n.Title, n.Body));
        Assert.Equal(["Geteilt"], n.Labels);
    }

    [Fact]
    public async Task Teilen_legt_private_Notiz_fuer_die_Person_an()
    {
        await _app.Client(Anna).GetAsync("api/me"); // Anna ist bekannt
        var c = Integration();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("api/integration/share", new { userId = "fremd", text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("api/integration/share", new { userId = Anna, text = " " })).StatusCode);
        (await c.PostAsJsonAsync("api/integration/share", new { userId = Anna, subject = "Artikel", text = "https://example.com/x" })).EnsureSuccessStatusCode();

        var mine = await _app.Client(Anna).GetFromJsonAsync<List<NoteDto>>("api/notes");
        var n = Assert.Single(mine!, x => x.Title == "Artikel");
        Assert.Equal(("private", "https://example.com/x"), (n.Visibility, n.Body));
        Assert.DoesNotContain(await _app.Client(Ben).GetFromJsonAsync<List<NoteDto>>("api/notes") ?? [], x => x.Id == n.Id);
    }

    [Fact]
    public async Task Einstellungen_aus_HA_Familie_Freigaben_OpenTodo()
    {
        var admin = _app.Client(Anna, admin: true);
        var shared = await admin.CreateAsync(new { type = "list", title = "Filme", visibility = "family" });
        var privat = await admin.CreateAsync(new { type = "text", title = "Tagebuch" });
        var c = Integration();

        var s = JsonDocument.Parse(await c.GetStringAsync("api/integration/settings")).RootElement;
        var notes = s.GetProperty("exposed").GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(shared.Id, notes);
        Assert.DoesNotContain(privat.Id, notes); // private Notizen stehen in HA nicht zur Auswahl
        Assert.Equal(JsonValueKind.Null, s.GetProperty("family").GetProperty("configured").ValueKind);
        Assert.False(s.GetProperty("opentodo").GetProperty("hasToken").GetBoolean());

        // Freigaben: private Notiz wird ignoriert
        (await c.PutAsJsonAsync("api/integration/settings/exposed", new { noteIds = new[] { shared.Id, privat.Id } })).EnsureSuccessStatusCode();
        var ids = (await Lists(c)).GetProperty("lists").EnumerateArray().Select(l => l.GetProperty("id").GetInt64()).ToList();
        Assert.Equal([shared.Id], ids);

        // Familie festlegen
        (await c.PutAsJsonAsync("api/integration/settings/family", new { userIds = new[] { Anna, Ben } })).EnsureSuccessStatusCode();
        s = JsonDocument.Parse(await c.GetStringAsync("api/integration/settings")).RootElement;
        Assert.Equal([Anna, Ben], s.GetProperty("family").GetProperty("configured").EnumerateArray().Select(x => x.GetString()));

        // OpenTodo: ungültige Adresse → Fehlercode fürs HA-Formular; ohne Token nur speichern
        var bad = await c.PutAsJsonAsync("api/integration/settings/opentodo", new { url = "ftp://x", intervalHours = 2, enabled = true });
        Assert.Contains("invalid_url", await bad.Content.ReadAsStringAsync());
        (await c.PutAsJsonAsync("api/integration/settings/opentodo", new { url = "https://todo.example.com", intervalHours = 6, enabled = false })).EnsureSuccessStatusCode();
        s = JsonDocument.Parse(await c.GetStringAsync("api/integration/settings")).RootElement;
        Assert.Equal(6, s.GetProperty("opentodo").GetProperty("intervalHours").GetInt32());

        // App merkt, dass HA verbunden ist
        Assert.True(JsonDocument.Parse(await admin.GetStringAsync("api/me")).RootElement.GetProperty("haManaged").GetBoolean());
        // ohne Token kein Zugriff
        Assert.Equal(HttpStatusCode.Unauthorized, (await _app.Factory.CreateClient().GetAsync("api/integration/settings")).StatusCode);
    }

    [Fact]
    public async Task Weitere_Listen_nur_wenn_freigeschaltet()
    {
        var admin = _app.Client(Anna, admin: true);
        var dl = await admin.CreateAsync(new { type = "list", title = "Downloads" });
        var c = Integration();
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"api/integration/lists/{dl.Id}/items", new { text = "Dune" })).StatusCode);
        Assert.Empty((await Lists(c)).GetProperty("lists").EnumerateArray());

        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Ben).PutAsJsonAsync("api/ha-integration/lists", new { noteIds = new[] { dl.Id } })).StatusCode);
        (await admin.PutAsJsonAsync("api/ha-integration/lists", new { noteIds = new[] { dl.Id } })).EnsureSuccessStatusCode();
        (await c.PostAsJsonAsync($"api/integration/lists/{dl.Id}/items", new { text = "Dune" })).EnsureSuccessStatusCode();
        Assert.Equal("Downloads", (await Lists(c)).GetProperty("lists")[0].GetProperty("title").GetString());

        var settings = JsonDocument.Parse(await admin.GetStringAsync("api/ha-integration")).RootElement;
        Assert.True(settings.GetProperty("lists").EnumerateArray().Single(l => l.GetProperty("noteId").GetInt64() == dl.Id).GetProperty("exposed").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, settings.GetProperty("lastAccess").ValueKind);
    }
}
