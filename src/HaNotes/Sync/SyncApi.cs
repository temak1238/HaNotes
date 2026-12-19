using System.Globalization;

namespace HaNotes.Sync;

public record SyncConfigInput(string? Url, string? Token, int? IntervalHours, bool? Enabled, string? TimeZone);
public record SyncListInput(bool Enabled, string? ProjectId, string? ProjectName, bool Cleanup, int? DueDays, string? DueTime,
    Dictionary<string, string>? SectionMap);
public record SyncRunInput(long? NoteId);

/// <summary>Endpunkte für den Sync nach OpenTodo – nur für Home-Assistant-Admins (das Token verlässt den Server nie).</summary>
public static class SyncApi
{
    private static IResult Forbidden() => Results.Text("Nur für Admins.", statusCode: StatusCodes.Status403Forbidden);
    private static bool Admin(HttpContext ctx) => IngressAuth.User(ctx).IsAdmin;

    public static void MapSyncApi(this RouteGroupBuilder api)
    {
        api.MapGet("/sync", async (HttpContext ctx, FamilyService family, NoteStore store, SyncStore sync) =>
        {
            if (!Admin(ctx)) return Forbidden();
            var cfg = sync.Config();
            var v = await Api.ViewerAsync(ctx, family);
            var settings = sync.Lists().ToDictionary(l => l.NoteId);
            var lists = store.List(v).Where(n => NoteTypes.HasItems(n.Type) && !n.Archived).OrderBy(n => n.Title)
                .Select(n => new
                {
                    noteId = n.Id, n.Title, n.Type, n.GroupSetId,
                    settings = settings.GetValueOrDefault(n.Id) ?? new SyncListSettings { NoteId = n.Id },
                });
            return Results.Ok(new
            {
                url = cfg.Url, hasToken = cfg.Token.Length > 0, intervalHours = cfg.IntervalHours, enabled = cfg.Enabled, timeZone = cfg.TimeZone,
                lists, runs = sync.Runs(10),
            });
        });

        api.MapPut("/sync/config", (HttpContext ctx, SyncStore sync, SyncConfigInput input) =>
        {
            if (!Admin(ctx)) return Forbidden();
            if (input.Url is { Length: > 0 } url && !(Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
                return Results.BadRequest("Adresse bitte als https://… angeben.");
            if (input.IntervalHours is < 1 or > 24) return Results.BadRequest("Takt: 1 bis 24 Stunden.");
            if (input.TimeZone is { Length: > 0 } tz)
                try { TimeZoneInfo.FindSystemTimeZoneById(tz); } catch { return Results.BadRequest("Unbekannte Zeitzone."); }
            sync.SetConfig(input.Url, input.Token, input.IntervalHours, input.Enabled, input.TimeZone is { Length: > 0 } ? input.TimeZone : null);
            return Results.NoContent();
        });

        // Verbindung prüfen und Projekte/Abschnitte für die Auswahl liefern
        api.MapPost("/sync/test", async (HttpContext ctx, SyncStore sync, OpenTodoClient ot) =>
        {
            if (!Admin(ctx)) return Forbidden();
            var cfg = sync.Config();
            if (cfg.Url.Length == 0 || cfg.Token.Length == 0) return Results.BadRequest("Adresse und API-Token zuerst speichern.");
            try
            {
                var version = await ot.VersionAsync(cfg.Connection, ctx.RequestAborted);
                var projects = await ot.ProjectsAsync(cfg.Connection, ctx.RequestAborted);
                var sections = await ot.SectionsAsync(cfg.Connection, ctx.RequestAborted);
                return Results.Ok(new
                {
                    version,
                    projects = projects.Where(p => !p.Archived).OrderBy(p => p.Name).Select(p => new
                    {
                        p.Id, p.Name, p.Aisles,
                        sections = sections.Where(s => s.ProjectId == p.Id).Select(s => new { s.Id, s.Name }),
                    }),
                });
            }
            catch (Exception e) when (e is OpenTodoException or HttpRequestException or TaskCanceledException)
            {
                return Results.BadRequest("Keine Verbindung zu OpenTodo: " + e.Message);
            }
        });

        api.MapPut("/sync/lists/{noteId:long}", async (HttpContext ctx, FamilyService family, NoteStore store, SyncStore sync, long noteId, SyncListInput input) =>
        {
            if (!Admin(ctx)) return Forbidden();
            var v = await Api.ViewerAsync(ctx, family);
            if (!store.CanSee(v, noteId)) return Results.NotFound();
            if (!NoteTypes.HasItems(store.TypeOf(noteId))) return Results.BadRequest("Nur Listen und Einkaufslisten lassen sich übertragen.");
            if (input.DueDays is < 0 or > 365) return Results.BadRequest("Fälligkeit: 0 bis 365 Tage.");
            if (input.DueTime is { Length: > 0 } t && !TimeOnly.TryParseExact(t, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return Results.BadRequest("Uhrzeit bitte als HH:mm.");
            var old = sync.List(noteId);
            sync.SaveList(new SyncListSettings
            {
                NoteId = noteId, Enabled = input.Enabled, Cleanup = input.Cleanup,
                ProjectId = string.IsNullOrWhiteSpace(input.ProjectId) ? null : input.ProjectId.Trim(),
                ProjectName = string.IsNullOrWhiteSpace(input.ProjectName) ? null : input.ProjectName.Trim(),
                DueDays = input.DueDays, DueTime = input.DueDays is null || string.IsNullOrWhiteSpace(input.DueTime) ? null : input.DueTime,
                SectionMap = input.SectionMap ?? old?.SectionMap ?? [],
            });
            return Results.NoContent();
        });

        api.MapPost("/sync/run", async (HttpContext ctx, SyncService service, SyncRunInput? input) =>
        {
            if (!Admin(ctx)) return Forbidden();
            return Results.Ok(await service.RunAsync("von Hand", input?.NoteId, ctx.RequestAborted));
        });
    }
}
