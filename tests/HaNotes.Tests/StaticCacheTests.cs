using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

/// <summary>Schnellstart: versionierte Dateien dauerhaft cachen, Seite selbst nie.</summary>
public class StaticCacheTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Versionierte_Dateien_sind_unveraenderlich()
    {
        var c = _app.Client(Anna);
        var page = await c.GetAsync("");
        Assert.Equal("no-cache", page.Headers.CacheControl?.ToString());
        var html = await page.Content.ReadAsStringAsync();
        Assert.DoesNotContain("{{v}}", html);
        var version = System.Text.RegularExpressions.Regex.Match(html, @"v/([^/]+)/js/app\.js").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(version));

        var js = await c.GetAsync($"v/{version}/js/app.js");
        js.EnsureSuccessStatusCode();
        Assert.Contains("immutable", js.Headers.CacheControl?.ToString());
        Assert.Contains("modulepreload", html);
        // jedes Modul vorab laden (sonst lädt der Browser es erst nach app.js → langsamer Start)
        var env = (Microsoft.AspNetCore.Hosting.IWebHostEnvironment)_app.Factory.Services.GetService(typeof(Microsoft.AspNetCore.Hosting.IWebHostEnvironment))!;
        foreach (var module in Directory.GetFiles(Path.Combine(env.WebRootPath, "js"), "*.js"))
            Assert.Contains($"v/{version}/js/{Path.GetFileName(module)}", html);

        // Alte Version (Seite war beim Update offen): liefert die aktuelle Datei, aber ohne Dauer-Cache
        var old = await c.GetAsync("v/0.0.1/js/app.js");
        old.EnsureSuccessStatusCode();
        Assert.Equal("no-cache", old.Headers.CacheControl?.ToString());
    }
}
