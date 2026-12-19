using System.Text.Json;

namespace HaNotes;

/// <summary>
/// Wer gehört zur Familie? HA kennt keine Gruppen und hat auch technische Konten (Geräte, Wand-Dashboards).
/// Ein Admin legt die Familie in den Einstellungen fest; solange das nicht passiert ist, gelten alle aktiven HA-Benutzer.
/// Ohne Supervisor (lokale Entwicklung) oder bei Fehlern dienen die bereits gesehenen Benutzer als Ersatz.
/// </summary>
public sealed class FamilyService(IUserDirectory directory, Db db, ILogger<FamilyService> log)
{
    private const string Key = "family";
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<HaAccount>? _cache;
    private DateTime _cacheAt;

    public async Task<List<HaAccount>> AccountsAsync(CancellationToken ct = default)
    {
        if (_cache is not null && DateTime.UtcNow - _cacheAt < CacheTime) return _cache;
        // Veraltet, aber vorhanden: sofort antworten und im Hintergrund auffrischen (sonst wartet der Seitenstart auf HA)
        if (_cache is not null)
        {
            if (_lock.CurrentCount > 0) _ = Task.Run(() => LoadAsync(CancellationToken.None));
            return _cache;
        }
        return await LoadAsync(ct);
    }

    /// <summary>Beim Start einmal vorladen, damit schon die erste Seite nicht auf HA wartet.</summary>
    public Task WarmUpAsync() => LoadAsync(CancellationToken.None);

    private async Task<List<HaAccount>> LoadAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_cache is not null && DateTime.UtcNow - _cacheAt < CacheTime) return _cache;
            if (directory.Available)
            {
                try
                {
                    _cache = await directory.ListUsersAsync(ct);
                    _cacheAt = DateTime.UtcNow;
                    return _cache;
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "HA-Benutzerliste nicht abrufbar – nutze bekannte Benutzer");
                    if (_cache is not null) return _cache;
                }
            }
            return db.Users().Select(u => new HaAccount(u.Id, u.DisplayName, u.Name, true, false)).ToList();
        }
        finally { _lock.Release(); }
    }

    /// <summary>Konfigurierte Familien-IDs oder null (= nicht festgelegt, alle aktiven Benutzer).</summary>
    public List<string>? ConfiguredIds()
    {
        var json = db.GetSetting(Key);
        return json is null ? null : JsonSerializer.Deserialize<List<string>>(json);
    }

    public void SetConfiguredIds(List<string>? ids) =>
        db.SetSetting(Key, ids is null ? null : JsonSerializer.Serialize(ids.Distinct().ToList()));

    public async Task<List<HaAccount>> MembersAsync(CancellationToken ct = default)
    {
        var all = await AccountsAsync(ct);
        var ids = ConfiguredIds();
        return ids is null ? all.Where(a => a.Active).ToList() : all.Where(a => ids.Contains(a.Id)).ToList();
    }

    public async Task<bool> IsMemberAsync(string userId, CancellationToken ct = default)
    {
        var ids = ConfiguredIds();
        if (ids is not null) return ids.Contains(userId);
        return (await MembersAsync(ct)).Any(m => m.Id == userId);
    }

    public void InvalidateCache() => _cache = null;
}
