namespace HaNotes;

/// <param name="GroupSetId">Gruppierung einer Liste: ID oder 0 = keine (Einkaufsliste: 0 = Ladenbereiche).</param>
public record NotePatch(string? Title, string? Body, string? Color, string? Type, bool? Pinned, bool? Archived, List<string>? Labels, long? GroupSetId = null);
public record SharingInput(string Visibility, List<string>? UserIds);
public record ItemInput(string? Text, bool? Done, long? AfterId, long? CategoryId, int? QtyDelta, long? ParentId, string? Amount = null);
public record CategoryInput(string? Name, string? Icon);
public record CategoryOrderInput(List<long> Ids);
public record CounterInput(string? Name);
public record CountInput(int Delta);
public record OrderInput(List<long> ItemIds, List<long?>? ParentIds);
public record FamilyInput(List<string>? UserIds);
public record MainShoppingInput(long NoteId);
public record PrefsInput(bool? ShopAreas, bool? OpenKeyboard);
public record CollapsedInput(long NoteId, long GroupId, bool Collapsed);

public static class Api
{
    private const int MaxTitle = 500, MaxBody = 100_000, MaxItem = 2_000, MaxLabels = 20, MaxLabel = 40, MaxItems = 1_000, MaxCounterName = 60, MaxCounters = 50;

