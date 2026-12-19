using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HaNotes.Sync;

public sealed record OtConnection(string BaseUrl, string Token);
public sealed record OtSection(string Id, string Name, string ProjectId, double Position = 0);
public sealed record OtProject(string Id, string Name, bool Archived, bool Aisles);
public sealed record OtTask(string Id, string Title, bool Completed, bool Deleted);

public sealed class OpenTodoException(HttpStatusCode status, string code, string message)
    : Exception($"OpenTodo {(int)status} {code}: {message}")
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>
/// Schlanker Client für die OpenTodo-REST-API (/api/v1, Bearer-Token). Nur was der Sync braucht:
/// Projekte, Abschnitte, Aufgaben anlegen/lesen/ändern, Erinnerungen. Unbekannte Felder werden ignoriert (API wächst nur).
/// </summary>
public sealed class OpenTodoClient(HttpClient http)
{
    private async Task<JsonNode?> SendAsync(OtConnection c, HttpMethod method, string path, object? body = null,
        string? idempotencyKey = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(method, c.BaseUrl.TrimEnd('/') + "/api/v1/" + path.TrimStart('/'));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Token);
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        if (body is not null)
            req.Content = new StringContent(body is JsonNode n ? n.ToJsonString() : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            string code = "http_" + (int)res.StatusCode, msg = text.Length > 300 ? text[..300] : text;
            try
            {
                var err = JsonNode.Parse(text)?["error"];
                code = err?["code"]?.GetValue<string>() ?? code;
                msg = err?["message"]?.GetValue<string>() ?? msg;
            }
            catch (JsonException) { /* kein JSON */ }
            throw new OpenTodoException(res.StatusCode, code, msg);
        }
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private static string S(JsonNode? n, string key) => n?[key]?.GetValue<string>() ?? "";
    private static bool B(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static bool Present(JsonNode? n, string key) => n?[key] is JsonValue v && v.GetValueKind() is not JsonValueKind.Null;

    /// <summary>Erreichbarkeit + Version (GET /healthz).</summary>
    public async Task<string> VersionAsync(OtConnection c, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, c.BaseUrl.TrimEnd('/') + "/healthz");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Token);
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))?["version"]?.GetValue<string>() ?? "?";
    }

    public async Task<List<OtProject>> ProjectsAsync(OtConnection c, CancellationToken ct = default)
    {
        var r = await SendAsync(c, HttpMethod.Get, "projects", ct: ct);
        return (r?["projects"]?.AsArray() ?? [])
            .Where(p => !Present(p, "deleted_at"))
            .Select(p => new OtProject(S(p, "id"), S(p, "name"), B(p, "archived"), B(p, "aisles"))).ToList();
    }

    public async Task<List<OtSection>> SectionsAsync(OtConnection c, CancellationToken ct = default)
    {
        var r = await SendAsync(c, HttpMethod.Get, "sections", ct: ct);
        return (r?["sections"]?.AsArray() ?? [])
            .Where(s => !Present(s, "deleted_at") && !Present(s, "archived_at"))
            .Select(s => new OtSection(S(s, "id"), S(s, "name"), S(s, "project_id"), s?["position"] is JsonValue pv && pv.TryGetValue<double>(out var pos) ? pos : 0)).ToList();
    }

    public async Task<OtProject> CreateProjectAsync(OtConnection c, string name, string idempotencyKey, CancellationToken ct = default)
    {
        var p = await SendAsync(c, HttpMethod.Post, "projects", new { name }, idempotencyKey, ct);
        return new OtProject(S(p, "id"), S(p, "name"), false, B(p, "aisles"));
    }

    public async Task<OtSection> CreateSectionAsync(OtConnection c, string projectId, string name, string idempotencyKey, CancellationToken ct = default)
    {
        var s = await SendAsync(c, HttpMethod.Post, "sections", new { name, project_id = projectId }, idempotencyKey, ct);
        return new OtSection(S(s, "id"), S(s, "name"), projectId, 0);
    }

    /// <summary>Abschnitt umbenennen und/oder neu einsortieren (Name und Reihenfolge kommen aus HaNotes).</summary>
    public Task UpdateSectionAsync(OtConnection c, string id, string? name, double? position, CancellationToken ct = default)
    {
        var body = new JsonObject();
        if (name is not null) body["name"] = name;
        if (position is not null) body["position"] = position;
        return SendAsync(c, HttpMethod.Patch, "sections/" + Uri.EscapeDataString(id), body, ct: ct);
    }

    /// <param name="due">Fälligkeit (Datum, optional Uhrzeit + Zeitzone) oder null.</param>
    public async Task<OtTask> CreateTaskAsync(OtConnection c, string title, string projectId, string? sectionId, string? parentId,
        (DateOnly Date, TimeOnly? Time, string? Tz)? due, string origin, string idempotencyKey, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["title"] = title,
            ["project_id"] = projectId,
            // Herkunft: unsere Eintrags-ID (zur Nachverfolgung in OpenTodo)
            ["origin"] = new JsonObject { ["kind"] = "import", ["provider"] = "hanotes", ["id"] = origin },
        };
        if (sectionId is not null) body["section_id"] = sectionId;
        if (parentId is not null) body["parent_id"] = parentId;
        if (due is { } d)
        {
            var dueNode = new JsonObject { ["date"] = d.Date.ToString("yyyy-MM-dd") };
            if (d.Time is { } t)
            {
                dueNode["time"] = t.ToString("HH:mm");
                if (!string.IsNullOrEmpty(d.Tz)) dueNode["tz"] = d.Tz;
            }
            body["due"] = dueNode;
        }
        var r = await SendAsync(c, HttpMethod.Post, "tasks", body, idempotencyKey, ct);
        return new OtTask(S(r, "id"), S(r, "title"), Present(r, "completed_at"), false);
    }

    /// <summary>Aufgabe lesen; null = gibt es nicht (mehr).</summary>
    public async Task<OtTask?> GetTaskAsync(OtConnection c, string id, CancellationToken ct = default)
    {
        try
        {
            var t = await SendAsync(c, HttpMethod.Get, "tasks/" + Uri.EscapeDataString(id), ct: ct);
            return new OtTask(S(t, "id"), S(t, "title"), Present(t, "completed_at"), Present(t, "deleted_at"));
        }
        catch (OpenTodoException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
    }

    public Task SetCompletedAsync(OtConnection c, string id, bool completed, CancellationToken ct = default) =>
        SendAsync(c, HttpMethod.Patch, "tasks/" + Uri.EscapeDataString(id),
            new JsonObject { ["completed_at"] = completed ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : null }, ct: ct);

    public Task RenameAsync(OtConnection c, string id, string title, CancellationToken ct = default) =>
        SendAsync(c, HttpMethod.Patch, "tasks/" + Uri.EscapeDataString(id), new { title }, ct: ct);

    /// <summary>Erinnerung zum Fälligkeitszeitpunkt (relativ 0 Minuten).</summary>
    public Task AddReminderAtDueAsync(OtConnection c, string taskId, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync(c, HttpMethod.Post, "reminders", new { task_id = taskId, kind = "relative", offset_minutes = 0 }, idempotencyKey, ct);
}
