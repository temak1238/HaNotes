using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace HaNotes;

public record HaAccount(string Id, string Name, string Username, bool Active, bool Admin);

/// <summary>Zugriff auf die HA-Core-WebSocket-API über den Supervisor-Proxy (braucht homeassistant_api: true).</summary>
public sealed class HaClient
{
    private static readonly Uri WsUri = new("ws://supervisor/core/websocket");

    public static bool Available => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN"));

    /// <summary>Alle HA-Benutzer ohne Systemkonten. Wirft bei Fehlern.</summary>
    public async Task<List<HaAccount>> ListUsersAsync(CancellationToken ct)
    {
        var token = Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN")
                    ?? throw new InvalidOperationException("kein SUPERVISOR_TOKEN (läuft nicht als Add-on)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(WsUri, timeout.Token);

        await ReceiveAsync(ws, timeout.Token); // auth_required
        await SendAsync(ws, new JsonObject { ["type"] = "auth", ["access_token"] = token }, timeout.Token);
        var auth = await ReceiveAsync(ws, timeout.Token);
        if (auth?["type"]?.GetValue<string>() != "auth_ok")
            throw new InvalidOperationException("Anmeldung an HA fehlgeschlagen: " + auth?.ToJsonString());

        await SendAsync(ws, new JsonObject { ["id"] = 1, ["type"] = "config/auth/list" }, timeout.Token);
        var res = await ReceiveAsync(ws, timeout.Token);
        if (res?["success"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("config/auth/list: " + (res?["error"]?.ToJsonString() ?? "keine Antwort"));

        var users = res["result"]!.AsArray()
            .Where(u => u?["system_generated"]?.GetValue<bool>() != true)
            .Select(u => new HaAccount(
                u!["id"]!.GetValue<string>(),
                u["name"]?.GetValue<string>() ?? "",
                u["username"]?.GetValue<string>() ?? "",
                u["is_active"]?.GetValue<bool>() ?? true,
                u["group_ids"]?.AsArray().Any(g => g?.GetValue<string>() == "system-admin") ?? false))
            .ToList();
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { /* egal */ }
        return users;
    }

    private static Task SendAsync(ClientWebSocket ws, JsonObject msg, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(msg.ToJsonString()), WebSocketMessageType.Text, true, ct);

    private static async Task<JsonNode?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        WebSocketReceiveResult r;
        do
        {
            r = await ws.ReceiveAsync(buf, ct);
            ms.Write(buf, 0, r.Count);
        } while (!r.EndOfMessage);
        return JsonNode.Parse(ms.ToArray());
    }
}
