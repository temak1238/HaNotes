namespace HaNotes;

/// <summary>
/// Wer ruft an? Die App kennt nur diese Schnittstelle; heute gibt es die Home-Assistant-Variante (Ingress-Header),
/// später eine eigenständige Variante mit OIDC (z. B. Pocket ID). Siehe docs/PLAN.md, „Eigenständige Docker-Version“.
/// </summary>
public interface IAuthProvider
{
    /// <returns>Angemeldeter Benutzer oder null (dann reason = Grund für die Ablehnung).</returns>
    HaUser? Resolve(HttpContext ctx, out string reason);
}

/// <summary>
/// Welche Konten gibt es (für „Familie“ und gezielte Freigaben)? Home Assistant liefert sie über die Core-API;
/// eigenständig kämen sie aus dem OIDC-Anbieter oder aus den bereits angemeldeten Benutzern.
/// </summary>
public interface IUserDirectory
{
    /// <summary>false = kein Verzeichnis erreichbar → FamilyService nimmt die bereits gesehenen Benutzer.</summary>
    bool Available { get; }

    Task<List<HaAccount>> ListUsersAsync(CancellationToken ct);
}

/// <summary>Home-Assistant-Add-on: Anmeldung über Ingress-Header vom Supervisor.</summary>
public sealed class IngressAuthProvider(HaNotesOptions opt) : IAuthProvider
{
    public HaUser? Resolve(HttpContext ctx, out string reason) => IngressAuth.Resolve(ctx, opt.DevUser, out reason);
}

/// <summary>Home-Assistant-Add-on: Benutzerliste über die Core-WebSocket-API (braucht SUPERVISOR_TOKEN).</summary>
public sealed class HaUserDirectory(HaClient ha) : IUserDirectory
{
    public bool Available => HaClient.Available;
    public Task<List<HaAccount>> ListUsersAsync(CancellationToken ct) => ha.ListUsersAsync(ct);
}
