using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HaNotes.Sync;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Sync HaNotes → OpenTodo gegen einen nachgebauten OpenTodo-Server.</summary>
public class SyncTests : IDisposable
{
    private readonly FakeOpenTodo _ot = new();
    private readonly TestApp _app;
    private readonly HttpClient _admin;

    public SyncTests()
    {
        _app = new TestApp(_ot);
        _admin = _app.Client(Anna, admin: true);
        // Automatik aus: der geplante Lauf soll den Tests nicht dazwischenfunken (Läufe von Hand gehen trotzdem)
        _admin.PutAsJsonAsync("api/sync/config", new { url = "https://todo.example.com", token = FakeOpenTodo.Token, intervalHours = 2, enabled = false, timeZone = "Europe/Berlin" })
              .GetAwaiter().GetResult().EnsureSuccessStatusCode();
    }

    public void Dispose() => _app.Dispose();

    private async Task Configure(long noteId, object settings) =>
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync($"api/sync/lists/{noteId}", settings)).StatusCode);

    private async Task<SyncRunDto> Run(long? noteId = null)
    {
        var r = await _admin.PostAsJsonAsync("api/sync/run", new { noteId });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<SyncRunDto>())!;
    }

    private async Task<NoteDto> Get(long id) => (await _admin.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!;

    private async Task<GroupSetDto> Medien()
    {
        var set = (await (await _admin.PostAsJsonAsync("api/groupsets", new { name = "Medien" })).Content.ReadFromJsonAsync<GroupSetDto>())!;
        foreach (var g in new[] { "Filme", "Serien" }) await _admin.PostAsJsonAsync($"api/groupsets/{set.Id}/groups", new { name = g });
        return (await _admin.GetFromJsonAsync<List<GroupSetDto>>("api/groupsets"))!.Single(s => s.Id == set.Id);
    }

    [Fact]
    public async Task Nur_Admins_und_Token_bleibt_auf_dem_Server()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Ben).GetAsync("api/sync")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _app.Client(Ben).PostAsJsonAsync("api/sync/run", new { })).StatusCode);
        var json = await _admin.GetStringAsync("api/sync");
        Assert.DoesNotContain(FakeOpenTodo.Token, json);
        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("hasToken").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync("api/sync/config", new { intervalHours = 48 })).StatusCode);

        var test = JsonDocument.Parse(await (await _admin.PostAsync("api/sync/test", null)).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("v1.24.0-fake", test.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Liste_mit_Gruppen_Unterpunkten_und_Faelligkeit_uebertragen_ohne_Dubletten()
    {
        _ot.Projects.Add(("p-dl", "Downloads")); // vorhandenes Projekt wird per Name gefunden
        var medien = await Medien();
        var serien = medien.Groups.Single(g => g.Name == "Serien").Id;
        var filme = medien.Groups.Single(g => g.Name == "Filme").Id;
        var note = await _admin.CreateAsync(new
        {
            type = "list", title = "Downloads", groupSetId = medien.Id,
            items = new object[]
            {
                new { text = "Dark", done = false, categoryId = serien },
                new { text = "Staffel 1", done = false, parentIndex = 0 },
                new { text = "Inception", done = false, categoryId = filme },
                new { text = "Schon gesehen", done = true, categoryId = filme },
            },
        });
        await Configure(note.Id, new { enabled = true, cleanup = false, dueDays = 1, dueTime = "18:00" });

        var run = await Run();
        Assert.True(run.Ok, string.Join("; ", run.Errors));
        Assert.Equal(3, _ot.Tasks.Count); // erledigter Eintrag wird nicht übertragen
        Assert.All(_ot.Tasks, t => Assert.Equal("p-dl", t.ProjectId));
        var dark = _ot.Tasks.Single(t => t.Title == "Dark");
        Assert.Equal(dark.Id, _ot.Tasks.Single(t => t.Title == "Staffel 1").ParentId);
        Assert.Equal(["Filme", "Serien"], _ot.Sections.OrderBy(s => s.Position).Select(s => s.Name)); // alle Gruppen als Abschnitte, Reihenfolge aus HaNotes
        Assert.Equal(_ot.Sections.Single(s => s.Name == "Serien").Id, dark.SectionId);
        Assert.Equal(("18:00", "Europe/Berlin"), (dark.DueTime, dark.Tz));
        Assert.Equal(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"))).AddDays(1).ToString("yyyy-MM-dd"), dark.DueDate);
        Assert.Equal(3, _ot.Reminders.Count);

        // Zweiter Lauf: nichts doppelt
        run = await Run();
        Assert.True(run.Ok);
        Assert.Equal(3, _ot.Tasks.Count);
        Assert.StartsWith("0 übertragen", run.Summary);
        Assert.Equal(4, (await Get(note.Id)).Items.Count); // ohne Aufräumen bleibt alles in HaNotes
    }

    [Fact]
    public async Task Erledigt_in_beide_Richtungen()
    {
        var note = await _admin.CreateAsync(new { type = "list", title = "Erledigungen", items = new[] { new { text = "A", done = false }, new { text = "B", done = false } } });
        await Configure(note.Id, new { enabled = true, cleanup = false });
        await Run();
        Assert.Equal(["Erledigungen"], _ot.Projects.Select(p => p.Name)); // Projekt mit dem Listentitel angelegt

        // In OpenTodo abgehakt → in HaNotes abgehakt
        _ot.Tasks.Single(t => t.Title == "A").Completed = true;
        // In HaNotes abgehakt → in OpenTodo erledigt
        var b = (await Get(note.Id)).Items.Single(i => i.Text == "B");
        await _admin.PatchAsJsonAsync($"api/notes/{note.Id}/items/{b.Id}", new { done = true });

        var run = await Run();
        Assert.True(run.Ok, string.Join("; ", run.Errors));
        var n = await Get(note.Id);
        Assert.True(n.Items.Single(i => i.Text == "A").Done);
        Assert.True(_ot.Tasks.Single(t => t.Title == "B").Completed);

        // Wieder geöffnet in HaNotes → in OpenTodo wieder offen
        await _admin.PatchAsJsonAsync($"api/notes/{note.Id}/items/{b.Id}", new { done = false });
        await Run();
        Assert.False(_ot.Tasks.Single(t => t.Title == "B").Completed);

        // In OpenTodo gelöscht → in HaNotes erledigt, keine neue Aufgabe
        _ot.Tasks.Single(t => t.Title == "B").Deleted = true;
        await Run();
        Assert.True((await Get(note.Id)).Items.Single(i => i.Text == "B").Done);
        Assert.Equal(2, _ot.Tasks.Count);
    }

    [Fact]
    public async Task Aufraeumen_entfernt_nur_Uebertragenes()
    {
        var note = await _admin.CreateAsync(new { type = "list", title = "Weg damit", items = new object[]
        {
            new { text = "Oben", done = false }, new { text = "Unter", done = false, parentIndex = 0 }, new { text = "Erledigt", done = true },
        } });
        await Configure(note.Id, new { enabled = true, cleanup = true });
        var run = await Run();
        Assert.True(run.Ok);
        Assert.Equal(2, _ot.Tasks.Count);
        Assert.Equal(["Erledigt"], (await Get(note.Id)).Items.Select(i => i.Text)); // nicht übertragen → bleibt
    }

    [Fact]
    public async Task Fehler_beim_Anlegen_raeumt_nichts_auf_und_wird_protokolliert()
    {
        var note = await _admin.CreateAsync(new { type = "list", title = "Wichtig", items = new[] { new { text = "Nicht verlieren", done = false } } });
        await Configure(note.Id, new { enabled = true, cleanup = true });
        _ot.FailTaskCreate = true;
        var run = await Run();
        Assert.False(run.Ok);
        Assert.Contains(run.Errors, e => e.StartsWith("Wichtig:"));
        Assert.Single((await Get(note.Id)).Items);

        // Danach klappt es; im Protokoll stehen beide Läufe
        _ot.FailTaskCreate = false;
        Assert.True((await Run()).Ok);
        Assert.Empty((await Get(note.Id)).Items);
        var runs = JsonDocument.Parse(await _admin.GetStringAsync("api/sync")).RootElement.GetProperty("runs");
        Assert.Equal(2, runs.GetArrayLength());
    }

    [Fact]
    public async Task Einkaufsliste_mit_Mengen_und_Abschnitten_aus_vorhandenem_Projekt()
    {
        _ot.Projects.Add(("p-ek", "Einkauf"));
        _ot.Sections.Add(new("s-milch", "Milchprodukte und Eier", "p-ek"));
        _ot.Sections.Add(new("s-back", "Bäckerei", "p-ek"));
        var shop = await _admin.CreateAsync(new { type = "shopping", title = "Einkaufsliste", items = new[] { new { text = "4x Butter", done = false }, new { text = "Brot", done = false } } });
        await Configure(shop.Id, new { enabled = true, cleanup = false, projectId = "p-ek" });
        Assert.True((await Run()).Ok);
        Assert.Equal("s-milch", _ot.Tasks.Single(t => t.Title == "4× Butter").SectionId); // Kühlregal ↔ Milchprodukte und Eier
        Assert.Equal("s-back", _ot.Tasks.Single(t => t.Title == "Brot").SectionId);
        // Abschnitte kommen aus HaNotes: vorhandene passende werden übernommen und umbenannt, die übrigen Ladenbereiche neu angelegt
        Assert.Equal("Kühlregal", _ot.Sections.Single(s => s.Id == "s-milch").Name);
        Assert.Equal("Brot & Backwaren", _ot.Sections.Single(s => s.Id == "s-back").Name);
        Assert.Equal(Shopping.DefaultCategories.Select(c => c.Name), _ot.Sections.OrderBy(s => s.Position).Select(s => s.Name));

        // Menge geändert → Titel in OpenTodo nachgezogen
        var butter = (await Get(shop.Id)).Items.Single(i => i.Text == "Butter");
        await _admin.PatchAsJsonAsync($"api/notes/{shop.Id}/items/{butter.Id}", new { qtyDelta = 2 });
        await Run();
        Assert.Equal("6× Butter", _ot.Tasks.Single(t => t.SectionId == "s-milch").Title);
    }

    [Fact]
    public async Task Gruppen_umbenennen_und_sortieren_zieht_Abschnitte_nach()
    {
        var medien = await Medien();
        var note = await _admin.CreateAsync(new { type = "list", title = "Medien-Liste", groupSetId = medien.Id });
        await Configure(note.Id, new { enabled = true, cleanup = false });
        Assert.True((await Run()).Ok);
        Assert.Equal(["Filme", "Serien"], _ot.Sections.OrderBy(s => s.Position).Select(s => s.Name)); // auch ohne Einträge

        var filme = medien.Groups.Single(g => g.Name == "Filme").Id;
        var serien = medien.Groups.Single(g => g.Name == "Serien").Id;
        await _admin.PatchAsJsonAsync($"api/groups/{filme}", new { name = "Kino" });
        await _admin.PutAsJsonAsync($"api/groupsets/{medien.Id}/order", new { ids = new[] { serien, filme } });
        await _admin.PostAsJsonAsync($"api/groupsets/{medien.Id}/groups", new { name = "Bücher" });

        var run = await Run();
        Assert.True(run.Ok, string.Join("; ", run.Errors));
        Assert.Equal(["Serien", "Kino", "Bücher"], _ot.Sections.OrderBy(s => s.Position).Select(s => s.Name));
        Assert.Equal(3, _ot.Sections.Count); // umbenannt statt neu angelegt
    }

    [Fact]
    public async Task Abschnitts_Vorschlag()
    {
        var sections = new[] { new OtSection("1", "Obst und Gemüse", "p"), new OtSection("2", "Körperpflege", "p"), new OtSection("3", "Serien", "p") };
        Assert.Equal("1", SyncService.Suggest("Obst & Gemüse", sections)?.Id);
        Assert.Equal("2", SyncService.Suggest("Drogerie", sections)?.Id);
        Assert.Equal("3", SyncService.Suggest("serien", sections)?.Id);
        Assert.Null(SyncService.Suggest("Getränke", sections));
    }

    [Fact]
    public async Task Ohne_Verbindungsdaten_klarer_Fehler()
    {
        await _admin.PutAsJsonAsync("api/sync/config", new { token = "" });
        var run = await Run();
        Assert.False(run.Ok);
        Assert.Contains(run.Errors, e => e.Contains("API-Token fehlt"));
    }
}
