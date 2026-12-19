using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace HaNotes;

/// <summary>
/// Live-Abgleich: Jeder offene Client hält einen WebSocket. Bei Änderungen geht nur die Notiz-ID raus;
/// die Clients holen die Notiz selbst neu (404 = nicht mehr sichtbar). So leakt kein Inhalt an Unbefugte.
/// </summary>
public sealed class LiveHub(ILogger<LiveHub> log)
{
    private sealed record Conn(WebSocket Ws, string UserId, string ClientId, SemaphoreSlim SendLock);
    private readonly ConcurrentDictionary<Guid, Conn> _conns = new();

    public int Count => _conns.Count;

    public async Task HandleAsync(HttpContext ctx, string userId)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var key = Guid.NewGuid();
        _conns[key] = new Conn(ws, userId, ctx.Request.Query["client"].ToString(), new SemaphoreSlim(1, 1));
        try
        {
            var buf = new byte[1024];
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ctx.RequestAborted);
                if (r.MessageType == WebSocketMessageType.Close) break;
                // Clients senden nur „ping“ zum Wachhalten – nichts zu tun.
            }
            if (ws.State is WebSocketState.CloseReceived or WebSocketState.Open)
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Verbindung weg (Handy im Hintergrund o. ä.)
        }
        finally
        {
            _conns.TryRemove(key, out _);
        }
    }

    /// <param name="audience">Benutzer, die die Notiz vor oder nach der Änderung sehen dürfen.</param>
    public void NoteChanged(long noteId, string? origin, IReadOnlySet<string> audience) =>
        Broadcast(new { kind = "note", id = noteId, origin }, audience);

    public void FamilyChanged() => Broadcast(new { kind = "family" }, null);
    public void CategoriesChanged() => Broadcast(new { kind = "categories" }, null);
    public void SettingsChanged(string? origin = null) => Broadcast(new { kind = "settings", origin }, null);

    private void Broadcast(object msg, IReadOnlySet<string>? audience)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
        foreach (var (key, c) in _conns)
            if (audience is null || audience.Contains(c.UserId))
                _ = SendAsync(key, c, bytes);
    }

    private async Task SendAsync(Guid key, Conn c, byte[] bytes)
    {
        await c.SendLock.WaitAsync();
        try
        {
            if (c.Ws.State == WebSocketState.Open)
                await c.Ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Senden an {User} fehlgeschlagen", c.UserId);
            _conns.TryRemove(key, out _);
        }
        finally { c.SendLock.Release(); }
    }
}
