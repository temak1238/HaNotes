using System.Text.Json;
using Dapper;

namespace HaNotes.Sync;

/// <summary>Allgemeine Sync-Einstellungen (Admin). Das Token verlässt den Server nie.</summary>
/// <param name="IntervalHours">Automatischer Lauf alle N Stunden (1–24).</param>
public sealed record SyncConfig(string Url, string Token, int IntervalHours, bool Enabled, string TimeZone, string InstallId)
{
    public bool Ready => Enabled && Url.Length > 0 && Token.Length > 0;
    public OtConnection Connection => new(Url, Token);
}

/// <summary>Sync-Einstellungen einer Liste.</summary>
public sealed class SyncListSettings
{
    public long NoteId { get; set; }
    public bool Enabled { get; set; }
    /// <summary>Ziel-Projekt in OpenTodo; null = beim ersten Lauf ein Projekt mit dem Listentitel suchen/anlegen.</summary>
    public string? ProjectId { get; set; }
    public string? ProjectName { get; set; }
    /// <summary>Übertragene Einträge in HaNotes entfernen.</summary>
    public bool Cleanup { get; set; }
    /// <summary>Fälligkeit „heute + N Tage“; null = keine.</summary>
    public int? DueDays { get; set; }
    /// <summary>Uhrzeit HH:mm; mit Uhrzeit gibt es auch eine Erinnerung.</summary>
    public string? DueTime { get; set; }
    /// <summary>Gruppe (ID) → Abschnitt: OpenTodo-Abschnitts-ID, "" = ohne Abschnitt, "new" = gleichnamigen anlegen. Fehlt ein Eintrag: automatisch.</summary>
    public Dictionary<string, string> SectionMap { get; set; } = [];
    internal string SectionMapJson { set => SectionMap = JsonSerializer.Deserialize<Dictionary<string, string>>(value) ?? []; }
}

public sealed class SyncRunDto
{
    public long Id { get; set; }
    public string Started { get; set; } = "";
    public string? Finished { get; set; }
    public string Trigger { get; set; } = "";
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    public List<string> Errors { get; set; } = [];
    internal string ErrorsJson { set => Errors = JsonSerializer.Deserialize<List<string>>(value) ?? []; }
}

/// <summary>Eintrag einer Liste mit seiner bisherigen Zuordnung (falls schon übertragen).</summary>
public sealed class SyncItemRow
{
    public long Id { get; set; }
    public long? ParentId { get; set; }
    public string Text { get; set; } = "";
    public int Qty { get; set; } = 1;
    public string Amount { get; set; } = "";
    public bool Done { get; set; }
    public long? CategoryId { get; set; }
    public double Position { get; set; }
    public string? TaskId { get; set; }
    public bool LastDone { get; set; }
    public string LastTitle { get; set; } = "";
}

internal sealed class NoteInfoRow
{
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public long? GroupSetId { get; set; }
}

public sealed class SyncStore(Db db)
{
    private const string KUrl = "ot_url", KToken = "ot_token", KInterval = "ot_interval_hours", KEnabled = "ot_enabled", KTz = "ot_tz", KInstall = "ot_install";

    public SyncConfig Config()
    {
        var install = db.GetSetting(KInstall);
        if (install is null)
        {
            install = Guid.NewGuid().ToString("N")[..12];
            db.SetSetting(KInstall, install);
        }
        return new SyncConfig(db.GetSetting(KUrl) ?? "", db.GetSetting(KToken) ?? "", int.TryParse(db.GetSetting(KInterval), out var h) && h is >= 1 and <= 24 ? h : 2,
            db.GetSetting(KEnabled) == "1", db.GetSetting(KTz) ?? Environment.GetEnvironmentVariable("TZ") ?? "Europe/Berlin", install);
    }

    /// <param name="token">null = unverändert, "" = löschen.</param>
    public void SetConfig(string? url, string? token, int? intervalHours, bool? enabled, string? tz)
    {
        if (url is not null) db.SetSetting(KUrl, url.Trim().TrimEnd('/'));
        if (token is not null) db.SetSetting(KToken, token.Length == 0 ? null : token.Trim());
        if (intervalHours is not null) db.SetSetting(KInterval, intervalHours.Value.ToString());
        if (enabled is not null) db.SetSetting(KEnabled, enabled.Value ? "1" : "0");
        if (tz is not null) db.SetSetting(KTz, tz);
    }

