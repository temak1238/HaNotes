using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Playwright;

namespace HaNotes.Tests;

/// <summary>
/// Oberflächen-Test mit echtem Kestrel und dem installierten Edge (kein Browser-Download).
/// Zwei Benutzer in getrennten Browser-Kontexten; die Ingress-Header setzt Playwright.
/// Screenshots landen in tests/HaNotes.Tests/bin/.../ui-shots.
/// </summary>
public sealed class UiTests : IAsyncLifetime
{
    private Process? _app;
    private string _db = "";
    private string _url = "";
    private IPlaywright? _pw;
    private IBrowser? _browser;
    public static string ShotDir => Path.Combine(AppContext.BaseDirectory, "ui-shots");

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "HaNotes.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repo-Wurzel nicht gefunden");
    }

    private static int FreePort()
    {
        var l = new TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    public async Task InitializeAsync()
    {
        var src = Path.Combine(RepoRoot(), "src", "HaNotes");
        var dll = Path.Combine(src, "bin", "Debug", "net10.0", "HaNotes.dll");
        _db = Path.Combine(Path.GetTempPath(), $"hanotes-ui-{Guid.NewGuid():N}.db");
        _url = $"http://127.0.0.1:{FreePort()}/";
        var psi = new ProcessStartInfo("dotnet", $"\"{dll}\"") { WorkingDirectory = src, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["HANOTES_DB"] = _db;
        psi.Environment["HANOTES_URLS"] = _url.TrimEnd('/');
        psi.Environment["HANOTES_DEV_USER"] = "Entwickler";
        psi.Environment.Remove("SUPERVISOR_TOKEN");
        _app = Process.Start(psi)!;
        _app.OutputDataReceived += (_, _) => { };
        _app.ErrorDataReceived += (_, _) => { };
        _app.BeginOutputReadLine();
        _app.BeginErrorReadLine();

        using var http = new HttpClient();
        for (var i = 0; ; i++)
        {
            try { if ((await http.GetAsync(_url + "api/me")).IsSuccessStatusCode) break; }
            catch (HttpRequestException) when (i < 50) { }
            await Task.Delay(200);
        }

        _pw = await Playwright.CreateAsync();
        _browser = await _pw.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
        Directory.CreateDirectory(ShotDir);
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _pw?.Dispose();
        if (_app is { HasExited: false }) { _app.Kill(true); await _app.WaitForExitAsync(); }
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { /* egal */ }
    }

    private async Task<(IPage page, List<string> errors)> OpenAs(string id, string name, string display, bool admin, ViewportSize? size = null)
    {
        var headers = new Dictionary<string, string>
        {
            ["X-Remote-User-Id"] = id, ["X-Remote-User-Name"] = name, ["X-Remote-User-Display-Name"] = display,
        };
        if (admin) headers["X-Remote-User-Groups"] = "system-admin";
        var ctx = await _browser!.NewContextAsync(new() { ExtraHTTPHeaders = headers, ViewportSize = size ?? new() { Width = 1100, Height = 800 }, Locale = "de-DE" });
        var page = await ctx.NewPageAsync();
        var errors = new List<string>();
        page.Console += (_, m) => { if (m.Type == "error") errors.Add($"{m.Text} @ {m.Location}"); };
        page.PageError += (_, e) => errors.Add(e);
        await page.GotoAsync(_url);
        await page.Locator("#footer").Filter(new() { HasText = display }).WaitForAsync();
        return (page, errors);
    }

    /// <summary>
    /// Masonry auf dem Handy: zwei lange angeheftete Listen stehen nebeneinander (früher mit CSS-Spalten beide links),
    /// Karten überlappen sich nicht, und die Reihenfolge läuft zeilenweise wie in Keep.
    /// </summary>
    [Fact]
    public async Task Karten_stehen_auf_dem_Handy_nebeneinander()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 460, Height = 900 });
        await p.EvaluateAsync("""
            async () => {
              const j = (url, method, body) => fetch(url, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }).then(r => r.json());
              for (const [title, n] of [['Lang A', 14], ['Lang B', 9], ['Kurz C', 1], ['Kurz D', 2]]) {
                const note = await j('api/notes', 'POST', { type: 'list', title });
                for (let i = 0; i < n; i++) await j(`api/notes/${note.id}/items`, 'POST', { text: `${title} Eintrag ${i}` });
                if (title.startsWith('Lang')) await fetch(`api/notes/${note.id}`, { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ pinned: true }) });
              }
            }
            """);
        await p.ReloadAsync();
        await p.Locator("#pinnedGrid .card").Nth(1).WaitForAsync();
        await p.WaitForTimeoutAsync(300);
        var boxes = await p.EvaluateAsync<double[][]>("""
            () => [...document.querySelectorAll('.grid .card')].map(c => { const r = c.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom]; })
            """);
        Assert.Equal(4, boxes.Length);
        // Angeheftete: nebeneinander, gleiche Oberkante
        Assert.True(boxes[1][0] > boxes[0][2], "zweite angeheftete Karte steht nicht rechts neben der ersten");
        Assert.True(Math.Abs(boxes[1][1] - boxes[0][1]) < 2);
        // Keine Überlappung innerhalb eines Rasters
        for (var a = 0; a < boxes.Length; a++)
            for (var b = a + 1; b < boxes.Length; b++)
                Assert.False(boxes[a][0] < boxes[b][2] && boxes[b][0] < boxes[a][2] && boxes[a][1] < boxes[b][3] && boxes[b][1] < boxes[a][3], $"Karten {a} und {b} überlappen");
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "masonry-handy.png"), FullPage = true });
        Assert.Empty(errors);
    }

    /// <summary>
    /// Handytastatur nachgestellt: App im iframe (wie Ingress), das Elternfenster meldet einen sichtbaren
    /// Bereich von nur 400 px. Die Editor-Leiste muss darüber bleiben.
    /// </summary>
    [Fact]
    public async Task Editorleiste_bleibt_ueber_der_Tastatur()
    {
        var (page, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });
        await page.EvaluateAsync("""
            () => {
              const fake = new EventTarget();
              Object.defineProperty(fake, 'height', { get: () => window.__kb ? 400 : 800 });
              Object.defineProperty(fake, 'offsetTop', { get: () => 0 });
              Object.defineProperty(window, 'visualViewport', { value: fake, configurable: true });
              document.body.innerHTML = '<iframe id="ingress" src="./" style="position:fixed;top:56px;left:0;width:390px;height:744px;border:0"></iframe>';
            }
            """);
        var frame = page.FrameLocator("#ingress");
        await frame.Locator("#footer").Filter(new() { HasText = "Anna" }).WaitForAsync();
        await frame.Locator("#newList").ClickAsync();
        await frame.Locator("#editor .add-row input").FocusAsync();

        // „Tastatur“ einblenden und das resize-Ereignis des Elternfensters auslösen
        await page.EvaluateAsync("() => { window.__kb = true; window.visualViewport.dispatchEvent(new Event('resize')); }");
        var toolbar = frame.Locator("#editor .toolbar");
        await Assertions.Expect(frame.Locator("#editor [data-act=close]")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => { const f = document.getElementById('ingress'); const tb = f.contentDocument.querySelector('#editor .toolbar'); return tb && tb.getBoundingClientRect().bottom <= 344 + 1; }",
            null, new() { Timeout = 5000 });
        // Die Karte selbst bleibt bildschirmhoch (Notizfarbe hinter der Tastatur), nur der Inhalt rückt hoch
        Assert.True(await page.EvaluateAsync<bool>("() => document.getElementById('ingress').contentDocument.querySelector('#editor form.editor').getBoundingClientRect().bottom > 700"));
        await page.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "tastatur.png") });

        // Tastatur weg → Editor wieder volle Höhe
        await page.EvaluateAsync("() => { window.__kb = false; window.visualViewport.dispatchEvent(new Event('resize')); }");
        await page.WaitForFunctionAsync("() => { const f = document.getElementById('ingress'); const tb = f.contentDocument.querySelector('#editor .toolbar'); return tb.getBoundingClientRect().bottom > 700; }",
            null, new() { Timeout = 5000 });
        Assert.True(await toolbar.IsVisibleAsync());
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Einkaufsliste_ohne_Ladenbereiche_wie_Keep()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });
        await p.ClickAsync("#newShopping");
        var add = p.Locator("#editor .add-row input:not(.add-in-group)");
        foreach (var item in new[] { "Kuchen", "Mehl" }) { await add.FillAsync(item); await add.PressAsync("Enter"); }
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(2);
        await Assertions.Expect(p.Locator("#editor .cat-title").First).ToBeVisibleAsync(); // Standard: Bereiche
        await p.ClickAsync("#editor [data-act=close]");

        // Persönlich abschalten
        await p.ClickAsync("#settingsBtn");
        await p.Locator("#settings [data-sec=shop]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await p.EvalOnSelectorAsync("#settings [data-sec=shop]", "d => d.open = true");
        await p.Locator("#prefShopAreas").UncheckAsync();
        await p.WaitForTimeoutAsync(500);
        await p.ClickAsync("#settings [data-close]");

        await p.Locator(".card", new() { HasText = "Einkaufsliste" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveCountAsync(0); // keine Bereiche
        await Assertions.Expect(p.Locator("#editor li.item .handle").First).ToBeVisibleAsync(); // Ziehen möglich
        // Eingabezeile wie in Keep unter der Liste
        Assert.True(await p.EvaluateAsync<bool>("() => { const ul = document.querySelector('#editor ul.open'), row = document.querySelector('#editor .add-row'); return !!(ul.compareDocumentPosition(row) & Node.DOCUMENT_POSITION_FOLLOWING); }"));

        // „Mehl“ unter „Kuchen“ einrücken (Tab)
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value='Mehl']") }).Locator("input.text").FocusAsync();
        await p.Keyboard.PressAsync("Tab");
        await Assertions.Expect(p.Locator("#editor li.item.child", new() { Has = p.Locator("input[value='Mehl']") })).ToHaveCountAsync(1);
        await p.ClickAsync("#editor [data-act=close]");

        // Wieder mit Bereichen: Mehl steht als Unterpunkt unter Kuchen
        await p.ClickAsync("#settingsBtn");
        await p.Locator("#settings [data-sec=shop]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await p.EvalOnSelectorAsync("#settings [data-sec=shop]", "d => d.open = true");
        await p.Locator("#prefShopAreas").CheckAsync();
        await p.WaitForTimeoutAsync(500);
        await p.ClickAsync("#settings [data-close]");
        await p.Locator(".card", new() { HasText = "Einkaufsliste" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title").First).ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("#editor li.item.child", new() { Has = p.Locator("input[value='Mehl']") })).ToHaveCountAsync(1);
        Assert.Equal(["Kuchen", "Mehl"], await ItemTexts(p));
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Einkaufsliste_nach_Laeden_mit_Lernen_und_Ziehen()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });
        // Gruppierung „Läden“ anlegen (wie im Zahnrad)
        var set = await p.EvaluateAsync<long>(@"async () => {
            const h = { 'Content-Type': 'application/json' };
            const s = await (await fetch('api/groupsets', { method: 'POST', headers: h, body: JSON.stringify({ name: 'Läden', icon: '🏪' }) })).json();
            for (const name of ['Aldi', 'dm']) await fetch(`api/groupsets/${s.id}/groups`, { method: 'POST', headers: h, body: JSON.stringify({ name }) });
            return s.id; }");
        // Live-Meldung „categories“ lädt die Gruppierungen nach
        await p.WaitForFunctionAsync("() => window.__hanotes.store.groupSets.some(s => s.name === 'Läden' && s.groups.length === 2)");
        await p.ClickAsync("#newShopping");
        await Assertions.Expect(p.Locator("#editor .cat-title").First).ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("#editor [data-act=group]")).ToBeVisibleAsync();

        // Gruppierung der Einkaufsliste: Läden („Nicht gruppieren“ gibt es hier nicht)
        await p.ClickAsync("#editor [data-act=group]");
        await Assertions.Expect(p.Locator("#popup input[name=gs][value='0']")).ToHaveCountAsync(0);
        await p.Locator("#popup label", new() { HasText = "Läden" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveTextAsync(["A Aldi", "D dm"]);

        // Unter „Aldi“ eintragen → gelernt; „Milch“ (Wörterbuch der Ladenbereiche) greift hier nicht
        var aldi = p.Locator("#editor .add-in-group[placeholder='In Aldi eintragen']");
        await aldi.FillAsync("Butter"); await aldi.PressAsync("Enter");
        var add = p.Locator("#editor .add-row input:not(.add-in-group)");
        await add.FillAsync("Milch"); await add.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#editor .cat-title").First).ToHaveTextAsync("Ohne Zuordnung");
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value='Butter']") }).Locator(".del").ClickAsync(new() { Force = true });
        await add.FillAsync("butter"); await add.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#editor ul.open li.item")).ToHaveCountAsync(2);
        var texts = await ItemTexts(p);
        Assert.True(texts.SequenceEqual(["Milch", "butter"]) || texts.SequenceEqual(["Milch", "Butter"]), string.Join(",", texts)); // Butter wieder bei Aldi (gelernt), Milch ohne Zuordnung

        // Griffe zum Sortieren auch in der gruppierten Einkaufsliste
        await Assertions.Expect(p.Locator("#editor ul.open li.item .handle")).ToHaveCountAsync(2);
        await Assertions.Expect(p.Locator("#editor ul.open[data-cat]").First).ToBeAttachedAsync();

        // Ziehen in einen leeren Laden: Butter (Aldi) → auf die Überschrift „dm“
        async Task DragTo(string item, ILocator target)
        {
            var h = await p.Locator("#editor li.item", new() { Has = p.Locator($"input[value='{item}' i]") }).Locator(".handle").BoundingBoxAsync();
            var t = (await target.BoundingBoxAsync())!;
            await p.Mouse.MoveAsync(h!.X + h.Width / 2, h.Y + h.Height / 2);
            await p.Mouse.DownAsync();
            for (var k = 1; k <= 8; k++)
                await p.Mouse.MoveAsync(h.X + h.Width / 2, h.Y + (t.Y + t.Height / 2 - h.Y) * k / 8);
            await p.Mouse.UpAsync();
        }
        string CatOf(string name) => $"() => {{ const n = [...window.__hanotes.store.notes.values()].find(n => n.type === 'shopping'); const set = window.__hanotes.store.groupSets.find(s => s.name === 'Läden'); const it = n.items.find(i => i.text.toLowerCase() === '{name}'); return (set.groups.find(g => g.id === it.categoryId) || {{ name: '-' }}).name; }}";
        await DragTo("butter", p.Locator("#editor .cat-title", new() { HasText = "dm" }));
        await p.WaitForFunctionAsync($"() => ({CatOf("butter")})() === 'dm'");
        // Ziehen auf einen Eintrag in einer anderen Gruppe: Milch (ohne Zuordnung) → zu Butter (dm)
        await DragTo("milch", p.Locator("#editor li.item", new() { Has = p.Locator("input[value='butter' i]") }));
        await p.WaitForFunctionAsync($"() => ({CatOf("milch")})() === 'dm'");
        await Assertions.Expect(p.Locator("#editor .cat-title .badge").First).ToHaveTextAsync("A"); // Kürzel statt Emoji

        // Einklappen: Artikel und Eingabezeile weg, Anzahl an der Überschrift; bleibt nach Neuladen
        ILocator Head(string name) => p.Locator("#editor .cat-title", new() { HasText = name });
        ILocator Item(string name) => p.Locator("#editor li.item", new() { Has = p.Locator($"input[value='{name}' i]") });
        await Head("dm").Locator("button").ClickAsync();
        await Assertions.Expect(Item("milch")).ToBeHiddenAsync();
        await Assertions.Expect(p.Locator("#editor .add-in-group[placeholder='In dm eintragen']")).ToBeHiddenAsync();
        await Assertions.Expect(Head("dm").Locator(".cat-count")).ToHaveTextAsync("2");
        await p.WaitForFunctionAsync("async () => (await (await fetch('api/me')).json()).prefs.collapsed.length === 1");
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "eingeklappt.png") });
        await p.ReloadAsync();
        await p.Locator(".card", new() { HasText = "Einkaufsliste" }).ClickAsync();
        await Assertions.Expect(Item("milch")).ToBeHiddenAsync();
        // Auf den eingeklappten Laden ziehen: landet dort, die ausgeblendeten Artikel bleiben erhalten
        var aldiAdd = p.Locator("#editor .add-in-group[placeholder='In Aldi eintragen']");
        await aldiAdd.FillAsync("Käse"); await aldiAdd.PressAsync("Enter");
        await Assertions.Expect(Item("käse")).ToBeVisibleAsync();
        await DragTo("käse", Head("dm"));
        await p.WaitForFunctionAsync($"() => ({CatOf("käse")})() === 'dm'");
        await Assertions.Expect(Head("dm").Locator(".cat-count")).ToHaveTextAsync("3");
        // Wieder ausklappen
        await Head("dm").Locator("button").ClickAsync();
        await Assertions.Expect(p.Locator("#editor ul.open li.item:visible")).ToHaveCountAsync(3);

        // Wieder öffnen: Cursor steht in der Zeile „Artikel hinzufügen“, nicht im Titel
        await p.ClickAsync("#editor [data-act=close]");
        await p.Locator(".card", new() { HasText = "Einkaufsliste" }).ClickAsync();
        Assert.True(await p.EvaluateAsync<bool>("() => document.activeElement?.matches('#editor .add-row input:not(.add-in-group)')"));
        await p.ClickAsync("#editor [data-act=close]");
        // Textnotiz: Cursor am Textende
        await p.ClickAsync("#newText");
        await p.Locator("#editor textarea.body").FillAsync("Hallo Welt");
        await p.ClickAsync("#editor [data-act=close]");
        await p.Locator(".card", new() { HasText = "Hallo Welt" }).ClickAsync();
        Assert.True(await p.EvaluateAsync<bool>("() => { const a = document.activeElement; return a?.matches('#editor textarea.body') && a.selectionStart === a.value.length; }"));
        await p.ClickAsync("#editor [data-act=close]");

        // Persönlich „Tastatur beim Öffnen“ aus: bestehende Notiz ohne Fokus, neue Notiz weiter mit
        await p.ClickAsync("#settingsBtn");
        await p.Locator("#settings [data-sec=me]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
        await p.EvalOnSelectorAsync("#settings [data-sec=me]", "d => d.open = true");
        await p.Locator("#prefOpenKeyboard").UncheckAsync();
        await p.WaitForTimeoutAsync(500);
        await p.ClickAsync("#settings [data-close]");
        await p.Locator(".card", new() { HasText = "Hallo Welt" }).ClickAsync();
        Assert.False(await p.EvaluateAsync<bool>("() => !!document.activeElement?.closest('#editor input, #editor textarea')"));
        await p.ClickAsync("#editor [data-act=close]");
        await p.ClickAsync("#newText");
        Assert.True(await p.EvaluateAsync<bool>("() => document.activeElement?.matches('#editor textarea.body')"));
        Assert.Empty(errors);
    }

    private static Task<string[]> ItemTexts(IPage p) =>
        p.Locator("#editor ul.open li.item input.text").EvaluateAllAsync<string[]>("els => els.map(e => e.value)");

    [Fact]
    public async Task Einkaufsliste_mit_Bereichen_Duplikaten_und_Vorschlaegen()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });
        await p.ClickAsync("#newShopping");
        await Assertions.Expect(p.Locator("#editor input.title")).ToHaveValueAsync("Einkaufsliste");
        var add = p.Locator("#editor .add-row input:not(.add-in-group)");
        // Alle Ladenbereiche sichtbar, auch leere – jeder mit eigener Eingabezeile
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveCountAsync(11);
        await Assertions.Expect(p.Locator("#editor .add-in-group")).ToHaveCountAsync(11);
        foreach (var item in new[] { "Milch", "Bananen", "Hundefutter" })
        {
            await add.FillAsync(item);
            await add.PressAsync("Enter");
        }
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(3);
        // Reihenfolge = Weg durch den Laden; nicht erkannte Artikel unter „Ohne Zuordnung“ ganz oben
        Assert.Equal(["Hundefutter", "Bananen", "Milch"], await ItemTexts(p));
        Assert.Equal(["Hundefutter", "Bananen", "Milch"], await p.Locator("#pinnedGrid .card li > span:not(.ci), #grid .card li > span:not(.ci)").AllTextContentsAsync()); // Kachel gleich
        await Assertions.Expect(p.Locator("#editor .cat-title").First).ToHaveTextAsync("Ohne Zuordnung");

        // Duplikat
        await add.FillAsync("milch");
        await add.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#toast")).ToContainTextAsync("steht schon auf der Liste");
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(3);

        // Bereich zuweisen
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value=Hundefutter]") }).Locator(".cat-btn").ClickAsync();
        await p.Locator("#popup label", new() { HasText = "Haushalt" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title", new() { HasText = "Ohne Zuordnung" })).ToHaveCountAsync(0);

        // Direkt in einen Bereich eintragen: „Spülmittel“ unter Haushalt
        var haushalt = p.Locator("#editor .add-in-group[placeholder='In Haushalt eintragen']");
        await haushalt.FillAsync("Spülmittel");
        await haushalt.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(4);
        var spuel = await p.EvaluateAsync<string>("() => window.__hanotes.store.notes.get([...window.__hanotes.store.notes.values()].find(n => n.type === 'shopping').id).items.find(i => i.text === 'Spülmittel').categoryId + ''");
        var haushaltId = await p.EvaluateAsync<string>("() => [...document.querySelectorAll('#editor .add-in-group')].find(x => x.placeholder === 'In Haushalt eintragen').dataset.addcat");
        Assert.Equal(haushaltId, spuel);
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value='Spülmittel']") }).Locator(".del").ClickAsync(new() { Force = true });
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(3);

        // Bereiche bearbeiten: umbenennen und neuen Bereich anlegen, dann zuordnen
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value=Hundefutter]") }).Locator(".cat-btn").ClickAsync();
        await p.ClickAsync("#popup [data-manage]"); // → Zahnrad-Menü, Abschnitt Ladenbereiche
        var shopSec = p.Locator("#settings [data-sec=shop]");
        var kuehl = shopSec.Locator(".cat-row", new() { Has = p.Locator("input.g-name[value='Kühlregal']") });
        await kuehl.Locator("input.g-name").FillAsync("Milchprodukte");
        await kuehl.Locator("input.g-name").PressAsync("Enter");
        await shopSec.Locator("[data-newgroup] .cat-icon").FillAsync("🐶");
        await shopSec.Locator("[data-newgroup] .cat-name").FillAsync("Tierbedarf");
        await shopSec.Locator("[data-newgroup] .cat-name").PressAsync("Enter");
        await Assertions.Expect(shopSec.Locator(".cat-list .cat-row")).ToHaveCountAsync(12);
        await Assertions.Expect(shopSec.Locator("input.g-name[value='Milchprodukte']")).ToHaveCountAsync(1);
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "bereiche-handy.png") });
        await p.ClickAsync("#settings [data-close]");
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value=Hundefutter]") }).Locator(".cat-btn").ClickAsync();
        await p.Locator("#popup label", new() { HasText = "Tierbedarf" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title", new() { HasText = "Milchprodukte" })).ToHaveCountAsync(1);
        await Assertions.Expect(p.Locator("#editor .cat-title", new() { HasText = "Kühlregal" })).ToHaveCountAsync(0);
        await Assertions.Expect(p.Locator("#editor .cat-title").Last).ToHaveTextAsync("🐶 Tierbedarf");
        Assert.Equal(["Bananen", "Milch", "Hundefutter"], await ItemTexts(p));

        // Einkaufen: Bananen in den Wagen, Einkauf abschließen
        await p.Locator("#editor li.item", new() { Has = p.Locator("input[value=Bananen]") }).Locator("input[type=checkbox]").CheckAsync();
        await Assertions.Expect(p.Locator("#editor details.done summary")).ToHaveTextAsync("1 im Wagen");
        await p.ClickAsync("#editor details.done summary");
        await p.ClickAsync("#editor [data-act=clearDone]");
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(2);

        // Vorschlag aus dem Verlauf
        await add.FocusAsync();
        var chip = p.Locator("#editor [data-sugg=Bananen]");
        await Assertions.Expect(chip).ToBeVisibleAsync();
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "einkauf-handy.png") });
        await chip.ClickAsync();
        await Assertions.Expect(p.Locator("#editor li.item")).ToHaveCountAsync(3);

        // Mengen: „4x Butter“ → Butter mit Menge 4, dann zweimal +
        await add.FillAsync("4x Butter");
        await add.PressAsync("Enter");
        var butter = p.Locator("#editor li.item", new() { Has = p.Locator("input[value=Butter]") });
        await Assertions.Expect(butter.Locator(".qval")).ToHaveTextAsync("4");
        await butter.Locator("[data-qty='1']").ClickAsync();
        await butter.Locator("[data-qty='1']").ClickAsync();
        await Assertions.Expect(butter.Locator(".qval")).ToHaveTextAsync("6");
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "einkauf-mengen-handy.png") });
        await p.ClickAsync("#editor [data-act=close]");

        var card = p.Locator(".card", new() { HasText = "Einkaufsliste" });
        await Assertions.Expect(card.Locator("h3")).ToHaveTextAsync("Einkaufsliste");
        await Assertions.Expect(card.Locator("h3 svg.ti")).ToHaveCountAsync(1);
        await Assertions.Expect(card.Locator("li")).ToHaveTextAsync([new System.Text.RegularExpressions.Regex("Bananen"), new System.Text.RegularExpressions.Regex("Milch"),
            new System.Text.RegularExpressions.Regex("6× Butter"), new System.Text.RegularExpressions.Regex("Hundefutter")]);

        // Der Einkaufswagen öffnet immer dieselbe Haupt-Einkaufsliste – keine zweite Liste
        await Assertions.Expect(card.Locator(".tag.main")).ToHaveTextAsync("Hauptliste");
        await p.ClickAsync("#newShopping");
        await Assertions.Expect(p.Locator("#editor input.text[value=Butter]")).ToHaveCountAsync(1);
        await p.ClickAsync("#editor [data-act=close]");
        await Assertions.Expect(p.Locator(".card")).ToHaveCountAsync(1);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Zaehler_live_zaehlen_Verlauf_und_Zuruecksetzen()
    {
        var (p, pErr) = await OpenAs("u-anna", "anna", "Anna", admin: true);
        var (o, oErr) = await OpenAs("u-ben", "ben", "Ben", admin: false, new() { Width = 390, Height = 800 });
        await p.ReloadAsync();
        await p.Locator("#footer").Filter(new() { HasText = "Anna" }).WaitForAsync();

        await p.ClickAsync("#newCounter");
        await p.FillAsync("#editor input.title", "Getränke");
        var add = p.Locator("#editor input.add-counter");
        foreach (var name in new[] { "Bier", "Wasser" })
        {
            await add.FillAsync(name);
            await add.PressAsync("Enter");
        }
        await Assertions.Expect(p.Locator("#editor li.counter")).ToHaveCountAsync(2);
        var bier = p.Locator("#editor li.counter", new() { Has = p.Locator("input.cname[value=Bier]") });
        for (var i = 0; i < 3; i++) await bier.Locator(".cbtn.plus").ClickAsync();
        await Assertions.Expect(bier.Locator(".cval")).ToHaveTextAsync("3");

        await p.ClickAsync("#editor [data-act=share]");
        await p.CheckAsync("#popup input[value=family]");
        await p.ClickAsync("#popup [data-ok]");
        await p.ClickAsync("#editor [data-act=close]");

        // Ben zählt auf der Karte; Anna sieht es live
        var oCard = o.Locator(".card", new() { HasText = "Getränke" });
        await Assertions.Expect(oCard.Locator("li", new() { HasText = "Bier" })).ToContainTextAsync("3", new() { Timeout = 10000 });
        await oCard.Locator("li", new() { HasText = "Bier" }).Locator("[data-inc]").ClickAsync();
        var pCard = p.Locator(".card", new() { HasText = "Getränke" });
        await Assertions.Expect(pCard.Locator("li", new() { HasText = "Bier" }).Locator(".cv")).ToHaveTextAsync("4", new() { Timeout = 10000 });
        await o.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "zaehler-handy.png") });

        // Verlauf und Zurücksetzen
        await pCard.ClickAsync(new() { Position = new() { X = 20, Y = 10 } });
        await p.ClickAsync("#editor details.history summary");
        await Assertions.Expect(p.Locator("#editor ul.hist li").First).ToContainTextAsync("Ben");
        await Assertions.Expect(p.Locator("#editor ul.hist")).ToContainTextAsync("Anna +3 Bier");
        await p.ClickAsync("#editor [data-act=reset]");
        await p.ClickAsync("#popup [data-ok]");
        await Assertions.Expect(p.Locator("#editor .cval").First).ToHaveTextAsync("0");
        await Assertions.Expect(p.Locator("#editor ul.hist li").First).ToContainTextAsync("zurückgesetzt");
        await Assertions.Expect(p.Locator("#editor ul.hist li").First).ToContainTextAsync("Bier 4");
        await Assertions.Expect(oCard.Locator(".cv").First).ToHaveTextAsync("0", new() { Timeout = 10000 });

        Assert.Empty(pErr);
        Assert.Empty(oErr);
    }

    [Fact]
    public async Task Zahnrad_eigene_Gruppierung_und_Liste_gruppieren()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });

        // Zahnrad → Eigene Gruppierungen → „Medien“ mit Filme, Serien
        await p.ClickAsync("#settingsBtn");
        await p.ClickAsync("#settings [data-sec=custom] > summary");
        await p.FillAsync("#settings #newSetIcon", "🎬");
        await p.FillAsync("#settings #newSetName", "Medien");
        await p.PressAsync("#settings #newSetName", "Enter");
        var block = p.Locator("#settings details.set", new() { HasText = "Medien" });
        foreach (var g in new[] { "Filme", "Serien" })
        {
            await block.Locator("[data-newgroup] .cat-name").FillAsync(g);
            await block.Locator("[data-newgroup] .cat-name").PressAsync("Enter");
        }
        await Assertions.Expect(block.Locator(".cat-list .cat-row")).ToHaveCountAsync(2);
        await p.ClickAsync("#settings [data-sec=family] > summary");
        await Assertions.Expect(p.Locator("#settings [data-sec=family] input.fam")).Not.ToHaveCountAsync(0);
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "zahnrad-handy.png") });

        // „Neue Liste mit dieser Gruppierung“ → Entwurf ist schon nach Medien gruppiert
        await block.Locator("[data-newlist]").ClickAsync();
        await Assertions.Expect(p.Locator("#settings")).Not.ToBeVisibleAsync();
        await Assertions.Expect(p.Locator("#editor [data-act=group]")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("active"));
        await p.FillAsync("#editor input.title", "Schauen");
        var add = p.Locator("#editor .add-row input:not(.add-in-group)");
        foreach (var t in new[] { "Dark", "Inception" }) { await add.FillAsync(t); await add.PressAsync("Enter"); }
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveTextAsync(["F Filme", "S Serien", "Ohne Gruppe"]);

        // Gruppen im Entwurf zuweisen (noch nichts gespeichert), dann speichern
        ILocator Row(string t) => p.Locator("#editor li.item", new() { Has = p.Locator($"input.text[value='{t}']") });
        await Row("Dark").Locator("button.cat-btn").ClickAsync();
        await p.Locator("#popup label", new() { HasText = "Serien" }).ClickAsync();
        await Row("Inception").Locator("button.cat-btn").ClickAsync();
        await p.Locator("#popup label", new() { HasText = "Filme" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveTextAsync(["F Filme", "S Serien"]);
        // Direkt in eine (auch leere) Gruppe eintragen
        var filmeAdd = p.Locator("#editor .add-in-group").First;
        await filmeAdd.FillAsync("Matrix");
        await filmeAdd.PressAsync("Enter");
        await Assertions.Expect(p.Locator("#editor ul.open[data-cat]").First.Locator("li.item")).ToHaveCountAsync(2); // Inception + Matrix
        await Assertions.Expect(p.Locator("#editor ul.open[data-cat]").First.Locator("input.text[value=Matrix]")).ToHaveCountAsync(1);
        await Assertions.Expect(filmeAdd).ToBeFocusedAsync();
        Assert.Equal(0, await p.Locator(".card", new() { HasText = "Schauen" }).CountAsync()); // Entwurf
        await p.ClickAsync("#editor [data-act=close]");

        // Gespeichert mit Gruppen – erneut öffnen
        await p.Locator(".card", new() { HasText = "Schauen" }).ClickAsync();
        await Assertions.Expect(p.Locator("#editor .cat-title")).ToHaveTextAsync(["F Filme", "S Serien"]);
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "gruppiert-handy.png") });
        await p.ClickAsync("#editor [data-act=close]");

        // Mehrere Gruppen hintereinander per Enter anlegen
        await p.ClickAsync("#settingsBtn");
        var name = block.Locator("[data-newgroup] .cat-name");
        foreach (var g in new[] { "Bücher", "Hörspiele" }) { await name.FillAsync(g); await name.PressAsync("Enter"); }
        await Assertions.Expect(block.Locator(".cat-list .cat-row")).ToHaveCountAsync(4);
        await Assertions.Expect(name).ToHaveValueAsync("");
        await Assertions.Expect(name).ToBeFocusedAsync();
        await p.ClickAsync("#settings [data-close]");

        // Nicht-Admin sieht das Zahnrad, aber die Familie nur zum Lesen
        var (o, oErr) = await OpenAs("u-ben", "ben", "Ben", admin: false);
        await o.ClickAsync("#settingsBtn");
        await o.ClickAsync("#settings [data-sec=family] > summary");
        await Assertions.Expect(o.Locator("#settings [data-sec=family]")).ToContainTextAsync("Nur Home-Assistant-Admins");
        await Assertions.Expect(o.Locator("#settings [data-sec=family] input.fam")).ToHaveCountAsync(0);
        Assert.Empty(errors);
        Assert.Empty(oErr);
    }

    [Fact]
    public async Task Sync_mit_OpenTodo_einrichten_und_uebertragen()
    {
        using var otServer = new FakeOpenTodoServer();
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });

        // Liste „Downloads“ mit zwei Einträgen anlegen
        await p.ClickAsync("#newList");
        await p.FillAsync("#editor input.title", "Downloads");
        var add = p.Locator("#editor .add-row input");
        foreach (var t in new[] { "Dune", "Severance" }) { await add.FillAsync(t); await add.PressAsync("Enter"); }
        await p.ClickAsync("#editor [data-act=close]");
        await Assertions.Expect(p.Locator(".card", new() { HasText = "Downloads" })).ToHaveCountAsync(1);

        // Zahnrad → Sync: Verbindung eintragen und testen
        await p.ClickAsync("#settingsBtn");
        var sec = p.Locator("#settings [data-sec=sync]");
        await sec.Locator("> summary").ClickAsync();
        await sec.Locator("#syncUrl").FillAsync(otServer.Url);
        await sec.Locator("#syncToken").FillAsync(FakeOpenTodo.Token);
        await sec.Locator("#syncInterval").SelectOptionAsync("2");
        await sec.Locator("[data-synctest]").ClickAsync();
        await Assertions.Expect(sec.Locator(".sl-status")).ToContainTextAsync("v1.24.0-fake");
        await Assertions.Expect(sec.Locator("#syncToken")).ToHaveValueAsync(""); // Token wird nicht zurückgegeben

        // Liste einschalten (Fälligkeit morgen) und übertragen
        var block = sec.Locator("details[data-synclist]", new() { HasText = "Downloads" });
        await block.Locator("> summary").ClickAsync();
        await block.Locator(".sl-enabled").CheckAsync();
        await Assertions.Expect(block.Locator("> summary")).ToContainTextAsync("an");
        await block.Locator(".sl-due").SelectOptionAsync("1");
        await Assertions.Expect(block.Locator(".sl-time")).ToBeEnabledAsync();
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "sync-handy.png") });
        await block.Locator("[data-syncrun]").ClickAsync();
        await Assertions.Expect(sec.Locator("ul.sl-runs li").First).ToContainTextAsync("2 übertragen", new() { Timeout = 10000 });
        Assert.Equal(["Dune", "Severance"], otServer.Fake.Tasks.Select(t => t.Title).Order());
        Assert.Equal(["Downloads"], otServer.Fake.Projects.Select(x => x.Name));

        // Aufräumen einschalten → nach dem nächsten Lauf ist die Liste in HaNotes leer, in OpenTodo nichts doppelt
        await block.Locator(".sl-cleanup").CheckAsync();
        await p.WaitForTimeoutAsync(800); // Speichern + Neuaufbau des Blocks abwarten
        await block.Locator("[data-syncrun]").ClickAsync();
        await Assertions.Expect(sec.Locator("ul.sl-runs li").First).ToContainTextAsync("2 aufgeräumt", new() { Timeout = 10000 });
        await p.ClickAsync("#settings [data-close]");
        await Assertions.Expect(p.Locator(".card", new() { HasText = "Downloads" }).Locator("li")).ToHaveCountAsync(0);
        Assert.Equal(2, otServer.Fake.Tasks.Count);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Unterpunkte_ziehen_Tab_und_abhaken()
    {
        var (p, errors) = await OpenAs("u-anna", "anna", "Anna", admin: true, new() { Width = 390, Height = 800 });
        await p.ClickAsync("#newList");
        await p.FillAsync("#editor input.title", "Medien");
        var add = p.Locator("#editor .add-row input");
        foreach (var t in new[] { "Serien", "Breaking Bad", "Dark", "Filme" })
        {
            await add.FillAsync(t);
            await add.PressAsync("Enter");
        }
        await p.ClickAsync("#editor [data-act=close]"); // anlegen
        await p.Locator(".card", new() { HasText = "Medien" }).ClickAsync();
        ILocator Row(string t) => p.Locator("#editor li.item", new() { Has = p.Locator($"input.text[value='{t}']") });

        // „Breaking Bad“ am Griff nach rechts ziehen → Unterpunkt von „Serien“
        var box = (await Row("Breaking Bad").Locator(".handle").BoundingBoxAsync())!;
        await p.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await p.Mouse.DownAsync();
        await p.Mouse.MoveAsync(box.X + 30, box.Y + box.Height / 2, new() { Steps = 5 });
        await p.Mouse.MoveAsync(box.X + 70, box.Y + box.Height / 2, new() { Steps = 5 });
        await p.Mouse.UpAsync();
        await Assertions.Expect(Row("Breaking Bad")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("child"));

        // „Dark“ per Tab einrücken
        await Row("Dark").Locator("input.text").FocusAsync();
        await p.Keyboard.PressAsync("Tab");
        await Assertions.Expect(Row("Dark")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("child"));
        await Assertions.Expect(Row("Filme")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("child"));
        await p.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "unterpunkte-handy.png") });

        // Einen Unterpunkt abhaken: bleibt beim Oberpunkt; Oberpunkt abhaken → ganzer Block erledigt
        await Row("Dark").Locator("input[type=checkbox]").CheckAsync();
        await Assertions.Expect(p.Locator("#editor ul.open li.item.done")).ToHaveCountAsync(1);
        await Row("Serien").Locator("input[type=checkbox]").CheckAsync();
        await Assertions.Expect(p.Locator("#editor details.done summary")).ToHaveTextAsync("3 erledigt");
        await Assertions.Expect(p.Locator("#editor ul.open li.item")).ToHaveCountAsync(1);

        // Wieder öffnen → Unterpunkte auch offen
        await p.ClickAsync("#editor details.done summary");
        await Row("Serien").Locator("input[type=checkbox]").UncheckAsync();
        await Assertions.Expect(p.Locator("#editor ul.open li.item")).ToHaveCountAsync(4);
        await Assertions.Expect(p.Locator("#editor ul.open li.item.done")).ToHaveCountAsync(0);

        // „Breaking Bad“ nach links ziehen → wieder Oberpunkt
        box = (await Row("Breaking Bad").Locator(".handle").BoundingBoxAsync())!;
        await p.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await p.Mouse.DownAsync();
        await p.Mouse.MoveAsync(box.X - 20, box.Y + box.Height / 2, new() { Steps = 5 });
        await p.Mouse.MoveAsync(box.X - 50, box.Y + box.Height / 2, new() { Steps = 5 });
        await p.Mouse.UpAsync();
        await Assertions.Expect(Row("Breaking Bad")).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("child"));
        await p.ClickAsync("#editor [data-act=close]");

        // Kachel zeigt die Einrückung
        var card = p.Locator(".card", new() { HasText = "Medien" });
        await Assertions.Expect(card.Locator("li.child")).ToHaveTextAsync(["Dark"]);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Einkaufsliste_anlegen_teilen_und_live_abhaken()
    {
        var (anna, pErr) = await OpenAs("u-anna", "anna", "Anna", admin: true);
        var (ben, oErr) = await OpenAs("u-ben", "ben", "Ben", admin: false, new() { Width = 390, Height = 800 });
        await anna.ReloadAsync(); // Ben ist jetzt bekannt → Familienmitglied

        // Admin sieht den Hinweis zur Familie
        await Assertions.Expect(anna.Locator("#banner")).ToBeVisibleAsync();
        await Assertions.Expect(ben.Locator("#banner")).ToBeHiddenAsync();

        // Anna legt eine Liste an
        await anna.ClickAsync("#newList");
        await anna.FillAsync("#editor input.title", "Einkauf");
        var add = anna.Locator("#editor .add-row input");
        foreach (var item in new[] { "Milch", "Brot", "Eier" })
        {
            await add.FillAsync(item);
            await add.PressAsync("Enter");
        }
        await Assertions.Expect(anna.Locator("#editor ul.open li.item")).ToHaveCountAsync(3);

        // Freigabe: Familie
        await anna.ClickAsync("#editor [data-act=share]");
        await anna.CheckAsync("#popup input[value=family]");
        await anna.ClickAsync("#popup [data-ok]");
        await Assertions.Expect(anna.Locator("#editor .meta")).ToContainTextAsync("Familie");
        await anna.ClickAsync("#editor [data-act=palette]");
        await anna.ClickAsync("#editor [data-color=yellow]");
        await anna.ClickAsync("#editor [data-act=close]");

        var pCard = anna.Locator(".card", new() { HasText = "Einkauf" });
        await Assertions.Expect(pCard).ToContainTextAsync("Milch");
        await Assertions.Expect(pCard).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("c-yellow"));

        // Ben bekommt die Liste live
        var oCard = ben.Locator(".card", new() { HasText = "Einkauf" });
        await Assertions.Expect(oCard).ToContainTextAsync("von Anna", new() { Timeout = 10000 });
        await ben.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "ben-handy.png") });

        // Ben hakt „Milch“ direkt auf der Karte ab → Anna sieht es live
        await oCard.Locator("li", new() { HasText = "Milch" }).Locator("[data-check]").ClickAsync();
        await Assertions.Expect(pCard).ToContainTextAsync("1 erledigt", new() { Timeout = 10000 });
        await Assertions.Expect(pCard.Locator("li", new() { HasText = "Milch" })).ToHaveCountAsync(0);
        await Assertions.Expect(oCard).ToContainTextAsync("1 erledigt");

        // Ben ergänzt im Editor einen Eintrag; Anna sieht ihn live
        await oCard.ClickAsync();
        var oAdd = ben.Locator("#editor .add-row input");
        await oAdd.FillAsync("Butter");
        await oAdd.PressAsync("Enter");
        var openTexts = ben.Locator("#editor ul.open li.item input.text");
        await Assertions.Expect(openTexts).ToHaveCountAsync(3);
        await Assertions.Expect(openTexts.Nth(0)).ToHaveValueAsync("Brot");
        await Assertions.Expect(openTexts.Nth(2)).ToHaveValueAsync("Butter");
        await Assertions.Expect(ben.Locator("#editor details.done summary")).ToHaveTextAsync("1 erledigt");
        await Assertions.Expect(ben.Locator("#editor form.editor")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex("c-yellow"));
        await ben.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "ben-editor-handy.png") });
        await Assertions.Expect(pCard).ToContainTextAsync("Butter", new() { Timeout = 10000 });

        // Ben darf die Familienliste nicht löschen oder die Freigabe ändern
        Assert.Equal(0, await ben.Locator("#editor [data-act=delete]").CountAsync());
        Assert.Equal(0, await ben.Locator("#editor [data-act=share]").CountAsync());
        await ben.ClickAsync("#editor [data-act=close]");

        // Anna: Text-Notiz, privat → Ben sieht sie nicht
        await anna.ClickAsync("#newText");
        await anna.FillAsync("#editor input.title", "Geschenkideen");
        await anna.FillAsync("#editor textarea.body", "Nur für mich");
        await anna.ClickAsync("#editor [data-act=close]");
        await Assertions.Expect(anna.Locator(".card", new() { HasText = "Geschenkideen" })).ToHaveCountAsync(1);
        await ben.ReloadAsync();
        await Assertions.Expect(ben.Locator(".card", new() { HasText = "Einkauf" })).ToHaveCountAsync(1);
        Assert.Equal(0, await ben.Locator(".card", new() { HasText = "Geschenkideen" }).CountAsync());

        // Suche
        await anna.FillAsync("#search", "butter");
        await Assertions.Expect(anna.Locator(".card")).ToHaveCountAsync(1);
        await anna.FillAsync("#search", "");
        await Assertions.Expect(anna.Locator(".card")).ToHaveCountAsync(2);
        await anna.ScreenshotAsync(new() { Path = Path.Combine(ShotDir, "anna-desktop.png") });

        File.WriteAllLines(Path.Combine(ShotDir, "console-errors.txt"), pErr.Concat(oErr));
        Assert.Empty(pErr);
        Assert.Empty(oErr);
    }
}