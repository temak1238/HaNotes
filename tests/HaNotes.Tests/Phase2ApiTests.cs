using System.Net;
using System.Net.Http.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

public class ShoppingKeyTests
{
    [Theory]
    [InlineData("Milch", "milch")]
    [InlineData("2x Milch", "milch")]
    [InlineData("500 g  Hackfleisch", "hackfleisch")]
    [InlineData("3 Flaschen Wasser", "wasser")]
    [InlineData("1,5 l Cola", "cola")]
    [InlineData("12", "12")]
    [InlineData("400 Gramm Mehl", "mehl")]
    [InlineData("2 EL Öl", "öl")]
    [InlineData("1 Prise Salz", "salz")]
    [InlineData("3 Zehen Knoblauch", "knoblauch")]
    [InlineData("½ TL Zimt", "zimt")]
    [InlineData("1 1/2 Zwiebeln", "zwiebeln")]
    [InlineData("10–15 g Hefe", "hefe")]
    [InlineData("Elche", "elche")]
    public void Key_ohne_Mengenangabe(string text, string key) => Assert.Equal(key, Shopping.Key(text));

    [Theory]
    [InlineData("milch", "Kühlregal")]
    [InlineData("vollmilch", "Kühlregal")]
    [InlineData("bio bananen", "Obst & Gemüse")]
    [InlineData("kirschtomaten", "Obst & Gemüse")]
    [InlineData("reis", "Vorrat")]
    [InlineData("eis", "Tiefkühl")]
    [InlineData("weißwein", "Getränke")]
    [InlineData("klopapier", "Drogerie")]
    [InlineData("schraubenzieher", null)]
    public void Kategorie_aus_Startwoerterbuch(string key, string? category) => Assert.Equal(category, Shopping.Guess(key));
}

public class AmountTests
{
    [Theory]
    [InlineData("4x Butter", 4, "", "Butter")]
    [InlineData("4 Butter", 4, "", "Butter")]
    [InlineData("4 x Butter", 4, "", "Butter")]
    [InlineData("3 Stück Gurken", 3, "", "Gurken")]
    [InlineData("Butter x4", 4, "", "Butter")]
    [InlineData("Gurken 3x", 3, "", "Gurken")]
    [InlineData("3 Stück Ei", 3, "", "Eier")]
    [InlineData("8 Tassen", 8, "", "Tassen")]
    [InlineData("3 Elstar", 3, "", "Elstar")]
    [InlineData("2 Grammatikhefte", 2, "", "Grammatikhefte")]
    [InlineData("500 g Hack", 1, "500 g", "Hack")]
    [InlineData("Hack 500g", 1, "500 g", "Hack")]
    [InlineData("1,5 l Cola", 1, "1,5 l", "Cola")]
    [InlineData("1.5 l Cola", 1, "1,5 l", "Cola")]
    [InlineData("400 Gramm Mehl", 1, "400 g", "Mehl")]
    [InlineData("750 Milliliter Milch", 1, "750 ml", "Milch")]
    [InlineData("20 cl Sahne", 1, "200 ml", "Sahne")]
    [InlineData("10–15 g Hefe", 1, "15 g", "Hefe")]
    [InlineData("1 1/2 kg Kartoffeln", 1, "1,5 kg", "Kartoffeln")]
    [InlineData("Mehl Type 405 1 kg", 1, "1 kg", "Mehl Type 405")]
    [InlineData("2 Dosen Tomaten", 1, "2 Dosen", "Tomaten")]
    [InlineData("2x Dose Tomaten", 1, "2 Dosen", "Tomaten")]
    [InlineData("1 Packungen Nudeln", 1, "1 Packung", "Nudeln")]
    [InlineData("3 Pck. Nudeln", 1, "3 Packungen", "Nudeln")]
    [InlineData("½ Bund Petersilie", 1, "0,5 Bund", "Petersilie")]
    [InlineData("6x 1,5 l Wasser", 1, "6 × 1,5 l", "Wasser")]
    [InlineData("2 Cola 1,5 l", 1, "2 × 1,5 l", "Cola")]
    [InlineData("1x 500 g Hack", 1, "500 g", "Hack")]
    [InlineData("Mehl (400 g + 1 Packung)", 1, "400 g + 1 Packung", "Mehl")]
    [InlineData("Mehl (400 g + 3)", 3, "400 g", "Mehl")]
    public void Eingabe_mit_Menge(string input, int qty, string amount, string text) =>
        Assert.Equal(new ParsedItem(qty, amount, text, true), Amounts.Parse(input));

