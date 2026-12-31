using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HaNotes;

public record IntegrationItemInput(string? Text, bool? Done, string? Description = null);
public record HaListsInput(List<long> NoteIds);
public record ShareInput(string? UserId, string? Subject, string? Text, string? Url, string? Entered);

/// <summary>
/// Anbindung an die HA-Erweiterung „HaNotes“ (custom_components/hanotes): Sie stellt ausgewählte Listen als
/// To-do-Entitäten bereit, damit Assist („Setz Milch auf die Einkaufsliste“), die To-do-Ansicht und Automationen
/// damit arbeiten. Die Erweiterung spricht das Add-on direkt im HA-Netz an (nicht über Ingress) und meldet sich
/// mit einem Token, das das Add-on erzeugt und per Supervisor-Discovery an HA übergibt.
/// </summary>
public sealed class HaIntegration(Db db)
{
    private const string KToken = "ha_integration_token", KLists = "ha_todo_lists", KLastAccess = "ha_integration_last";
    public const string PathPrefix = "/api/integration";

    public string Token()
    {
        var t = db.GetSetting(KToken);
        if (t is null)
        {
            t = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            db.SetSetting(KToken, t);
        }
        return t;
    }

    /// <summary>Bearer-Token der Erweiterung prüfen (zeitkonstant).</summary>
    public bool Authorized(HttpContext ctx)
    {
        var h = ctx.Request.Headers.Authorization.ToString();
        if (!h.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(h[7..].Trim()), Encoding.UTF8.GetBytes(Token()));
        if (ok) db.SetSetting(KLastAccess, Db.Now());
        return ok;
    }

    public string? LastAccess() => db.GetSetting(KLastAccess);

    /// <summary>
    /// Ist die HA-Erweiterung gerade verbunden (fragt alle 20 s ab)? Dann stellt man Familie, HA-Freigaben und die
    /// OpenTodo-Verbindung in HA ein (Geräte &amp; Dienste → HaNotes → Konfigurieren) und die App zeigt nur einen Hinweis.
    /// </summary>
    public bool ManagedByHa() =>
        DateTime.TryParse(LastAccess(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
        && DateTime.UtcNow - t.ToUniversalTime() < TimeSpan.FromMinutes(5);

    /// <summary>
    /// Notizen zur Auswahl in HA: nur geteilte (Familie/Personen) und bereits freigegebene – private Notizen
    /// gehören nicht auf ein Dashboard, das andere sehen (und HA weiß beim Konfigurieren nicht, wer fragt).
    /// </summary>
    public List<(long Id, string Title, string Type)> ExposableNotes(NoteStore store)
    {
        var exposed = Exposed(store);
        using var c = db.Open();
        return Dapper.SqlMapper.Query<(long, string, string)>(c,
                "SELECT id, title, type FROM notes WHERE visibility <> 'private' OR id IN @exposed ORDER BY title COLLATE NOCASE",
                new { exposed })
            .ToList();
    }

    /// <summary>Zusätzlich zur Haupt-Einkaufsliste in HA sichtbare Listen.</summary>
    public List<long> ExtraLists() => JsonSerializer.Deserialize<List<long>>(db.GetSetting(KLists) ?? "[]") ?? [];
    public void SetExtraLists(IEnumerable<long> ids) => db.SetSetting(KLists, JsonSerializer.Serialize(ids.Distinct().ToList()));

    /// <summary>Alle Notizen, die HA sieht (Dashboard-Karte; Listen auch als To-do-Liste): Haupt-Einkaufsliste + ausgewählte.</summary>
    public List<long> Exposed(NoteStore store)
    {
        var ids = new List<long>();
        if (long.TryParse(db.GetSetting("main_shopping"), out var main)) ids.Add(main);
        ids.AddRange(ExtraLists());
        return ids.Distinct().Where(id => store.TypeOf(id) is not null).ToList();
    }

    public long? MainShopping() => long.TryParse(db.GetSetting("main_shopping"), out var m) ? m : null;

    /// <summary>Freigegebene Listen (mit Einträgen).</summary>
    public List<long> ExposedLists(NoteStore store) => Exposed(store).Where(id => NoteTypes.HasItems(store.TypeOf(id))).ToList();

    /// <summary>Lesen ohne Benutzer: mit den Rechten des Besitzers.</summary>
    public static NoteDto? Read(NoteStore store, long id) =>
        store.OwnerOf(id) is { } owner ? store.Get(new Viewer(owner, true), id) : null;
}

/// <summary>Meldet das Add-on beim Start über den Supervisor bei HA an (Discovery „hanotes“ mit Adresse und Token).</summary>
public sealed class HaDiscovery(HaIntegration integration, IHttpClientFactory http, ILogger<HaDiscovery> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var token = Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN");
        if (string.IsNullOrEmpty(token)) return; // nicht als Add-on gestartet
        var body = JsonSerializer.Serialize(new
        {
            service = "hanotes",
            config = new { host = System.Net.Dns.GetHostName(), port = 8099, token = integration.Token() },
        });
        for (var attempt = 1; attempt <= 5 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                using var client = http.CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Post, "http://supervisor/discovery")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var res = await client.SendAsync(req, stoppingToken);
                if (res.IsSuccessStatusCode)
                {
                    log.LogInformation("Bei Home Assistant angemeldet (Discovery „hanotes“, Host {Host})", System.Net.Dns.GetHostName());
                    return;
                }
                log.LogWarning("Discovery abgelehnt: {Status} {Body}", (int)res.StatusCode, await res.Content.ReadAsStringAsync(stoppingToken));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                log.LogWarning("Discovery fehlgeschlagen (Versuch {Attempt}): {Message}", attempt, e.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(10 * attempt), stoppingToken);
        }
    }
}

