using System.Globalization;
using System.Text;

namespace HaNotes.Sync;

/// <summary>
/// Sync HaNotes → OpenTodo (Richtung HA → OpenTodo; nur der Erledigt-Status geht in beide Richtungen).
/// Je Liste: Projekt finden/anlegen → Erledigt abgleichen → neue offene Einträge anlegen → ggf. aufräumen.
/// Aufgeräumt wird nur, was OpenTodo bestätigt angelegt hat; Fehler einer Liste halten die anderen nicht auf.
/// </summary>
public sealed class SyncService(
    SyncStore sync, OpenTodoClient ot, NoteStore notes, CategoryStore cats, FamilyService family, LiveHub hub, ILogger<SyncService> log)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Ladenbereiche (Startnamen) → übliche Abschnittsnamen in OpenTodo-Einkaufsprojekten.</summary>
    private static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["obstundgemüse"] = ["obst", "gemüse", "obstundgemüse"],
        ["brotundbackwaren"] = ["bäckerei", "brot", "backwaren", "brotundbackwaren"],
        ["kühlregal"] = ["milchprodukteundeier", "milchprodukte", "kühlregal", "molkerei"],
        ["fleischundfisch"] = ["fleischundfisch", "fleisch", "fisch", "metzgerei", "wurst"],
        ["tiefkühl"] = ["tiefkühl", "tiefkühlkost", "tk"],
        ["vorrat"] = ["vorrat", "konserven", "trockenwaren"],
        ["getränke"] = ["getränke"],
        ["süßesundsnacks"] = ["süßigkeiten", "süßes", "snacks", "süßesundsnacks"],
        ["drogerie"] = ["körperpflege", "drogerie", "hygiene"],
        ["haushalt"] = ["haushalt", "putzmittel"],
        ["sonstiges"] = ["sonstiges"],
    };

    private static string Norm(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant().Replace("&", "und")) if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>Abschnitt im Projekt, der zu einer Gruppe passt (gleicher Name oder bekannter Gegenname), sonst null.</summary>
    public static OtSection? Suggest(string groupName, IEnumerable<OtSection> sections)
    {
        var n = Norm(groupName);
        var list = sections.ToList();
        var exact = list.FirstOrDefault(s => Norm(s.Name) == n);
        if (exact is not null) return exact;
        if (Synonyms.TryGetValue(n, out var alts))
            foreach (var alt in alts)
                if (list.FirstOrDefault(s => Norm(s.Name) == alt) is { } hit) return hit;
        return null;
    }

    public async Task<SyncRunDto> RunAsync(string trigger, long? onlyNoteId = null, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        var cfg = sync.Config();
        var runId = sync.StartRun(trigger);
        var errors = new List<string>();
        var total = new Counts();
        try
        {
            if (cfg.Url.Length == 0 || cfg.Token.Length == 0) throw new InvalidOperationException("OpenTodo-Adresse oder API-Token fehlt.");
            var conn = cfg.Connection;
            var projects = await ot.ProjectsAsync(conn, ct);
            var sections = await ot.SectionsAsync(conn, ct);
            foreach (var list in sync.Lists().Where(l => l.Enabled && (onlyNoteId is null || l.NoteId == onlyNoteId)))
            {
                var title = sync.NoteInfo(list.NoteId)?.Title ?? $"Liste {list.NoteId}";
                try
                {
                    var c = await SyncListAsync(cfg, conn, list, projects, sections, ct);
                    total.Add(c);
                    if (c.Changed) hub.NoteChanged(list.NoteId, null, await Api.AudienceAsync(notes, family, list.NoteId, ct));
                }
                catch (Exception e) when (e is OpenTodoException or HttpRequestException or TaskCanceledException or InvalidOperationException)
                {
                    log.LogWarning(e, "Sync der Liste {Note} fehlgeschlagen", list.NoteId);
                    errors.Add($"{(title.Length > 0 ? title : "Ohne Titel")}: {e.Message}");
                }
            }
        }
        catch (Exception e) when (e is OpenTodoException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            log.LogWarning(e, "Sync fehlgeschlagen");
            errors.Add(e.Message);
        }
        finally
        {
            sync.FinishRun(runId, errors.Count == 0, total.ToString(), errors);
            _lock.Release();
        }
        return sync.Runs(1)[0];
    }

    private sealed class Counts
    {
        public int Created, DoneInOt, DoneInHa, Renamed, CleanedUp, Sections;
        public bool Changed => Created + DoneInHa + CleanedUp > 0; // Änderungen in HaNotes (für die Live-Meldung)
        public void Add(Counts c) { Created += c.Created; DoneInOt += c.DoneInOt; DoneInHa += c.DoneInHa; Renamed += c.Renamed; CleanedUp += c.CleanedUp; Sections += c.Sections; }
        public override string ToString() =>
            $"{Created} übertragen, {DoneInOt} in OpenTodo erledigt/geöffnet, {DoneInHa} in HaNotes erledigt/geöffnet, {Renamed} umbenannt, {CleanedUp} aufgeräumt, {Sections} Abschnitte angepasst";
    }

    private static string TaskTitle(string noteType, SyncItemRow i) =>
        noteType == NoteTypes.ShoppingList ? Amounts.Compose(i.Qty, i.Amount, i.Text) : i.Text;

    private async Task<Counts> SyncListAsync(SyncConfig cfg, OtConnection conn, SyncListSettings list,
        List<OtProject> projects, List<OtSection> sections, CancellationToken ct)
    {
        var counts = new Counts();
        var info = sync.NoteInfo(list.NoteId) ?? throw new InvalidOperationException("Liste gibt es nicht mehr.");
        if (!NoteTypes.HasItems(info.Type)) throw new InvalidOperationException("Nur Listen und Einkaufslisten lassen sich übertragen.");

        // 1. Ziel-Projekt: gespeichert → gleichnamig → neu anlegen
        var project = projects.FirstOrDefault(p => p.Id == list.ProjectId && !p.Archived);
        if (project is null)
        {
            var name = string.IsNullOrWhiteSpace(list.ProjectName) ? (info.Title.Trim().Length > 0 ? info.Title.Trim() : "HaNotes") : list.ProjectName.Trim();
            project = projects.FirstOrDefault(p => !p.Archived && string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase))
                      ?? await ot.CreateProjectAsync(conn, name, $"hanotes-{cfg.InstallId}-project-{list.NoteId}-{Norm(name)}", ct);
            if (!projects.Contains(project)) projects.Add(project);
            list.ProjectId = project.Id;
            list.ProjectName = project.Name;
            sync.SaveList(list);
        }

        // 2. Erledigt-Status abgleichen (beide Richtungen) und Umbenennungen nachziehen
        foreach (var item in sync.Items(list.NoteId).Where(i => i.TaskId is not null))
        {
            var task = await ot.GetTaskAsync(conn, item.TaskId!, ct);
            var title = TaskTitle(info.Type, item);
            if (task is null || task.Deleted)
            {
                // In OpenTodo gelöscht → gilt als erledigt; Zuordnung lösen
                if (!item.Done) { notes.UpdateItem(list.NoteId, item.Id, null, true); counts.DoneInHa++; }
                sync.Unmap(item.Id);
                continue;
            }
            bool haChanged = item.Done != item.LastDone, otChanged = task.Completed != item.LastDone;
            var target = haChanged && otChanged ? item.Done || task.Completed : haChanged ? item.Done : task.Completed;
            if (task.Completed != target) { await ot.SetCompletedAsync(conn, task.Id, target, ct); counts.DoneInOt++; }
            if (item.Done != target) { notes.UpdateItem(list.NoteId, item.Id, null, target); counts.DoneInHa++; }
            if (item.LastTitle.Length > 0 && title != item.LastTitle && title != task.Title)
            {
                await ot.RenameAsync(conn, task.Id, title, ct);
                counts.Renamed++;
            }
            sync.Map(list.NoteId, item.Id, task.Id, target, title);
        }

        // 3. Neue offene Einträge anlegen: Oberpunkte zuerst, Unterpunkte als Unteraufgaben
        var items = sync.Items(list.NoteId);
        var taskOf = items.Where(i => i.TaskId is not null).ToDictionary(i => i.Id, i => i.TaskId!);
        // Abschnitte kommen aus HaNotes: jede Gruppe der Gruppierung (Name + Reihenfolge), auch leere
        var set = (info.GroupSetId is { } gsid ? cats.Set(gsid) : null)
                  ?? (info.Type == NoteTypes.ShoppingList ? cats.Sets().FirstOrDefault(s => s.Kind == CategoryStore.Shop) : null);
        var sectionOf = set is null ? [] : await EnsureSectionsAsync(cfg, conn, list, project.Id, set.Groups, sections, counts, ct);
        var tz = ResolveTz(cfg.TimeZone);
        (DateOnly, TimeOnly?, string?)? due = null;
        if (list.DueDays is { } days)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));
            TimeOnly? time = TimeOnly.TryParseExact(list.DueTime ?? "", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
            due = (today.AddDays(days), time, time is null ? null : tz.Id);
        }
        foreach (var item in items.Where(i => i.TaskId is null && !i.Done).OrderBy(i => i.ParentId is null ? 0 : 1).ThenBy(i => i.Position))
        {
            string? parentTask = null, sectionId = null;
            if (item.ParentId is { } p)
            {
                if (!taskOf.TryGetValue(p, out parentTask)) continue; // Oberpunkt nicht übertragen (z. B. erledigt) → Unterpunkt auch nicht
            }
            else if (item.CategoryId is { } cat) sectionOf.TryGetValue(cat, out sectionId);
            var title = TaskTitle(info.Type, item);
            var created = await ot.CreateTaskAsync(conn, title, project.Id, sectionId, parentTask, due,
                $"{cfg.InstallId}:{item.Id}", $"hanotes-{cfg.InstallId}-item-{item.Id}", ct);
            if (due is { Item2: not null })
                await ot.AddReminderAtDueAsync(conn, created.Id, $"hanotes-{cfg.InstallId}-reminder-{item.Id}", ct);
            sync.Map(list.NoteId, item.Id, created.Id, false, title);
            taskOf[item.Id] = created.Id;
            counts.Created++;
        }

        // 4. Aufräumen: übertragene Einträge aus HaNotes entfernen (Oberpunkt nimmt seine Unterpunkte mit)
        if (list.Cleanup)
        {
            foreach (var item in sync.Items(list.NoteId).Where(i => i.TaskId is not null && i.ParentId is null))
            {
                notes.DeleteItem(list.NoteId, item.Id);
                counts.CleanedUp++;
            }
        }
        return counts;
    }

    /// <summary>
    /// Abschnitte im Projekt nach den HaNotes-Gruppen ausrichten: je Gruppe ein Abschnitt (gemerkte Zuordnung →
    /// gleicher Name → passender Gegenname, sonst neu), Name und Reihenfolge aus HaNotes. Fremde Abschnitte bleiben unberührt.
    /// </summary>
    private async Task<Dictionary<long, string>> EnsureSectionsAsync(SyncConfig cfg, OtConnection conn, SyncListSettings list,
        string projectId, List<CategoryDto> groups, List<OtSection> sections, Counts counts, CancellationToken ct)
    {
        var result = new Dictionary<long, string>();
        var used = new HashSet<string>();
        var changedMap = false;
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var key = g.Id.ToString(CultureInfo.InvariantCulture);
            var free = sections.Where(s => s.ProjectId == projectId && !used.Contains(s.Id)).ToList();
            var sec = list.SectionMap.TryGetValue(key, out var mapped) ? free.FirstOrDefault(s => s.Id == mapped) : null;
            sec ??= Suggest(g.Name, free);
            if (sec is null)
            {
                sec = await ot.CreateSectionAsync(conn, projectId, g.Name, $"hanotes-{cfg.InstallId}-section-{projectId}-{g.Id}", ct);
                sections.Add(sec);
                counts.Sections++;
                await ot.UpdateSectionAsync(conn, sec.Id, null, i, ct);
            }
            else if (sec.Name != g.Name || sec.Position != i)
            {
                await ot.UpdateSectionAsync(conn, sec.Id, sec.Name != g.Name ? g.Name : null, sec.Position != i ? i : null, ct);
                counts.Sections++;
            }
            var idx = sections.FindIndex(s => s.Id == sec.Id);
            sections[idx] = sec with { Name = g.Name, Position = i };
            used.Add(sec.Id);
            result[g.Id] = sec.Id;
            if (mapped != sec.Id) { list.SectionMap[key] = sec.Id; changedMap = true; }
        }
        if (changedMap) sync.SaveList(list);
        return result;
    }

    private static TimeZoneInfo ResolveTz(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }
}

/// <summary>Startet den Lauf alle N Stunden (prüft jede Minute).</summary>
public sealed class SyncScheduler(SyncService service, SyncStore sync, ILogger<SyncScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var cfg = sync.Config();
                // Alle N Stunden seit dem letzten Lauf (auch ein Lauf von Hand zählt). Ohne Änderungen kostet ein Lauf
                // nur wenige kleine Anfragen an OpenTodo.
                if (!cfg.Ready || sync.LastRunUtc() is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(cfg.IntervalHours)) continue;
                var run = await service.RunAsync("zeitplan", ct: stoppingToken);
                log.LogInformation("Sync nach OpenTodo: {Summary}{Errors}", run.Summary, run.Errors.Count > 0 ? " – Fehler: " + string.Join("; ", run.Errors) : "");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Geplanter Sync fehlgeschlagen");
            }
        }
    }
}
