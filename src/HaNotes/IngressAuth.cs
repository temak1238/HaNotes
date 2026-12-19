using System.Net;

namespace HaNotes;

public record HaUser(string Id, string Name, string DisplayName, bool IsAdmin);

/// <summary>
/// Anmeldung ausschließlich über Home-Assistant-Ingress: Der Supervisor (172.30.32.2) leitet nur
/// angemeldete Anfragen weiter und setzt dabei X-Remote-User-*. Anfragen von anderen Adressen werden
/// abgewiesen, damit niemand die Header fälschen kann.
/// </summary>
public static class IngressAuth
{
    public const string ItemKey = "HaNotes.User";
    public static readonly IPAddress SupervisorIp = IPAddress.Parse("172.30.32.2");

    public static HaUser User(HttpContext ctx) => (HaUser)ctx.Items[ItemKey]!;

    /// <param name="devUser">Nur Entwicklung: jede Quell-IP erlaubt, ohne Header gilt dieser Benutzer (als Admin).</param>
    public static HaUser? Resolve(HttpContext ctx, string? devUser, out string reason)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();

        var h = ctx.Request.Headers;
        var id = h["X-Remote-User-Id"].ToString();
        var name = h["X-Remote-User-Name"].ToString();
        var display = h["X-Remote-User-Display-Name"].ToString();
        var admin = h["X-Remote-User-Groups"].ToString()
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains("system-admin");

        if (devUser is not null)
        {
            reason = "";
            return string.IsNullOrEmpty(id)
                ? new HaUser("dev-" + devUser.ToLowerInvariant(), devUser.ToLowerInvariant(), devUser, true)
                : new HaUser(id, name, string.IsNullOrEmpty(display) ? name : display, admin);
        }

        if (ip is null || !ip.Equals(SupervisorIp))
        {
            reason = "nicht vom Supervisor";
            return null;
        }
        if (string.IsNullOrEmpty(id))
        {
            reason = "kein X-Remote-User-Id";
            return null;
        }
        reason = "";
        return new HaUser(id, name, string.IsNullOrEmpty(display) ? name : display, admin);
    }
}