public static class HaIntegrationApi
{
    private static object ItemJson(NoteDto n, ItemDto i) => new
    {
        i.Id, i.ParentId, i.Done, i.CategoryId,
        // Einkaufsliste: Menge im Text („3× Brot“, „400 g Mehl“), damit sie in HA/Assist sichtbar ist
        text = n.Type == NoteTypes.ShoppingList ? Amounts.Compose(i.Qty, i.Amount, i.Text) : i.Text,
        // … und getrennt für die Dashboard-Karte
        name = i.Text, amount = i.AmountLabel,
    };

    private static readonly System.Text.RegularExpressions.Regex UrlRx = new(@"https?://\S+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Geteilten Inhalt in eine Notiz übersetzen. Android liefert oft nur „text“ (bei Links: Titel + Link), iOS „url“
    /// und ggf. „entered“ (dazu getippter Text). Titel: Betreff/Seitentitel, sonst erste Zeile bei längeren Texten.
    /// </summary>
    internal static NewNote? SharedNote(ShareInput s)
    {
        string Clean(string? x) => (x ?? "").Replace("\r\n", "\n").Trim();
        var text = Clean(s.Text);
        var url = Clean(s.Url);
        var subject = Clean(s.Subject);
        var entered = Clean(s.Entered);
        if (url.Length == 0 && UrlRx.Match(text) is { Success: true } m) url = m.Value; // Link steckt im Text
        // Text, der nur aus dem Link (und evtl. dem Titel) besteht, nicht doppelt speichern
        var rest = url.Length > 0 ? text.Replace(url, "").Trim() : text;
        if (subject.Length == 0 && url.Length > 0 && rest.Length is > 0 and <= 200 && !rest.Contains('\n')) { subject = rest; rest = ""; }
        if (rest == subject) rest = "";
        var parts = new[] { entered, rest, url }.Where(p => p.Length > 0).ToList();
        if (parts.Count == 0 && subject.Length == 0) return null;
        var body = string.Join("\n\n", parts);
        var title = subject;
        if (title.Length == 0 && body.Length > 120 && body.IndexOf('\n') is > 0 and <= 120 and var nl)
        {
            title = body[..nl].Trim();
            body = body[(nl + 1)..].Trim();
        }
        return new NewNote
        {
            Type = NoteTypes.Text,
            Title = title.Length > 500 ? title[..500] : title,
            Body = body.Length > 100_000 ? body[..100_000] : body,
            Labels = ["Geteilt"],
        };
    }

    public static void MapHaIntegrationApi(this RouteGroupBuilder api)
    {
        // ---- Für die HA-Erweiterung (Token, nicht Ingress) ----
        // Alle freigegebenen Notizen (Name bleibt „lists“, die HA-Erweiterung legt nur für Listen To-do-Entitäten an)
        api.MapGet("/integration/lists", (HaIntegration ha, NoteStore store, CategoryStore cats, HaNotesOptions opt) =>
        {
            var sets = cats.Sets();
            var shopSet = sets.FirstOrDefault(s => s.Kind == CategoryStore.Shop);
            return Results.Ok(new
            {
                version = opt.Version,
                lists = ha.Exposed(store).Select(id => HaIntegration.Read(store, id)).Where(n => n is { Archived: false })
                    .Select(n => new
                    {
                        n!.Id, n.Title, n.Type, n.Color, n.Body, n.Updated,
                        items = n.Items.Select(i => ItemJson(n, i)),
                        counters = n.Counters.Select(c => new { c.Id, c.Name, c.Value }),
                        // Gruppen der Liste (Einkaufsliste: Ladenbereiche) für die Dashboard-Karte
                        groups = (sets.FirstOrDefault(s => s.Id == n.GroupSetId) ?? (n.Type == NoteTypes.ShoppingList ? shopSet : null))?.Groups
                            .Select(g => new { g.Id, g.Name, g.Icon }),
                    }),
            });
        });

        // ---- Einstellungen aus HA (Geräte & Dienste → HaNotes → Konfigurieren; nur HA-Admins sehen das) ----
        api.MapGet("/integration/settings", async (HaIntegration ha, NoteStore store, FamilyService family, HaNotes.Sync.SyncStore sync) =>
        {
            family.InvalidateCache();
            var accounts = await family.AccountsAsync();
            var cfg = sync.Config();
            return Results.Ok(new
            {
                family = new { configured = family.ConfiguredIds(), accounts = accounts.Where(a => a.Active).Select(a => new { a.Id, a.Name, a.Admin }) },
                exposed = new
                {
                    main = ha.MainShopping(),
                    extra = ha.ExtraLists(),
                    notes = ha.ExposableNotes(store).Select(n => new { id = n.Id, title = n.Title, type = n.Type }),
                },
                opentodo = new { url = cfg.Url, hasToken = cfg.Token.Length > 0, intervalHours = cfg.IntervalHours, enabled = cfg.Enabled },
            });
        });

        api.MapPut("/integration/settings/family", (FamilyService family, LiveHub hub, FamilyInput input) =>
        {
            family.SetConfiguredIds(input.UserIds);
            hub.FamilyChanged();
            return Results.NoContent();
        });

        api.MapPut("/integration/settings/exposed", (HaIntegration ha, NoteStore store, HaListsInput input) =>
        {
            var allowed = ha.ExposableNotes(store).Select(n => n.Id).ToHashSet();
            ha.SetExtraLists(input.NoteIds.Where(allowed.Contains));
            return Results.NoContent();
        });

        // Speichern und gleich prüfen; Fehler als Code für das HA-Formular (cannot_connect / invalid_auth / invalid_url)
        api.MapPut("/integration/settings/opentodo", async (HaNotes.Sync.SyncStore sync, HaNotes.Sync.OpenTodoClient ot, HaNotes.Sync.SyncConfigInput input, CancellationToken ct) =>
        {
            var url = input.Url?.Trim() ?? "";
            if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
                return Results.BadRequest(new { error = "invalid_url" });
            if (input.IntervalHours is < 1 or > 24) return Results.BadRequest(new { error = "invalid_interval" });
            sync.SetConfig(url, input.Token, input.IntervalHours, input.Enabled, null);
            var cfg = sync.Config();
            if (cfg.Url.Length == 0 || cfg.Token.Length == 0) return Results.Ok(new { version = (string?)null });
            try { return Results.Ok(new { version = await ot.VersionAsync(cfg.Connection, ct) }); }
            catch (HaNotes.Sync.OpenTodoException e) when (e.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            { return Results.BadRequest(new { error = "invalid_auth" }); }
            catch (Exception e) when (e is HaNotes.Sync.OpenTodoException or HttpRequestException or TaskCanceledException)
            { return Results.BadRequest(new { error = "cannot_connect", message = e.Message }); }
        });

        // Teilen-Menü der HA-App (Ereignis mobile_app.share): neue private Notiz für die Person, die geteilt hat
        api.MapPost("/integration/share", async (NoteStore store, FamilyService family, LiveHub hub, ShareInput input) =>
        {
            var accounts = await family.AccountsAsync();
            var user = accounts.FirstOrDefault(a => a.Id == input.UserId && a.Active);
            if (user is null) return Results.BadRequest("Unbekannter Benutzer.");
            var note = SharedNote(input);
            if (note is null) return Results.BadRequest("Nichts zum Speichern.");
            var id = store.Create(new Viewer(user.Id, true), note);
            hub.NoteChanged(id, null, await Api.AudienceAsync(store, family, id, default));
            return Results.Ok(new { id, title = note.Title });
        });

        api.MapPost("/integration/lists/{id:long}/counters/{cid:long}/count", async (HaIntegration ha, NoteStore store, FamilyService family, LiveHub hub, long id, long cid, CountInput input) =>
        {
            if (!ha.Exposed(store).Contains(id) || store.OwnerOf(id) is not { } owner) return Results.NotFound();
            if (input.Delta is < -100 or > 100 or 0) return Results.BadRequest("Ungültige Änderung.");
            var counter = store.Count(new Viewer(owner, true), id, cid, input.Delta);
            if (counter is null) return Results.NotFound();
            hub.NoteChanged(id, null, await Api.AudienceAsync(store, family, id, default));
            return Results.Ok(new { counter.Id, counter.Value });
        });

        api.MapPost("/integration/lists/{id:long}/items", async (HaIntegration ha, NoteStore store, FamilyService family, LiveHub hub, long id, IntegrationItemInput input) =>
        {
            if (!ha.ExposedLists(store).Contains(id)) return Results.NotFound();
            var text = input.Text?.Trim() ?? "";
            if (text.Length == 0) return Results.BadRequest("Text fehlt.");
            text = Amounts.WithDescription(text, input.Description);
            if (text.Length > 2000) text = text[..2000];
            var item = store.TypeOf(id) == NoteTypes.ShoppingList ? store.AddShoppingItem(id, text) : store.AddItem(id, text, false, null);
            if (item.Result != "exists") hub.NoteChanged(id, null, await Api.AudienceAsync(store, family, id, default));
            return Results.Ok(new { item.Id, item.Result });
        });

        api.MapPatch("/integration/lists/{id:long}/items/{itemId:long}", async (HaIntegration ha, NoteStore store, FamilyService family, LiveHub hub, long id, long itemId, IntegrationItemInput input) =>
        {
            if (!ha.ExposedLists(store).Contains(id)) return Results.NotFound();
            var text = input.Text?.Trim();
            if (text is { Length: 0 }) return Results.BadRequest("Text fehlt.");
            if (text is not null) text = Amounts.WithDescription(text, input.Description);
            if (!store.UpdateItem(id, itemId, text, input.Done)) return Results.NotFound();
            hub.NoteChanged(id, null, await Api.AudienceAsync(store, family, id, default));
            return Results.NoContent();
        });

        api.MapDelete("/integration/lists/{id:long}/items/{itemId:long}", async (HaIntegration ha, NoteStore store, FamilyService family, LiveHub hub, long id, long itemId) =>
        {
            if (!ha.ExposedLists(store).Contains(id)) return Results.NotFound();
            if (!store.DeleteItem(id, itemId)) return Results.NotFound();
            hub.NoteChanged(id, null, await Api.AudienceAsync(store, family, id, default));
            return Results.NoContent();
        });

        // ---- Einstellungen in HaNotes (Admins, über Ingress) ----
        api.MapGet("/ha-integration", async (HttpContext ctx, FamilyService family, NoteStore store, HaIntegration ha, MainShopping main) =>
        {
            if (!IngressAuth.User(ctx).IsAdmin) return Results.Text("Nur für Admins.", statusCode: 403);
            var v = await Api.ViewerAsync(ctx, family);
            var extra = ha.ExtraLists();
            var mainId = main.IdFor(v);
            return Results.Ok(new
            {
                lastAccess = ha.LastAccess(),
                lists = store.List(v).Where(n => !n.Archived).OrderBy(n => !NoteTypes.HasItems(n.Type)).ThenBy(n => n.Title)
                    .Select(n => new { noteId = n.Id, n.Title, n.Type, isMain = n.Id == mainId, exposed = n.Id == mainId || extra.Contains(n.Id) }),
            });
        });

        api.MapPut("/ha-integration/lists", async (HttpContext ctx, FamilyService family, NoteStore store, HaIntegration ha, HaListsInput input) =>
        {
            if (!IngressAuth.User(ctx).IsAdmin) return Results.Text("Nur für Admins.", statusCode: 403);
            var v = await Api.ViewerAsync(ctx, family);
            ha.SetExtraLists(input.NoteIds.Where(id => store.CanSee(v, id)));
            return Results.NoContent();
        });
    }
}
