using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace HaNotes.Tests;

/// <summary>
/// App im Entwicklungsmodus (HANOTES_DEV_USER gesetzt → Quell-IP egal), Benutzer kommen wie bei Ingress über Header.
/// Ohne Supervisor gelten die bereits gesehenen Benutzer als HA-Benutzer.
/// </summary>
public sealed class TestApp : IDisposable
{
    public const string Anna = "u-anna", Ben = "u-ben", Clara = "u-clara", Wandtablet = "u-wandtablet";
    private readonly string _db;
    private readonly WebApplicationFactory<Program> _factory;

    /// <param name="openTodo">Nachgebauter OpenTodo-Server für Sync-Tests (ersetzt die echte HTTP-Verbindung).</param>
    public TestApp(FakeOpenTodo? openTodo = null)
    {
        _db = Path.Combine(Path.GetTempPath(), $"hanotes-test-{Guid.NewGuid():N}.db");
        Environment.SetEnvironmentVariable("HANOTES_DB", _db);
        Environment.SetEnvironmentVariable("HANOTES_DEV_USER", "Entwickler");
        Environment.SetEnvironmentVariable("SUPERVISOR_TOKEN", null);
        _factory = new WebApplicationFactory<Program>();
        if (openTodo is not null)
            _factory = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
                s.AddHttpClient<HaNotes.Sync.OpenTodoClient>().ConfigurePrimaryHttpMessageHandler(() => openTodo)));
        // Alle einmal „anmelden“, damit sie als Benutzer bekannt sind.
        foreach (var u in new[] { Anna, Ben, Clara, Wandtablet })
            Client(u).GetAsync("api/me").GetAwaiter().GetResult().EnsureSuccessStatusCode();
    }

    public WebApplicationFactory<Program> Factory => _factory;

    public HttpClient Client(string userId, bool admin = false, string? clientId = null)
    {
        var c = _factory.CreateClient();
        var name = userId[2..];
        c.DefaultRequestHeaders.Add("X-Remote-User-Id", userId);
        c.DefaultRequestHeaders.Add("X-Remote-User-Name", name);
        c.DefaultRequestHeaders.Add("X-Remote-User-Display-Name", char.ToUpper(name[0]) + name[1..]);
        if (admin) c.DefaultRequestHeaders.Add("X-Remote-User-Groups", "system-admin");
        if (clientId is not null) c.DefaultRequestHeaders.Add("X-Client-Id", clientId);
        return c;
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _db, _db + "-wal", _db + "-shm" })
            try { File.Delete(f); } catch { /* egal */ }
    }
}

public static class Http
{
    public static async Task<NoteDto> CreateAsync(this HttpClient c, object note)
    {
        var r = await c.PostAsJsonAsync("api/notes", note);
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<NoteDto>())!;
    }

    public static async Task<List<NoteDto>> NotesAsync(this HttpClient c) =>
        (await c.GetFromJsonAsync<List<NoteDto>>("api/notes"))!;
}
