using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace HaNotes.Tests;

/// <summary>Nachgebauter OpenTodo-Server (nur was der Sync nutzt) – im Testprozess, mit Idempotency-Key.</summary>
public sealed class FakeOpenTodo : HttpMessageHandler
{
    public const string Token = "ot_test";
    public sealed class Task_ { public string Id = "", Title = "", ProjectId = ""; public string? SectionId, ParentId, DueDate, DueTime, Tz; public bool Completed, Deleted; public string Key = ""; }
    public readonly List<(string Id, string Name)> Projects = [];
    public sealed class Sec(string id, string name, string projectId) { public string Id = id, Name = name, ProjectId = projectId; public double Position = 1e12; }
    public readonly List<Sec> Sections = [];
    public readonly List<Task_> Tasks = [];
    public readonly List<(string TaskId, int Offset)> Reminders = [];
    private readonly Dictionary<string, string> _idem = [];
    private int _n;
    /// <summary>Simulierter Ausfall beim Anlegen von Aufgaben.</summary>
    public bool FailTaskCreate;

    private string NewId() => $"id{++_n}";

    private static HttpResponseMessage Json(HttpStatusCode code, JsonNode? body) =>
        new(code) { Content = new StringContent(body?.ToJsonString() ?? "", Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode code, string err) =>
        Json(code, new JsonObject { ["error"] = new JsonObject { ["code"] = err, ["message"] = err } });

    private JsonObject TaskJson(Task_ t) => new()
    {
        ["id"] = t.Id, ["title"] = t.Title, ["project_id"] = t.ProjectId, ["section_id"] = t.SectionId, ["parent_id"] = t.ParentId,
        ["completed_at"] = t.Completed ? 1 : null, ["deleted_at"] = t.Deleted ? 1 : null,
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        if (req.Headers.Authorization?.Parameter != Token) return Error(HttpStatusCode.Unauthorized, "unauthorized");
        var path = req.RequestUri!.AbsolutePath;
        var body = req.Content is null ? null : JsonNode.Parse(await req.Content.ReadAsStringAsync(ct) is { Length: > 0 } s ? s : "null");
        var key = req.Headers.TryGetValues("Idempotency-Key", out var k) ? k.First() : null;
        lock (this)
        {
            if (path == "/healthz") return Json(HttpStatusCode.OK, new JsonObject { ["status"] = "ok", ["version"] = "v1.24.0-fake" });
            if (req.Method == HttpMethod.Get && path == "/api/v1/projects")
                return Json(HttpStatusCode.OK, new JsonObject { ["projects"] = new JsonArray(Projects.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["name"] = p.Name, ["archived"] = false }).ToArray()) });
            if (req.Method == HttpMethod.Get && path == "/api/v1/sections")
                return Json(HttpStatusCode.OK, new JsonObject { ["sections"] = new JsonArray(Sections.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["project_id"] = x.ProjectId, ["position"] = x.Position }).ToArray()) });

            if (req.Method == HttpMethod.Post && key is not null && _idem.TryGetValue(key, out var existingId))
            {
                // Wiederholung mit gleichem Schlüssel → gleiches Objekt, nichts Neues
                if (Tasks.FirstOrDefault(t => t.Id == existingId) is { } et) return Json(HttpStatusCode.OK, TaskJson(et));
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = existingId, ["name"] = "" });
            }
            if (req.Method == HttpMethod.Post && path == "/api/v1/projects")
            {
                var p = (NewId(), body!["name"]!.GetValue<string>());
                Projects.Add(p);
                if (key is not null) _idem[key] = p.Item1;
                return Json(HttpStatusCode.Created, new JsonObject { ["id"] = p.Item1, ["name"] = p.Item2 });
            }
            if (req.Method == HttpMethod.Post && path == "/api/v1/sections")
            {
                var x = new Sec(NewId(), body!["name"]!.GetValue<string>(), body["project_id"]!.GetValue<string>());
                Sections.Add(x);
                if (key is not null) _idem[key] = x.Id;
                return Json(HttpStatusCode.Created, new JsonObject { ["id"] = x.Id, ["name"] = x.Name, ["project_id"] = x.ProjectId });
            }
            if (req.Method == HttpMethod.Post && path == "/api/v1/tasks")
            {
                if (FailTaskCreate) return Error(HttpStatusCode.InternalServerError, "internal");
                var t = new Task_
                {
                    Id = NewId(), Title = body!["title"]!.GetValue<string>(), ProjectId = body["project_id"]!.GetValue<string>(),
                    SectionId = body["section_id"]?.GetValue<string>(), ParentId = body["parent_id"]?.GetValue<string>(),
                    DueDate = body["due"]?["date"]?.GetValue<string>(), DueTime = body["due"]?["time"]?.GetValue<string>(), Tz = body["due"]?["tz"]?.GetValue<string>(),
                    Key = key ?? "",
                };
                Tasks.Add(t);
                if (key is not null) _idem[key] = t.Id;
                return Json(HttpStatusCode.Created, TaskJson(t));
            }
            if (req.Method == HttpMethod.Post && path == "/api/v1/reminders")
            {
                Reminders.Add((body!["task_id"]!.GetValue<string>(), body["offset_minutes"]!.GetValue<int>()));
                if (key is not null) _idem[key] = NewId();
                return Json(HttpStatusCode.Created, new JsonObject { ["id"] = "r" });
            }
            if (req.Method == HttpMethod.Patch && path.StartsWith("/api/v1/sections/"))
            {
                var x = Sections.FirstOrDefault(s => s.Id == path["/api/v1/sections/".Length..]);
                if (x is null) return Error(HttpStatusCode.NotFound, "not_found");
                if (body!["name"] is { } n) x.Name = n.GetValue<string>();
                if (body["position"] is { } p) x.Position = p.GetValue<double>();
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = x.Id, ["name"] = x.Name });
            }
            if (path.StartsWith("/api/v1/tasks/"))
            {
                var t = Tasks.FirstOrDefault(x => x.Id == path["/api/v1/tasks/".Length..]);
                if (t is null) return Error(HttpStatusCode.NotFound, "not_found");
                if (req.Method == HttpMethod.Get) return Json(HttpStatusCode.OK, TaskJson(t));
                if (req.Method == HttpMethod.Patch)
                {
                    if (body!.AsObject().ContainsKey("completed_at")) t.Completed = body["completed_at"] is not null;
                    if (body["title"] is { } title) t.Title = title.GetValue<string>();
                    return Json(HttpStatusCode.OK, TaskJson(t));
                }
            }
            return Error(HttpStatusCode.NotFound, "not_found");
        }
    }
}