    private const int MaxCollapsed = 500;
    private static readonly Lock CollapsedLock = new();
    private static string[] Collapsed(Db db, string userId) =>
        (db.GetSetting($"pref:{userId}:collapsed") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static string? Origin(HttpContext ctx) => ctx.Request.Headers["X-Client-Id"].FirstOrDefault();

    internal static async Task<Viewer> ViewerAsync(HttpContext ctx, FamilyService family)
    {
        var u = IngressAuth.User(ctx);
        return new Viewer(u.Id, await family.IsMemberAsync(u.Id, ctx.RequestAborted));
    }

    private static List<string> CleanLabels(IEnumerable<string> labels) =>
        labels.Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.Length > MaxLabel ? l[..MaxLabel] : l)
              .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxLabels).ToList();

    private static IResult Forbidden() => Results.Text("Keine Berechtigung.", statusCode: StatusCodes.Status403Forbidden);

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    public static void MapApi(this WebApplication app, HaNotesOptions opt)
    {
        var api = app.MapGroup("/api");
        HaNotes.Sync.SyncApi.MapSyncApi(api);
        api.MapAttachmentApi();
        api.MapHaIntegrationApi();

        api.MapPut("/me/prefs", (HttpContext ctx, Db db, PrefsInput input) =>
        {
            var u = IngressAuth.User(ctx);
            if (input.ShopAreas is { } areas) db.SetSetting($"pref:{u.Id}:shop_areas", areas ? "1" : "0");
            if (input.OpenKeyboard is { } kb) db.SetSetting($"pref:{u.Id}:open_keyboard", kb ? "1" : "0");
            return Results.NoContent();
        });

        // Eingeklappte Gruppen: je Person und Liste („<Notiz>:<Gruppe>“, Gruppe 0 = ohne Zuordnung)
        api.MapPut("/me/collapsed", (HttpContext ctx, Db db, CollapsedInput input) =>
        {
            var u = IngressAuth.User(ctx);
            var entry = $"{input.NoteId}:{input.GroupId}";
            lock (CollapsedLock) // schnell nacheinander getippte Gruppen dürfen sich nicht überschreiben
            {
                var list = Collapsed(db, u.Id).Where(x => x != entry).ToList();
                if (input.Collapsed) list.Add(entry);
                db.SetSetting($"pref:{u.Id}:collapsed", list.Count == 0 ? null : string.Join(',', list.TakeLast(MaxCollapsed)));
            }
            return Results.NoContent();
        });

        api.MapGet("/me", async (HttpContext ctx, FamilyService family, MainShopping main, HaIntegration ha, Db db) =>
        {
            var u = IngressAuth.User(ctx);
            return Results.Ok(new
            {
                u.Id, u.Name, u.DisplayName, u.IsAdmin,
                isFamily = await family.IsMemberAsync(u.Id, ctx.RequestAborted),
                familyConfigured = family.ConfiguredIds() is not null,
                mainShoppingId = main.IdFor(await ViewerAsync(ctx, family)),
                dev = opt.DevUser is not null,
                version = opt.Version,
                // Familie, HA-Freigaben und OpenTodo-Verbindung werden dann in HA eingestellt
                haManaged = ha.ManagedByHa(),
                // Persönliche Ansicht: Einkaufsliste nach Ladenbereichen (Standard) oder als einfache Liste
                // Tastatur beim Öffnen bestehender Notizen (Standard an; aus = nur anschauen, Tippen erst nach Antippen)
                prefs = new
                {
                    shopAreas = db.GetSetting($"pref:{u.Id}:shop_areas") != "0",
                    openKeyboard = db.GetSetting($"pref:{u.Id}:open_keyboard") != "0",
                    collapsed = Collapsed(db, u.Id),
                },
            });
        });

        // Personen für „Teilen mit …“ (Familie, ohne technische Konten)
        api.MapGet("/users", async (HttpContext ctx, FamilyService family) =>
            Results.Ok((await family.MembersAsync(ctx.RequestAborted))
                .Select(m => new { m.Id, name = string.IsNullOrEmpty(m.Name) ? m.Username : m.Name })
                .OrderBy(m => m.name)));

        api.Map("/ws", (HttpContext ctx, LiveHub hub) => hub.HandleAsync(ctx, IngressAuth.User(ctx).Id));

        // ---- Notizen ----
        api.MapGet("/notes", async (HttpContext ctx, FamilyService family, NoteStore store) =>
            Results.Ok(store.List(await ViewerAsync(ctx, family))));

        api.MapGet("/notes/{id:long}", async (HttpContext ctx, FamilyService family, NoteStore store, long id) =>
            store.Get(await ViewerAsync(ctx, family), id) is { } n ? Results.Ok(n) : Results.NotFound());

        api.MapPost("/notes", async (HttpContext ctx, FamilyService family, NoteStore store, CategoryStore cats, LiveHub hub, NewNote input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!NoteTypes.Valid(input.Type) || !NoteColors.Valid(input.Color) || !Visibilities.Valid(input.Visibility))
                return Results.BadRequest("Ungültiger Typ, Farbe oder Freigabe.");
            input.Title = Cut(input.Title.Trim(), MaxTitle);
            input.Body = Cut(input.Body, MaxBody);
            input.Items = input.Items.Where(i => !string.IsNullOrWhiteSpace(i.Text)).Take(MaxItems)
                                     .Select(i => i with { Text = Cut(i.Text.Trim(), MaxItem), CategoryId = i.CategoryId is { } cat && cats.SetOf(cat) is { } cs && cs == (input.Type == NoteTypes.ShoppingList ? cats.ShopSetId() : input.GroupSetId) ? cat : null }).ToList();
            if (input.Type != NoteTypes.List || input.GroupSetId is { } gs && cats.Set(gs) is null) input.GroupSetId = null;
            input.Counters = input.Type == NoteTypes.Counter
                ? input.Counters.Where(ct => !string.IsNullOrWhiteSpace(ct.Name)).Take(MaxCounters)
                                .Select(ct => ct with { Name = Cut(ct.Name.Trim(), MaxCounterName) }).ToList()
                : [];
            input.Labels = CleanLabels(input.Labels);
            input.ShareUserIds = await ValidShareIdsAsync(family, input.ShareUserIds, v.Id, ctx.RequestAborted);
            var id = store.Create(v, input);
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(store.Get(v, id));
        });

        api.MapPatch("/notes/{id:long}", async (HttpContext ctx, FamilyService family, NoteStore store, CategoryStore cats, LiveHub hub, long id, NotePatch p) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (p.Color is not null && !NoteColors.Valid(p.Color)) return Results.BadRequest("Ungültige Farbe.");
            if (p.Type is not null && !NoteTypes.Valid(p.Type)) return Results.BadRequest("Ungültiger Typ.");
            if (p.Type is not null && p.Type != store.TypeOf(id) && (!NoteTypes.Convertible(p.Type) || !NoteTypes.Convertible(store.TypeOf(id))))
                return Results.BadRequest("Zähler lassen sich nicht umwandeln.");

            if (p.GroupSetId is > 0 and var gsid && cats.Set(gsid) is null) return Results.BadRequest("Unbekannte Gruppierung.");
            var shared = p.Title is not null || p.Body is not null || p.Color is not null || p.Type is not null || p.GroupSetId is not null;
            if (p.Title is not null || p.Body is not null || p.Color is not null)
                store.UpdateContent(id, p.Title is null ? null : Cut(p.Title.Trim(), MaxTitle), p.Body is null ? null : Cut(p.Body, MaxBody), p.Color);
            if (p.Type is not null) store.ChangeType(id, p.Type);
            if (p.GroupSetId is not null)
            {
                var t = store.TypeOf(id);
                if (!NoteTypes.HasItems(t)) return Results.BadRequest("Gruppieren lassen sich nur Listen.");
                // Einkaufsliste: immer gruppiert – 0 heißt zurück zu den Ladenbereichen
                store.SetGroupSet(id, p.GroupSetId is > 0 ? p.GroupSetId : t == NoteTypes.ShoppingList ? cats.ShopSetId() : null);
            }
            if (p.Pinned is not null || p.Archived is not null || p.Labels is not null)
                store.SetPersonal(v, id, p.Pinned, p.Archived, p.Labels is null ? null : CleanLabels(p.Labels));

            if (shared) hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(store.Get(v, id));
        });

        api.MapPut("/notes/{id:long}/sharing", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, SharingInput s) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (store.OwnerOf(id) != v.Id) return Forbidden();
            if (!Visibilities.Valid(s.Visibility)) return Results.BadRequest("Ungültige Freigabe.");
            var before = await AudienceAsync(store, family, id, ctx.RequestAborted); // wer die Freigabe verliert, soll es merken
            store.SetSharing(id, s.Visibility, await ValidShareIdsAsync(family, s.UserIds ?? [], v.Id, ctx.RequestAborted));
            before.UnionWith(await AudienceAsync(store, family, id, ctx.RequestAborted));
            hub.NoteChanged(id, Origin(ctx), before);
            return Results.Ok(store.Get(v, id));
        });

        api.MapDelete("/notes/{id:long}", async (HttpContext ctx, FamilyService family, NoteStore store, AttachmentStore files, LiveHub hub, long id) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            var before = await AudienceAsync(store, family, id, ctx.RequestAborted);
            if (store.OwnerOf(id) == v.Id) { store.Delete(id); files.DeleteNoteFiles(id); }
            else if (!store.LeaveShare(v, id)) return Forbidden(); // Familien-Notizen kann nur der Besitzer löschen
            hub.NoteChanged(id, Origin(ctx), before);
            return Results.NoContent();
        });

        // ---- Listeneinträge ----
        api.MapPost("/notes/{id:long}/items", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, ItemInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(input.Text)) return Results.BadRequest("Text fehlt.");
            var text = Cut(input.Text.Trim(), MaxItem);
            var type = store.TypeOf(id);
            if (!NoteTypes.HasItems(type)) return Results.BadRequest("Diese Notiz hat keine Liste.");
            var item = type == NoteTypes.ShoppingList
                ? store.AddShoppingItem(id, text, input.CategoryId)
                : store.AddItem(id, text, input.Done ?? false, input.AfterId, input.CategoryId);
            if (item.Result != "exists") hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(item);
        });

        api.MapGet("/notes/{id:long}/suggestions", async (HttpContext ctx, FamilyService family, NoteStore store, long id, string? q) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            return Results.Ok(store.Suggestions(id, q ?? ""));
        });

        // Vorschlag vergessen (z. B. Tippfehler) – gilt für alle, die die Liste nutzen; erneutes Eintragen merkt ihn wieder
        api.MapDelete("/notes/{id:long}/suggestions", async (HttpContext ctx, FamilyService family, NoteStore store, long id, string text) =>
        {
            if (!store.CanSee(await ViewerAsync(ctx, family), id)) return Results.NotFound();
            store.ForgetSuggestion(id, text);
            return Results.NoContent();
        });

        api.MapPatch("/notes/{id:long}/items/{itemId:long}", async (HttpContext ctx, FamilyService family, NoteStore store, CategoryStore cats, LiveHub hub, long id, long itemId, ItemInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (input.CategoryId is > 0 and var cat && !store.CategoryAllowed(id, cat)) return Results.BadRequest("Diese Gruppe gehört nicht zur Gruppierung der Liste.");
            if (input.QtyDelta is < -100 or > 100) return Results.BadRequest("Ungültige Mengenänderung.");
            if (input.Amount is { } amount && (amount.Length > 60 || Amounts.Read(amount) is null))
                return Results.BadRequest("Menge nicht verstanden – zum Beispiel 3, 400 g oder 2 Dosen.");
            if (input.ParentId is { } parent && store.SetParent(id, itemId, parent) is { } err) return Results.BadRequest(err);
            if ((input.Text is not null || input.Done is not null || input.CategoryId is not null || input.QtyDelta is not null || input.Amount is not null)
                && !store.UpdateItem(id, itemId, input.Text is null ? null : Cut(input.Text.Trim(), MaxItem), input.Done, input.CategoryId, input.QtyDelta, input.Amount)) return Results.NotFound();
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.NoContent();
        });

        api.MapDelete("/notes/{id:long}/items/{itemId:long}", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, long itemId) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (!store.DeleteItem(id, itemId)) return Results.NotFound();
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.NoContent();
        });

        api.MapDelete("/notes/{id:long}/items/done", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (store.DeleteDoneItems(id) > 0) hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(store.Get(v, id));
        });

        api.MapPut("/notes/{id:long}/items/order", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, OrderInput o) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (store.Reorder(id, o.ItemIds, o.ParentIds) is { } err) return Results.BadRequest(err);
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.NoContent();
        });

        // ---- Gruppierungen und ihre Gruppen (gemeinsam; ändern dürfen Familienmitglieder) ----
        // /categories… = Kurzform für die Ladenbereiche, /groupsets… = alle Gruppierungen
        api.MapGet("/groupsets", (CategoryStore cats) => Results.Ok(cats.Sets()));
        api.MapGet("/categories", (CategoryStore cats) => Results.Ok(cats.List()));

        api.MapPost("/groupsets", async (HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, CategoryInput input) =>
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            var name = Cut(input.Name?.Trim() ?? "", CategoryStore.MaxName);
            if (name.Length == 0) return Results.BadRequest("Name fehlt.");
            if (cats.SetNameTaken(name)) return Results.BadRequest("Diese Gruppierung gibt es schon.");
            if (cats.Sets().Count >= CategoryStore.MaxSets) return Results.BadRequest("Zu viele Gruppierungen.");
            var set = cats.AddSet(name, Cut(input.Icon?.Trim() ?? "", CategoryStore.MaxIcon));
            hub.CategoriesChanged();
            return Results.Ok(set);
        });

        api.MapPatch("/groupsets/{sid:long}", async (HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long sid, CategoryInput input) =>
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            var name = input.Name is null ? null : Cut(input.Name.Trim(), CategoryStore.MaxName);
            if (name is { Length: 0 }) return Results.BadRequest("Name fehlt.");
            if (name is not null && cats.SetNameTaken(name, sid)) return Results.BadRequest("Diese Gruppierung gibt es schon.");
            if (!cats.UpdateSet(sid, name, input.Icon is null ? null : Cut(input.Icon.Trim(), CategoryStore.MaxIcon))) return Results.NotFound();
            hub.CategoriesChanged();
            return Results.NoContent();
        });

        api.MapDelete("/groupsets/{sid:long}", async (HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long sid) =>
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            if (cats.Set(sid) is not { } set) return Results.NotFound();
            if (set.Kind == CategoryStore.Shop) return Results.BadRequest("Die Ladenbereiche lassen sich nicht löschen.");
            cats.DeleteSet(sid);
            hub.CategoriesChanged();
            return Results.NoContent();
        });

        async Task<IResult> AddGroup(HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long sid, CategoryInput input)
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            if (cats.Set(sid) is null) return Results.NotFound();
            var name = Cut(input.Name?.Trim() ?? "", CategoryStore.MaxName);
            if (name.Length == 0) return Results.BadRequest("Name fehlt.");
            if (cats.NameTaken(sid, name)) return Results.BadRequest("Diese Gruppe gibt es schon.");
            if (cats.List(sid).Count >= CategoryStore.MaxCount) return Results.BadRequest("Zu viele Gruppen.");
            var cat = cats.Add(sid, name, Cut(input.Icon?.Trim() ?? "", CategoryStore.MaxIcon));
            hub.CategoriesChanged();
            return Results.Ok(cat);
        }
        api.MapPost("/groupsets/{sid:long}/groups", AddGroup);
        api.MapPost("/categories", (HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, CategoryInput input) =>
            AddGroup(ctx, family, cats, hub, cats.ShopSetId(), input));

        async Task<IResult> UpdateGroup(HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long cid, CategoryInput input)
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            if (cats.SetOf(cid) is not { } sid) return Results.NotFound();
            var name = input.Name is null ? null : Cut(input.Name.Trim(), CategoryStore.MaxName);
            if (name is { Length: 0 }) return Results.BadRequest("Name fehlt.");
            if (name is not null && cats.NameTaken(sid, name, cid)) return Results.BadRequest("Diese Gruppe gibt es schon.");
            cats.Update(cid, name, input.Icon is null ? null : Cut(input.Icon.Trim(), CategoryStore.MaxIcon));
            hub.CategoriesChanged();
            return Results.NoContent();
        }
        api.MapPatch("/groups/{cid:long}", UpdateGroup);
        api.MapPatch("/categories/{cid:long}", UpdateGroup);

        async Task<IResult> DeleteGroup(HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long cid)
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            if (!cats.Delete(cid)) return Results.NotFound();
            hub.CategoriesChanged();
            return Results.NoContent();
        }
        api.MapDelete("/groups/{cid:long}", DeleteGroup);
        api.MapDelete("/categories/{cid:long}", DeleteGroup);

        async Task<IResult> OrderGroups(HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, long sid, CategoryOrderInput input)
        {
            if (!(await ViewerAsync(ctx, family)).IsFamily) return Forbidden();
            cats.Reorder(sid, input.Ids);
            hub.CategoriesChanged();
            return Results.NoContent();
        }
        api.MapPut("/groupsets/{sid:long}/order", OrderGroups);
        api.MapPut("/categories/order", (HttpContext ctx, FamilyService family, CategoryStore cats, LiveHub hub, CategoryOrderInput input) =>
            OrderGroups(ctx, family, cats, hub, cats.ShopSetId(), input));
        // ---- Zähler (Strichliste) ----
        api.MapPost("/notes/{id:long}/counters", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, CounterInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (store.TypeOf(id) != NoteTypes.Counter) return Results.BadRequest("Keine Zähler-Notiz.");
            if (string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest("Name fehlt.");
            if (store.Get(v, id)!.Counters.Count >= MaxCounters) return Results.BadRequest("Zu viele Zähler.");
            var counter = store.AddCounter(id, Cut(input.Name.Trim(), MaxCounterName));
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(counter);
        });

        api.MapPatch("/notes/{id:long}/counters/{cid:long}", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, long cid, CounterInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(input.Name)) return Results.BadRequest("Name fehlt.");
            if (!store.RenameCounter(id, cid, Cut(input.Name.Trim(), MaxCounterName))) return Results.NotFound();
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.NoContent();
        });

        api.MapDelete("/notes/{id:long}/counters/{cid:long}", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, long cid) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (!store.DeleteCounter(id, cid)) return Results.NotFound();
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.NoContent();
        });

        api.MapPost("/notes/{id:long}/counters/{cid:long}/count", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id, long cid, CountInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (input.Delta is < -100 or > 100 or 0) return Results.BadRequest("Ungültige Änderung.");
            var counter = store.Count(v, id, cid, input.Delta);
            if (counter is null) return Results.NotFound();
            hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(counter);
        });

        api.MapPost("/notes/{id:long}/counters/reset", async (HttpContext ctx, FamilyService family, NoteStore store, LiveHub hub, long id) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (store.ResetCounters(v, id)) hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(store.Get(v, id));
        });

        api.MapGet("/notes/{id:long}/history", async (HttpContext ctx, FamilyService family, NoteStore store, long id) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            return Results.Ok(store.History(id));
        });

        // ---- Haupt-Einkaufsliste (🛒-Knopf, später Sprachbefehle) ----
        api.MapPost("/shopping/main", async (HttpContext ctx, FamilyService family, NoteStore store, MainShopping main, LiveHub hub) =>
        {
            var v = await ViewerAsync(ctx, family);
            var (id, created) = await main.EnsureAsync(v);
            if (created)
            {
                hub.NoteChanged(id, Origin(ctx), await AudienceAsync(store, family, id, ctx.RequestAborted));
                hub.SettingsChanged(Origin(ctx));
            }
            return Results.Ok(store.Get(v, id));
        });

        api.MapPut("/shopping/main", async (HttpContext ctx, FamilyService family, MainShopping main, LiveHub hub, MainShoppingInput input) =>
        {
            var v = await ViewerAsync(ctx, family);
            if (!v.IsFamily) return Forbidden();
            if (main.Set(v, input.NoteId) is { } err) return Results.BadRequest(err);
            hub.SettingsChanged(Origin(ctx));
            return Results.NoContent();
        });

        // ---- Einstellungen (nur HA-Admins) ----
        api.MapGet("/settings/family", async (HttpContext ctx, FamilyService family) =>
        {
            if (!IngressAuth.User(ctx).IsAdmin) return Forbidden();
            family.InvalidateCache();
            var accounts = await family.AccountsAsync(ctx.RequestAborted);
            return Results.Ok(new { configured = family.ConfiguredIds(), accounts });
        });

        api.MapPut("/settings/family", (HttpContext ctx, FamilyService family, LiveHub hub, FamilyInput input) =>
        {
            if (!IngressAuth.User(ctx).IsAdmin) return Forbidden();
            family.SetConfiguredIds(input.UserIds);
            hub.FamilyChanged();
            return Results.NoContent();
        });

        // Diagnose (nur Admins): was kommt über Ingress an?
        api.MapGet("/diag", (HttpContext ctx, Db db, LiveHub hub) =>
        {
            if (!IngressAuth.User(ctx).IsAdmin) return Forbidden();
            return Results.Ok(new
            {
                opt.Version,
                remoteIp = ctx.Connection.RemoteIpAddress?.ToString(),
                headers = ctx.Request.Headers.Where(h => h.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase))
                                             .ToDictionary(h => h.Key, h => h.Value.ToString()),
                knownUsers = db.Users(),
                liveConnections = hub.Count,
            });
        });
    }

    /// <summary>Wer die Notiz jetzt sehen darf – Empfänger der Live-Meldung.</summary>
    internal static async Task<HashSet<string>> AudienceAsync(NoteStore store, FamilyService family, long id, CancellationToken ct)
    {
        if (store.AccessOf(id) is not { } a) return [];
        var set = new HashSet<string> { a.Owner };
        if (a.Visibility == Visibilities.Family) set.UnionWith((await family.MembersAsync(ct)).Select(m => m.Id));
        else if (a.Visibility == Visibilities.Users) set.UnionWith(a.Shares);
        return set;
    }

    /// <summary>Nur Familienmitglieder (ohne den Besitzer selbst) dürfen gezielt freigegeben werden.</summary>
    private static async Task<List<string>> ValidShareIdsAsync(FamilyService family, IEnumerable<string> ids, string ownerId, CancellationToken ct)
    {
        var members = (await family.MembersAsync(ct)).Select(m => m.Id).ToHashSet();
        return ids.Where(i => i != ownerId && members.Contains(i)).Distinct().ToList();
    }
}