    [Theory]
    [InlineData("Mehl", "Mehl")]
    [InlineData("7up", "7up")]
    [InlineData("0 Butter", "0 Butter")]
    [InlineData("500 g", "500 g")]
    [InlineData("1 1/2 Zwiebeln", "1 1/2 Zwiebeln")]
    [InlineData("Milch 3,5 %", "Milch 3,5 %")]
    [InlineData("Windeln (4)", "Windeln (4)")]
    [InlineData("Sand (Hamtaro)", "Sand (Hamtaro)")]
    [InlineData("Käse, Gouda", "Käse, Gouda")]
    // Küchenmaße: nur der Artikel zählt
    [InlineData("1 Prise Salz", "Salz")]
    [InlineData("2 EL Öl", "Öl")]
    [InlineData("1 ½ TL Zimt", "Zimt")]
    [InlineData("3 Zehen Knoblauch", "Knoblauch")]
    public void Eingabe_ohne_Menge(string input, string text) =>
        Assert.Equal(new ParsedItem(1, "", text, false), Amounts.Parse(input));

    [Theory]
    [InlineData("400 g Mehl", "200 g Mehl", "600 g")]
    [InlineData("400 g Mehl", "800 g Mehl", "1,2 kg")]
    [InlineData("1 kg Mehl", "250 g Mehl", "1,25 kg")]
    [InlineData("750 ml Milch", "1 l Milch", "1,75 l")]
    [InlineData("400 g Mehl", "1 Packung Mehl", "400 g + 1 Packung")]
    [InlineData("1 Dose Mais", "2 Dosen Mais", "3 Dosen")]
    [InlineData("400 g Mehl", "3 Mehl", "400 g + 3")]
    [InlineData("Mehl", "400 g Mehl", "400 g")]
    [InlineData("2 Milch", "3 Milch", "5")]
    [InlineData("Milch", "1x Milch", "2")]
    [InlineData("6x 1,5 l Wasser", "2x 1,5 l Wasser", "8 × 1,5 l")]
    public void Mengen_addieren(string first, string second, string label)
    {
        var a = Amounts.Parse(first);
        var (qty, amount) = Amounts.Sum(a.Qty, a.Amount, Amounts.Parse(second));
        Assert.Equal(label, Amounts.Label(qty, amount));
    }

    [Theory]
    [InlineData(1, "", "Milch", "Milch")]
    [InlineData(3, "", "Milch", "3× Milch")]
    [InlineData(1, "400 g", "Mehl", "400 g Mehl")]
    [InlineData(1, "2 Dosen", "Tomaten", "2 Dosen Tomaten")]
    [InlineData(1, "6 × 1,5 l", "Wasser", "6 × 1,5 l Wasser")]
    [InlineData(1, "400 g + 1 Packung", "Mehl", "Mehl (400 g + 1 Packung)")]
    [InlineData(3, "400 g", "Mehl", "Mehl (400 g + 3)")]
    [InlineData(1, "2 Eimer", "Farbe", "Farbe (2 Eimer)")]
    public void Ein_Text_fuer_HA_und_zurueck(int qty, string amount, string text, string expected)
    {
        Assert.Equal(expected, Amounts.Compose(qty, amount, text));
        Assert.Equal((qty, amount, text), (Amounts.Parse(expected).Qty, Amounts.Parse(expected).Amount, Amounts.Parse(expected).Text));
    }

    [Theory]
    [InlineData("", 1, "")]
    [InlineData("3", 3, "")]
    [InlineData("400g", 1, "400 g")]
    [InlineData("400 g + 200 g", 1, "600 g")]
    [InlineData("2 eimer", 1, "2 eimer")]
    [InlineData("6 x 1,5 l", 1, "6 × 1,5 l")]
    public void Mengenfeld(string input, int qty, string amount) => Assert.Equal((qty, amount), Amounts.Read(input));

