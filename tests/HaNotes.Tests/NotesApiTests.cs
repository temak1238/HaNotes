using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

public class NotesApiTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Private_Notiz_sieht_nur_der_Besitzer()
    {
        var anna = _app.Client(Anna);
        var note = await anna.CreateAsync(new { title = "Geheim", body = "nur ich" });

        Assert.Single(await anna.NotesAsync());
        Assert.Empty(await _app.Client(Ben).NotesAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client(Ben).GetAsync($"api/notes/{note.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client(Ben).PatchAsJsonAsync($"api/notes/{note.Id}", new { title = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client(Ben).DeleteAsync($"api/notes/{note.Id}")).StatusCode);
    }

    [Fact]
    public async Task Familie_sieht_Familiennotiz_technisches_Konto_nach_Festlegung_nicht()
    {
        var note = await _app.Client(Anna).CreateAsync(new { title = "Einkauf", type = "list", visibility = "family", items = new[] { new { text = "Milch", done = false } } });

        // Familie nicht festgelegt → alle bekannten Benutzer sind Familie
        Assert.Single(await _app.Client(Wandtablet).NotesAsync());

        var r = await _app.Client(Ben, admin: true).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Anna, Ben, Clara } });
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        Assert.Empty(await _app.Client(Wandtablet).NotesAsync());
        var bens = Assert.Single(await _app.Client(Ben).NotesAsync());
        Assert.Equal("Milch", Assert.Single(bens.Items).Text);
        Assert.False(bens.CanManage);

        var users = await _app.Client(Clara).GetFromJsonAsync<List<JsonElement>>("api/users");
        Assert.Equal(3, users!.Count);
        Assert.DoesNotContain(users, u => u.GetProperty("id").GetString() == Wandtablet);
    }

    [Fact]
    public async Task Einstellungen_nur_fuer_Admins()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Clara).GetAsync("api/settings/family")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Clara).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Clara } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _app.Client(Anna, admin: true).GetAsync("api/settings/family")).StatusCode);
    }

    [Fact]
    public async Task Gezielte_Freigabe_Empfaenger_darf_bearbeiten_aber_nicht_loeschen_oder_freigeben()
    {
        var anna = _app.Client(Anna);
        var note = await anna.CreateAsync(new { title = "Für Ben", type = "list", visibility = "users", shareUserIds = new[] { Ben } });

        Assert.Empty(await _app.Client(Clara).NotesAsync());
        var ben = _app.Client(Ben);
        Assert.Single(await ben.NotesAsync());

        // Bearbeiten erlaubt
        var add = await ben.PostAsJsonAsync($"api/notes/{note.Id}/items", new { text = "Brot" });
        add.EnsureSuccessStatusCode();
        var item = (await add.Content.ReadFromJsonAsync<ItemDto>())!;
        (await ben.PatchAsJsonAsync($"api/notes/{note.Id}/items/{item.Id}", new { done = true })).EnsureSuccessStatusCode();
        var seen = (await anna.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.True(Assert.Single(seen.Items).Done);

        // Freigabe ändern verboten
        Assert.Equal(HttpStatusCode.Forbidden, (await ben.PutAsJsonAsync($"api/notes/{note.Id}/sharing", new { visibility = "family" })).StatusCode);

        // „Löschen“ durch Empfängerin entfernt nur ihre Freigabe
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync($"api/notes/{note.Id}")).StatusCode);
        Assert.Empty(await ben.NotesAsync());
        Assert.Single(await anna.NotesAsync());
    }

    [Fact]
    public async Task Familiennotiz_kann_nur_der_Besitzer_loeschen()
    {
        var note = await _app.Client(Anna).CreateAsync(new { title = "Familie", visibility = "family" });
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Ben).DeleteAsync($"api/notes/{note.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _app.Client(Anna).DeleteAsync($"api/notes/{note.Id}")).StatusCode);
        Assert.Empty(await _app.Client(Ben).NotesAsync());
    }

    [Fact]
    public async Task Freigabe_nur_an_Familienmitglieder()
    {
        await _app.Client(Anna, admin: true).PutAsJsonAsync("api/settings/family", new { userIds = new[] { Anna, Ben } });
        var note = await _app.Client(Anna).CreateAsync(new { title = "x", visibility = "users", shareUserIds = new[] { Ben, Wandtablet, "gibt-es-nicht" } });
        Assert.Equal([Ben], note.ShareUserIds);
    }

    [Fact]
    public async Task Anheften_Archiv_und_Labels_sind_je_Benutzer()
    {
        var note = await _app.Client(Anna).CreateAsync(new { title = "Familie", visibility = "family" });
        (await _app.Client(Ben).PatchAsJsonAsync($"api/notes/{note.Id}", new { pinned = true, archived = true, labels = new[] { "Haus", " haus ", "" } })).EnsureSuccessStatusCode();

        var bens = Assert.Single(await _app.Client(Ben).NotesAsync());
        Assert.True(bens.Pinned);
        Assert.True(bens.Archived);
        Assert.Equal(["Haus"], bens.Labels);

        var annas = Assert.Single(await _app.Client(Anna).NotesAsync());
        Assert.False(annas.Pinned);
        Assert.False(annas.Archived);
        Assert.Empty(annas.Labels);
    }

    [Fact]
    public async Task Typwechsel_Text_zu_Liste_und_zurueck()
    {
        var anna = _app.Client(Anna);
        var note = await anna.CreateAsync(new { title = "Einkauf", body = "Milch\n\n Brot \nEier" });

        var list = (await (await anna.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "list" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal("list", list.Type);
        Assert.Equal(["Milch", "Brot", "Eier"], list.Items.Select(i => i.Text));
        Assert.Equal("", list.Body);

        var text = (await (await anna.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "text" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal("Milch\nBrot\nEier", text.Body);
        Assert.Empty(text.Items);
    }

    [Fact]
    public async Task Eintraege_einfuegen_sortieren_und_erledigte_entfernen()
    {
        var anna = _app.Client(Anna);
        var note = await anna.CreateAsync(new { type = "list", items = new[] { new { text = "A", done = false }, new { text = "C", done = true } } });
        var a = note.Items[0];
        var b = (await (await anna.PostAsJsonAsync($"api/notes/{note.Id}/items", new { text = "B", afterId = a.Id })).Content.ReadFromJsonAsync<ItemDto>())!;

        var n = (await anna.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Equal(["A", "B", "C"], n.Items.Select(i => i.Text));

        (await anna.PutAsJsonAsync($"api/notes/{note.Id}/items/order", new { itemIds = new[] { b.Id, a.Id, note.Items[1].Id } })).EnsureSuccessStatusCode();
        n = (await anna.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Equal(["B", "A", "C"], n.Items.Select(i => i.Text));

        n = (await (await anna.DeleteAsync($"api/notes/{note.Id}/items/done")).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal(["B", "A"], n.Items.Select(i => i.Text));
    }

    [Fact]
    public async Task Ungueltige_Eingaben_werden_abgelehnt()
    {
        var anna = _app.Client(Anna);
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.PostAsJsonAsync("api/notes", new { color = "neon" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.PostAsJsonAsync("api/notes", new { visibility = "public" })).StatusCode);
        var note = await anna.CreateAsync(new { title = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "kanban" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.PostAsJsonAsync($"api/notes/{note.Id}/items", new { text = "  " })).StatusCode);
    }

    [Fact]
    public async Task Live_Abgleich_meldet_Aenderung_an_andere_Clients()
    {
        var ws = _app.Factory.Server.CreateWebSocketClient();
        ws.ConfigureRequest = r => r.Headers["X-Remote-User-Id"] = Ben;
        using var socket = await ws.ConnectAsync(new Uri(_app.Factory.Server.BaseAddress, "api/ws?client=ben-1"), CancellationToken.None);
        // Warten, bis der Server die Verbindung angemeldet hat (sonst geht die Meldung auf langsamen Rechnern ins Leere)
        var hub = (LiveHub)_app.Factory.Services.GetService(typeof(LiveHub))!;
        for (var i = 0; i < 100 && hub.Count == 0; i++) await Task.Delay(50);
        Assert.Equal(1, hub.Count);

        // Private Notiz: Ben darf davon nichts mitbekommen – die erste Meldung muss die Familiennotiz sein.
        await _app.Client(Anna, clientId: "anna-1").CreateAsync(new { title = "Privat" });
        var note = await _app.Client(Anna, clientId: "anna-1").CreateAsync(new { title = "Neu", visibility = "family" });

        var buf = new byte[1024];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var r = await socket.ReceiveAsync(buf, cts.Token);
        var msg = JsonDocument.Parse(Encoding.UTF8.GetString(buf, 0, r.Count)).RootElement;
        Assert.Equal("note", msg.GetProperty("kind").GetString());
        Assert.Equal(note.Id, msg.GetProperty("id").GetInt64());
        Assert.Equal("anna-1", msg.GetProperty("origin").GetString());
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
    }
}