    public List<SyncListSettings> Lists()
    {
        using var c = db.Open();
        return c.Query<SyncListSettings>(
                "SELECT note_id, enabled, project_id, project_name, cleanup, due_days, due_time, section_map AS section_map_json FROM sync_lists")
            .ToList();
    }

    public SyncListSettings? List(long noteId) => Lists().FirstOrDefault(l => l.NoteId == noteId);

    public void SaveList(SyncListSettings s)
    {
        using var c = db.Open();
        c.Execute("""
            INSERT INTO sync_lists (note_id, enabled, project_id, project_name, cleanup, due_days, due_time, section_map)
            VALUES (@NoteId, @Enabled, @ProjectId, @ProjectName, @Cleanup, @DueDays, @DueTime, @map)
            ON CONFLICT(note_id) DO UPDATE SET enabled = @Enabled, project_id = @ProjectId, project_name = @ProjectName,
                cleanup = @Cleanup, due_days = @DueDays, due_time = @DueTime, section_map = @map
            """, new { s.NoteId, s.Enabled, s.ProjectId, s.ProjectName, s.Cleanup, s.DueDays, s.DueTime, map = JsonSerializer.Serialize(s.SectionMap) });
    }

    public (string Type, string Title, long? GroupSetId)? NoteInfo(long noteId)
    {
        using var c = db.Open();
        var r = c.QuerySingleOrDefault<NoteInfoRow>("SELECT type, title, group_set_id FROM notes WHERE id = @noteId", new { noteId });
        return r is null ? null : (r.Type, r.Title, r.GroupSetId);
    }

    public List<SyncItemRow> Items(long noteId)
    {
        using var c = db.Open();
        return c.Query<SyncItemRow>("""
            SELECT i.id, i.parent_id, i.text, i.qty, i.amount, i.done, i.category_id, i.position,
                   m.task_id, coalesce(m.last_done, 0) AS last_done, coalesce(m.last_title, '') AS last_title
            FROM note_items i LEFT JOIN sync_items m ON m.item_id = i.id
            WHERE i.note_id = @noteId ORDER BY i.position, i.id
            """, new { noteId }).ToList();
    }

    public void Map(long noteId, long itemId, string taskId, bool done, string title)
    {
        using var c = db.Open();
        c.Execute("""
            INSERT INTO sync_items (item_id, note_id, task_id, last_done, last_title, synced_at) VALUES (@itemId, @noteId, @taskId, @done, @title, @t)
            ON CONFLICT(item_id) DO UPDATE SET task_id = @taskId, last_done = @done, last_title = @title, synced_at = @t
            """, new { itemId, noteId, taskId, done, title, t = Db.Now() });
    }

    public void Unmap(long itemId)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM sync_items WHERE item_id = @itemId", new { itemId });
    }

    public long StartRun(string trigger)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("INSERT INTO sync_runs (started, trigger) VALUES (@t, @trigger) RETURNING id", new { t = Db.Now(), trigger });
    }

    public void FinishRun(long id, bool ok, string summary, List<string> errors)
    {
        using var c = db.Open();
        c.Execute("UPDATE sync_runs SET finished = @t, ok = @ok, summary = @summary, errors = @errors WHERE id = @id",
            new { id, t = Db.Now(), ok, summary, errors = JsonSerializer.Serialize(errors) });
        c.Execute("DELETE FROM sync_runs WHERE id NOT IN (SELECT id FROM sync_runs ORDER BY id DESC LIMIT 50)");
    }

    public List<SyncRunDto> Runs(int max = 20)
    {
        using var c = db.Open();
        return c.Query<SyncRunDto>("SELECT id, started, finished, trigger, ok, summary, errors AS errors_json FROM sync_runs ORDER BY id DESC LIMIT @max", new { max }).ToList();
    }

    /// <summary>Beginn des letzten Laufs (egal ob geplant oder von Hand) in UTC, oder null.</summary>
    public DateTime? LastRunUtc()
    {
        using var c = db.Open();
        var last = c.ExecuteScalar<string?>("SELECT started FROM sync_runs ORDER BY id DESC LIMIT 1");
        return last is null ? null : DateTime.Parse(last, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
    }
}