    [Theory]
    [InlineData("viel")]
    [InlineData("0")]
    [InlineData("400 g oder mehr")]
    public void Mengenfeld_unverstaendlich(string input) => Assert.Null(Amounts.Read(input));

    [Theory]
    [InlineData("Mehl", "400 g, wer mag, kann Vollkornmehl verwenden", "400 g Mehl")]
    [InlineData("Eier", "3 Stück, Größe L", "3× Eier")]
    [InlineData("Milch", "1,5 l", "1,5 l Milch")]
    [InlineData("Salz", "1 Prise", "Salz")]
    [InlineData("Zwiebeln", "1,5", "2× Zwiebeln")]
    [InlineData("Zimt", "½ TL, gemahlen", "Zimt")]
    [InlineData("Tofu", "200 g, 1 Packung, geräuchert", "Tofu (200 g + 1 Packung)")]
    [InlineData("Käse", "gerieben, zum Bestreuen", "Käse, gerieben, zum Bestreuen")]
    [InlineData("Bohnen", "2 Stunden vorher einweichen", "Bohnen, 2 Stunden vorher einweichen")]
    [InlineData("Brot", "", "Brot")]
    [InlineData("Brot", null, "Brot")]
    public void Beschreibung_aus_Rezept_Apps(string text, string? description, string expected) =>
        Assert.Equal(expected, Amounts.WithDescription(text, description));
}

public class Phase2ApiTests : IDisposable
{
    [Fact]
    public async Task Rezeptzutat_mit_Hinweis_landet_im_richtigen_Bereich()
    {
        var c = _app.Client(Anna);
        var id = (await c.CreateAsync(new { type = "shopping", title = "Einkauf" })).Id;
        var mehl = await Add(c, id, "400 Gramm Mehl, zum Backen der Kartoffeln");
        var nur = await Add(c, id, "Reis");
        Assert.Equal(("Mehl, zum Backen der Kartoffeln", "400 g"), (mehl.Text, mehl.Amount));
        Assert.NotNull(mehl.CategoryId);
        Assert.Equal(nur.CategoryId, mehl.CategoryId); // Vorrat, nicht Obst & Gemüse
    }

