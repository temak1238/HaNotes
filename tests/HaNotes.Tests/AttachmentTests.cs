using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using static HaNotes.Tests.TestApp;

namespace HaNotes.Tests;

public class AttachmentTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 2, 3, 4, 5, 6, 7];
    private static readonly byte[] Pdf = "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n%%EOF"u8.ToArray();
    private static readonly byte[] Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray();

    private static MultipartFormDataContent Form(byte[] data, string name, byte[]? thumb = null)
    {
        var f = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        f.Add(file, "file", name);
        if (thumb is not null) f.Add(new ByteArrayContent(thumb), "thumb", "thumb.jpg");
        f.Add(new StringContent("800"), "width");
        f.Add(new StringContent("600"), "height");
        return f;
    }

    [Fact]
    public async Task Bild_und_PDF_anhaengen_lesen_loeschen()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "text", title = "Rezept" });

        var r = await c.PostAsync($"api/notes/{note.Id}/attachments", Form(Jpeg, "foto.jpg", Jpeg));
        r.EnsureSuccessStatusCode();
        var img = (await r.Content.ReadFromJsonAsync<AttachmentDto>())!;
        Assert.Equal(("image/jpeg", true, 800, "foto.jpg"), (img.ContentType, img.HasThumb, img.Width!.Value, img.FileName));
        var pdf = (await (await c.PostAsync($"api/notes/{note.Id}/attachments", Form(Pdf, "Anleitung.pdf"))).Content.ReadFromJsonAsync<AttachmentDto>())!;
        Assert.Equal("application/pdf", pdf.ContentType);

        // in der Notiz enthalten (Liste und Einzelabruf), Ablagename bleibt intern
        var loaded = (await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!;
        Assert.Equal([img.Id, pdf.Id], loaded.Attachments.Select(a => a.Id));
        Assert.DoesNotContain("stored", await c.GetStringAsync($"api/notes/{note.Id}"));
        Assert.Equal(2, (await c.GetFromJsonAsync<List<NoteDto>>("api/notes"))!.Single(n => n.Id == note.Id).Attachments.Count);

        var get = await c.GetAsync($"api/attachments/{pdf.Id}");
        Assert.Equal("application/pdf", get.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Pdf, await get.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", get.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("attachment", (await c.GetAsync($"api/attachments/{pdf.Id}?download=true")).Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("image/jpeg", (await c.GetAsync($"api/attachments/{img.Id}?thumb=true")).Content.Headers.ContentType?.MediaType);

        // private Notiz: andere sehen den Anhang nicht
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client(Ben).GetAsync($"api/attachments/{pdf.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"api/attachments/{img.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"api/attachments/{img.Id}")).StatusCode);
        Assert.Single((await c.GetFromJsonAsync<NoteDto>($"api/notes/{note.Id}"))!.Attachments);
    }

    [Fact]
    public async Task Nur_Bilder_und_PDFs()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "text", title = "x" });
        var r = await c.PostAsync($"api/notes/{note.Id}/attachments", Form(Svg, "bild.svg"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Nur Bilder", await r.Content.ReadAsStringAsync());
        // Endung „.jpg“ reicht nicht – der Inhalt zählt
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync($"api/notes/{note.Id}/attachments", Form("hallo"u8.ToArray(), "fake.jpg"))).StatusCode);
        // Vorschaubild, das kein Bild ist, wird ignoriert
        var a = (await (await c.PostAsync($"api/notes/{note.Id}/attachments", Form(Jpeg, "a.jpg", Svg))).Content.ReadFromJsonAsync<AttachmentDto>())!;
        Assert.False(a.HasThumb);
        // fremde Notiz
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Client(Ben).PostAsync($"api/notes/{note.Id}/attachments", Form(Jpeg, "a.jpg"))).StatusCode);
    }

    [Fact]
    public async Task Notiz_loeschen_entfernt_die_Dateien()
    {
        var c = _app.Client(Anna);
        var note = await c.CreateAsync(new { type = "text", title = "weg" });
        var a = (await (await c.PostAsync($"api/notes/{note.Id}/attachments", Form(Pdf, "a.pdf"))).Content.ReadFromJsonAsync<AttachmentDto>())!;
        var store = (AttachmentStore)_app.Factory.Services.GetService(typeof(AttachmentStore))!;
        var path = store.FilePath(store.Get(a.Id)!);
        Assert.True(File.Exists(path));
        (await c.DeleteAsync($"api/notes/{note.Id}")).EnsureSuccessStatusCode();
        Assert.False(File.Exists(path));
        Assert.Null(store.Get(a.Id));
    }
}
