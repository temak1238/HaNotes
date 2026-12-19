using System.Reflection;
using HaNotes;

var opt = HaNotesOptions.FromEnvironment();

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(opt.Urls);
// Protokoll-Stufe aus der Add-on-Konfiguration (/data/options.json: log_level debug|info|warning|error)
if (HaNotesOptions.AddonLogLevel() is { } level)
{
    builder.Logging.SetMinimumLevel(level);
    builder.Logging.AddFilter("System.Net.Http.HttpClient", level > LogLevel.Information ? level : LogLevel.Warning);
}
builder.Services.AddSingleton(opt);
builder.Services.AddSingleton(new Db(opt.DbPath));
// Home-Assistant-Variante; eine eigenständige Variante (OIDC/Pocket ID) registriert hier andere Umsetzungen.
builder.Services.AddSingleton<HaClient>();
builder.Services.AddSingleton<IAuthProvider, IngressAuthProvider>();
builder.Services.AddSingleton<IUserDirectory, HaUserDirectory>();
builder.Services.AddSingleton<FamilyService>();
builder.Services.AddSingleton<NoteStore>();
builder.Services.AddSingleton<AttachmentStore>();
builder.Services.AddSingleton<CategoryStore>();
builder.Services.AddSingleton<MainShopping>();
// Sync nach OpenTodo (REST-API, täglicher Lauf + von Hand)
builder.Services.AddHttpClient<HaNotes.Sync.OpenTodoClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<HaNotes.Sync.SyncStore>();
builder.Services.AddSingleton<HaNotes.Sync.SyncService>();
builder.Services.AddHostedService<HaNotes.Sync.SyncScheduler>();
builder.Services.AddSingleton<LiveHub>();
// Komprimierung (über Ingress/Mobilfunk spürbar); HTTPS macht HA davor, intern ist es HTTP
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = ["text/html", "text/css", "text/javascript", "application/javascript", "application/json", "image/svg+xml"];
});
// HA-Erweiterung „HaNotes“ (To-do-Entitäten für Assist): Token-Zugang + Anmeldung per Supervisor-Discovery
builder.Services.AddSingleton<HaIntegration>();
builder.Services.AddHttpClient();
builder.Services.AddHostedService<HaDiscovery>();

var app = builder.Build();
app.Services.GetRequiredService<Db>().Init();
app.Logger.LogInformation("HaNotes {Version} – DB {Db}{Dev}", opt.Version, opt.DbPath, opt.DevUser is null ? "" : $" – DEV-Benutzer '{opt.DevUser}'");

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

app.Use(async (ctx, next) =>
{
    // Die HA-Erweiterung kommt direkt aus dem HA-Netz (nicht über Ingress) und weist sich per Token aus.
    if (ctx.Request.Path.StartsWithSegments(HaIntegration.PathPrefix))
    {
        if (!ctx.RequestServices.GetRequiredService<HaIntegration>().Authorized(ctx))
        {
            app.Logger.LogWarning("Integration abgewiesen: falsches/fehlendes Token (von {Ip})", ctx.Connection.RemoteIpAddress);
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        await next();
        return;
    }
    var user = ctx.RequestServices.GetRequiredService<IAuthProvider>().Resolve(ctx, out var reason);
    if (user is null)
    {
        app.Logger.LogWarning("Abgewiesen: {Reason} (von {Ip}, {Path})", reason, ctx.Connection.RemoteIpAddress, ctx.Request.Path);
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsync("Nur über Home Assistant erreichbar.");
        return;
    }
    ctx.Items[IngressAuth.ItemKey] = user;
    ctx.RequestServices.GetRequiredService<Db>().TouchUser(user);
    await next();
});

app.UseResponseCompression();

// Schnellstart: index.html nennt alle Dateien unter v/<Version>/… – die sind unveränderlich und dürfen dauerhaft
// im Cache bleiben (keine Rückfrage pro Datei über Ingress). Nach einem Update ändert sich die Adresse.
var webRoot = app.Environment.WebRootPath;
string? indexHtml = null;
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    if (path is "/" or "/index.html")
    {
        indexHtml ??= File.ReadAllText(Path.Combine(webRoot, "index.html")).Replace("{{v}}", opt.Version);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        await ctx.Response.WriteAsync(indexHtml);
        return;
    }
    var prefix = $"/v/{opt.Version}/";
    if (path.StartsWith(prefix, StringComparison.Ordinal))
    {
        ctx.Request.Path = "/" + path[prefix.Length..];
        ctx.Items["immutable"] = true;
    }
    else if (path.StartsWith("/v/", StringComparison.Ordinal))
    {
        // alte Version angefragt (z. B. Seite noch offen beim Update) → aktuelle Datei, aber nicht cachen
        var rest = path[3..];
        var slash = rest.IndexOf('/');
        if (slash > 0) ctx.Request.Path = rest[slash..];
    }
    await next();
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl =
        c.Context.Items.ContainsKey("immutable") ? "public, max-age=31536000, immutable" : "no-cache",
});

app.MapApi(opt);
// HA-Benutzerliste vorladen, damit schon die erste Seite nicht darauf wartet
app.Lifetime.ApplicationStarted.Register(() => _ = app.Services.GetRequiredService<FamilyService>().WarmUpAsync());
app.Run();

public partial class Program;

public sealed record HaNotesOptions(string DbPath, string? DevUser, string Urls, string Version)
{
    /// <summary>log_level aus /data/options.json (Add-on-Konfiguration); null außerhalb des Add-ons.</summary>
    public static LogLevel? AddonLogLevel(string path = "/data/options.json")
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("log_level", out var v)) return null;
            return v.GetString() switch
            {
                "debug" => LogLevel.Debug, "info" => LogLevel.Information, "warning" => LogLevel.Warning, "error" => LogLevel.Error, _ => null,
            };
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    public static HaNotesOptions FromEnvironment()
    {
        var db = Environment.GetEnvironmentVariable("HANOTES_DB")
                 ?? (Directory.Exists("/data") ? "/data/hanotes.db" : Path.Combine(AppContext.BaseDirectory, "hanotes-dev.db"));
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                          .InformationalVersion.Split('+')[0] ?? "?";
        return new HaNotesOptions(db, Environment.GetEnvironmentVariable("HANOTES_DEV_USER"),
            Environment.GetEnvironmentVariable("HANOTES_URLS") ?? "http://0.0.0.0:8099", version);
    }
}