    [Fact]
    public async Task Mengenfeld_addieren_aendern_und_umwandeln()
    {
        var c = _app.Client(Anna);
        var id = (await c.CreateAsync(new { type = "shopping", title = "Einkauf", items = new[] { new { text = "400 g Mehl", done = false } } })).Id;
        async Task<ItemDto> Mehl() => Assert.Single((await c.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!.Items, i => i.Text == "Mehl");

        var more = await Add(c, id, "200 g Mehl");
        Assert.Equal(("increased", "600 g"), (more.Result, more.Amount));
        Assert.Equal("exists", (await Add(c, id, "1 EL Mehl")).Result);
        Assert.Equal("600 g", (await Mehl()).AmountLabel);

        async Task<HttpStatusCode> Patch(object body) => (await c.PatchAsJsonAsync($"api/notes/{id}/items/{more.Id}", body)).StatusCode;
        Assert.Equal(HttpStatusCode.NoContent, await Patch(new { amount = "2 kg" }));
        Assert.Equal("2 kg", (await Mehl()).AmountLabel);
        Assert.Equal(HttpStatusCode.BadRequest, await Patch(new { amount = "ganz viel" }));
        Assert.Equal(HttpStatusCode.NoContent, await Patch(new { done = false })); // Menge bleibt
        Assert.Equal("2 kg", (await Mehl()).AmountLabel);
        Assert.Equal(HttpStatusCode.NoContent, await Patch(new { amount = "3" }));
        Assert.Equal((3, ""), ((await Mehl()).Qty, (await Mehl()).Amount));
        Assert.Equal(HttpStatusCode.NoContent, await Patch(new { amount = "" }));
        Assert.Equal("", (await Mehl()).AmountLabel);

        Assert.Equal(HttpStatusCode.NoContent, await Patch(new { amount = "500 g" }));
        (await c.PatchAsJsonAsync($"api/notes/{id}", new { type = "list" })).EnsureSuccessStatusCode();
        Assert.Equal("500 g Mehl", Assert.Single((await c.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!.Items).Text);
        (await c.PatchAsJsonAsync($"api/notes/{id}", new { type = "shopping" })).EnsureSuccessStatusCode();
        Assert.Equal("500 g", (await Mehl()).Amount);
    }

    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private async Task<ItemDto> Add(HttpClient c, long id, string text)
    {
        var r = await c.PostAsJsonAsync($"api/notes/{id}/items", new { text });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<ItemDto>())!;
    }

    [Fact]
    public async Task Einkaufsliste_kategorisiert_und_verhindert_Duplikate()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "shopping", title = "Einkauf", items = new[] { new { text = "Milch", done = false } } });
        Assert.Equal("Kühlregal", await Cat(Assert.Single(note.Items).CategoryId));

        var bananen = await Add(c, note.Id, "Bananen");
        Assert.Equal(("added", "Obst & Gemüse"), (bananen.Result, await Cat(bananen.CategoryId)));

        var dup = await Add(c, note.Id, "milch");
        Assert.Equal("exists", dup.Result);
        Assert.Equal(2, (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!.Items.Count);

        // Abgehakt und wieder eingetragen → derselbe Eintrag ist wieder offen
        (await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{bananen.Id}", new { done = true })).EnsureSuccessStatusCode();
        var again = await Add(c, note.Id, "3 Bananen");
        Assert.Equal(("revived", bananen.Id), (again.Result, again.Id));
        var n = (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Equal(2, n.Items.Count);
        Assert.Contains(n.Items, i => i.Text == "Bananen" && i.Qty == 3 && !i.Done);
    }

    [Fact]
    public async Task Mengen_auf_der_Einkaufsliste()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "shopping", items = new[] { new { text = "3x Gurken", done = false } } });
        Assert.Equal((3, "Gurken"), (note.Items[0].Qty, note.Items[0].Text));

        var butter = await Add(c, note.Id, "4x Butter");
        Assert.Equal(("added", 4, "Butter", "Kühlregal"), (butter.Result, butter.Qty, butter.Text, await Cat(butter.CategoryId)));

        // Mit Menge erneut eingetragen → Menge erhöht; ohne Menge → nur „steht schon drauf“
        var more = await Add(c, note.Id, "2 Butter");
        Assert.Equal(("increased", 6, butter.Id), (more.Result, more.Qty, more.Id));
        Assert.Equal(("exists", 6), ((await Add(c, note.Id, "butter")).Result, 6));

        // Menge per +/− (atomar, 1 … 999), auch gleichzeitig von zwei Personen
        var ben = _app.Client(Ben);
        await c.PutAsJsonAsync($"api/notes/{note.Id}/sharing", new { visibility = "family" });
        await Task.WhenAll(Enumerable.Range(0, 5).SelectMany(_ => new[]
        {
            c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { qtyDelta = 1 }),
            ben.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { qtyDelta = 1 }),
        }));
        Item(await Get(c, note.Id), "Butter", 16);
        await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { qtyDelta = -100 });
        Item(await Get(c, note.Id), "Butter", 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { qtyDelta = 500 })).StatusCode);

        // „5x Butter“ ins Textfeld → Menge 5
        await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { text = "5x Butter" });
        Item(await Get(c, note.Id), "Butter", 5);

        // Abgehakt und neu eingetragen → wieder offen mit neuer Menge
        await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{butter.Id}", new { done = true });
        var revived = await Add(c, note.Id, "2x Butter");
        Assert.Equal(("revived", 2), (revived.Result, revived.Qty));

        // Umwandeln in normale Liste schreibt die Menge in den Text, zurück wird sie wieder gelöst
        var list = (await (await c.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "list" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Contains(list.Items, i => i.Text == "2× Butter" && i.Qty == 1);
        var shop = (await (await c.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "shopping" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Item(shop, "Butter", 2);
        Item(shop, "Gurken", 3);
    }

    private async Task<Dictionary<long, string>> Cats() => (await _app.Client(Anna).GetFromJsonAsync<List<CategoryDto>>("api/categories"))!.ToDictionary(x => x.Id, x => x.Name);
    private async Task<string?> Cat(long? id) => id is null ? null : (await Cats())[id.Value];
    private async Task<long> CatId(string name) => (await Cats()).Single(kv => kv.Value == name).Key;

    private static async Task<NoteDto> Get(HttpClient c, long id) => (await c.GetFromJsonAsync<NoteDto>($"api/notes/{id}"))!;
    private static void Item(NoteDto n, string text, int qty) => Assert.Equal(qty, Assert.Single(n.Items, i => i.Text == text).Qty);

    [Fact]
    public async Task Kategorie_wird_gelernt_und_gilt_fuer_alle_Einkaufslisten()
    {
        var c = _app.Client(Anna);
        var a = await c.CreateAsync(new { type = "shopping", title = "A" });
        var item = await Add(c, a.Id, "Hundefutter");
        Assert.Null(item.CategoryId);
        (await c.PatchAsJsonAsync($"api/notes/{a.Id}/items/{item.Id}", new { categoryId = await CatId("Haushalt") })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/notes/{a.Id}/items/{item.Id}", new { categoryId = 99999 })).StatusCode);

        var b = await _app.Client(Ben).CreateAsync(new { type = "shopping", title = "B" });
        Assert.Equal("Haushalt", await Cat((await Add(_app.Client(Ben), b.Id, "1 Hundefutter")).CategoryId));

        // Kategorie entfernen
        (await c.PatchAsJsonAsync($"api/notes/{a.Id}/items/{item.Id}", new { categoryId = 0 })).EnsureSuccessStatusCode();
        Assert.Null(Assert.Single((await c.GetFromJsonAsync<NoteDto>($"api/notes/{a.Id}"))!.Items).CategoryId);
    }

    [Fact]
    public async Task Vorschlaege_aus_frueheren_Eintraegen_ohne_offene()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "shopping" });
        foreach (var t in new[] { "Milch", "Mehl", "Brot" }) await Add(c, note.Id, t);
        await c.DeleteAsync($"api/notes/{note.Id}/items/done"); // nichts erledigt → nichts gelöscht
        var n = (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        foreach (var i in n.Items.Where(i => i.Text != "Brot"))
            await c.PatchAsJsonAsync($"api/notes/{note.Id}/items/{i.Id}", new { done = true });
        await c.DeleteAsync($"api/notes/{note.Id}/items/done");

        var all = (await c.GetFromJsonAsync<List<Suggestion>>($"api/notes/{note.Id}/suggestions"))!;
        Assert.Equal(["Mehl", "Milch"], all.Select(s => s.Text).Order());
        // Vergessen: weg aus den Vorschlägen dieser Liste, der Rest bleibt
        var forgetId = (await (await c.PostAsJsonAsync("api/notes", new { type = "shopping", title = "Vergessen" })).Content.ReadFromJsonAsync<NoteDto>())!.Id;
        foreach (var t in new[] { "Kösse & Co", "Käse" })
        {
            var it = (await (await c.PostAsJsonAsync($"api/notes/{forgetId}/items", new { text = t })).Content.ReadFromJsonAsync<ItemDto>())!;
            (await c.DeleteAsync($"api/notes/{forgetId}/items/{it.Id}")).EnsureSuccessStatusCode();
        }
        (await c.DeleteAsync($"api/notes/{forgetId}/suggestions?text={Uri.EscapeDataString("Kösse & Co")}")).EnsureSuccessStatusCode();
        Assert.Equal(["Käse"], (await c.GetFromJsonAsync<List<Suggestion>>($"api/notes/{forgetId}/suggestions"))!.Select(s => s.Text));

        var m = (await c.GetFromJsonAsync<List<Suggestion>>($"api/notes/{note.Id}/suggestions?q=mi"))!;
        Assert.Equal("Milch", Assert.Single(m).Text);
        Assert.Equal("Kühlregal", await Cat(m[0].CategoryId));
    }

    [Fact]
    public async Task Text_wird_zur_Einkaufsliste_mit_Kategorien()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { title = "x", body = "Äpfel\nKlopapier\nSchraube" });
        var r = (await (await c.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "shopping" })).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal("shopping", r.Type);
        Assert.Equal("Obst & Gemüse|Drogerie|", string.Join('|', await Task.WhenAll(r.Items.Select(i => Cat(i.CategoryId)))));
    }

    [Fact]
    public async Task Zaehler_zaehlen_atomar_und_nie_unter_null()
    {
        var anna = _app.Client(Anna);
        var note = await anna.CreateAsync(new { type = "counter", title = "Getränke", visibility = "family", counters = new[] { new { name = "Bier" }, new { name = "Wasser" } } });
        Assert.Equal(["Bier", "Wasser"], note.Counters.Select(x => x.Name));
        var bier = note.Counters[0].Id;

        // Zwei Personen tippen gleichzeitig je 10×
        var ben = _app.Client(Ben);
        await Task.WhenAll(Enumerable.Range(0, 10).SelectMany(_ => new[]
        {
            anna.PostAsJsonAsync($"api/notes/{note.Id}/counters/{bier}/count", new { delta = 1 }),
            ben.PostAsJsonAsync($"api/notes/{note.Id}/counters/{bier}/count", new { delta = 1 }),
        }));
        var n = (await anna.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Equal(20, n.Counters[0].Value);

        var w = await (await ben.PostAsJsonAsync($"api/notes/{note.Id}/counters/{n.Counters[1].Id}/count", new { delta = -1 })).Content.ReadFromJsonAsync<CounterDto>();
        Assert.Equal(0, w!.Value);
        Assert.Equal(HttpStatusCode.BadRequest, (await ben.PostAsJsonAsync($"api/notes/{note.Id}/counters/{bier}/count", new { delta = 0 })).StatusCode);

        var history = (await anna.GetFromJsonAsync<List<CounterEventDto>>($"api/notes/{note.Id}/history"))!;
        Assert.Equal(20, history.Count(h => h.Kind == "count")); // −1 bei 0 ändert nichts → kein Eintrag
        Assert.Contains(history, h => h.UserName == "Ben");
    }

    [Fact]
    public async Task Zaehler_zuruecksetzen_behaelt_Stand_im_Verlauf()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "counter", counters = new[] { new { name = "Kaffee" } } });
        var cid = note.Counters[0].Id;
        for (var i = 0; i < 3; i++) await c.PostAsJsonAsync($"api/notes/{note.Id}/counters/{cid}/count", new { delta = 1 });

        var r = (await (await c.PostAsync($"api/notes/{note.Id}/counters/reset", null)).Content.ReadFromJsonAsync<NoteDto>())!;
        Assert.Equal(0, r.Counters[0].Value);
        var reset = (await c.GetFromJsonAsync<List<CounterEventDto>>($"api/notes/{note.Id}/history"))![0];
        Assert.Equal("reset", reset.Kind);
        Assert.Contains("\"Value\":3", reset.Snapshot);
    }

    [Fact]
    public async Task Zaehler_anlegen_umbenennen_loeschen_und_nicht_umwandelbar()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "counter" });
        var counter = (await (await c.PostAsJsonAsync($"api/notes/{note.Id}/counters", new { name = "Tore" })).Content.ReadFromJsonAsync<CounterDto>())!;
        (await c.PatchAsJsonAsync($"api/notes/{note.Id}/counters/{counter.Id}", new { name = "Tore Clara" })).EnsureSuccessStatusCode();
        Assert.Equal("Tore Clara", (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!.Counters[0].Name);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"api/notes/{note.Id}/counters/{counter.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/notes/{note.Id}", new { type = "list" })).StatusCode);
        var text = await c.CreateAsync(new { title = "t" });
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync($"api/notes/{text.Id}", new { type = "counter" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/notes/{text.Id}/counters", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"api/notes/{note.Id}/items", new { text = "x" })).StatusCode);
    }

    [Fact]
    public async Task Fremde_Zaehler_nicht_erreichbar()
    {
        var note = await _app.Client(Anna).CreateAsync(new { type = "counter", counters = new[] { new { name = "Geheim" } } });
        var ben = _app.Client(Ben);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.PostAsJsonAsync($"api/notes/{note.Id}/counters/{note.Counters[0].Id}/count", new { delta = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"api/notes/{note.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"api/notes/{note.Id}/suggestions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.DeleteAsync($"api/notes/{note.Id}/suggestions?text=x")).StatusCode);
    }
}
