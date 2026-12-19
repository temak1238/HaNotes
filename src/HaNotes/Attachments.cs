using Dapper;

namespace HaNotes;

public sealed class AttachmentDto
{
    public long Id { get; set; }
    public long NoteId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long Size { get; set; }
    public bool HasThumb { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string Created { get; set; } = "";
    internal string Stored { get; set; } = "";
}

/// <summary>
/// Anhänge (Bilder, PDFs) einer Notiz. Die Dateien liegen unter &lt;Datenordner&gt;/attachments/&lt;Notiz&gt;/ (im Add-on
/// /data → in HA-Backups enthalten), die Datenbank kennt nur die Angaben. Vorschaubilder erzeugt der Browser beim
/// Hochladen (kein Bildverarbeitungs-Paket auf dem Server nötig). Der Dateityp wird am Inhalt erkannt, nicht am Namen.
/// </summary>
public sealed class AttachmentStore(Db db)
{
    public const long MaxSize = 25L * 1024 * 1024, MaxThumb = 1024 * 1024;
    public const int MaxPerNote = 50;

    private string Root => Path.Combine(db.DataDir, "attachments");
    private string Folder(long noteId) => Path.Combine(Root, noteId.ToString());

    /// <summary>Erlaubte Typen anhand der ersten Bytes (Magic Numbers); null = nicht erlaubt.</summary>
    public static string? Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "image/jpeg";
        if (h.Length >= 8 && h[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (h.Length >= 6 && (h[..6].SequenceEqual("GIF87a"u8) || h[..6].SequenceEqual("GIF89a"u8))) return "image/gif";
        if (h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (h.Length >= 5 && h[..5].SequenceEqual("%PDF-"u8)) return "application/pdf";
        if (h.Length >= 12 && h[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = System.Text.Encoding.ASCII.GetString(h[8..12]);
            if (brand is "heic" or "heix" or "hevc" or "heim" or "heis" or "mif1" or "msf1") return "image/heic";
        }
        return null;
    }

    public static bool IsImage(string contentType) => contentType.StartsWith("image/", StringComparison.Ordinal);

    public List<AttachmentDto> ForNote(long noteId)
    {
        using var c = db.Open();
        return c.Query<AttachmentDto>(Select + " WHERE note_id = @noteId ORDER BY position, id", new { noteId }).ToList();
    }

    public AttachmentDto? Get(long id)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<AttachmentDto>(Select + " WHERE id = @id", new { id });
    }

    internal const string Select = "SELECT id, note_id, file_name, content_type, size, has_thumb, width, height, created, stored FROM attachments";

    public string FilePath(AttachmentDto a, bool thumb = false) =>
        Path.Combine(Folder(a.NoteId), thumb ? a.Stored + ".thumb" : a.Stored);

    public int Count(long noteId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("SELECT count(*) FROM attachments WHERE note_id = @noteId", new { noteId });
    }

    /// <summary>Datei speichern. Fehlertext statt Ausnahme, damit die API ihn direkt zeigen kann.</summary>
    public async Task<(AttachmentDto? Item, string? Error)> AddAsync(long noteId, string userId, IFormFile file, IFormFile? thumb,
        int? width, int? height, CancellationToken ct)
    {
        if (file.Length == 0) return (null, "Die Datei ist leer.");
        if (file.Length > MaxSize) return (null, $"Die Datei ist zu groß (höchstens {MaxSize / 1024 / 1024} MB).");
        if (Count(noteId) >= MaxPerNote) return (null, $"Höchstens {MaxPerNote} Anhänge je Notiz.");

        var head = new byte[16];
        await using (var s = file.OpenReadStream()) _ = await s.ReadAtLeastAsync(head, head.Length, false, ct);
        var type = Sniff(head);
        if (type is null) return (null, "Nur Bilder (JPEG, PNG, WebP, GIF, HEIC) und PDFs.");

        var hasThumb = false;
        if (thumb is { Length: > 0 and <= MaxThumb } && IsImage(type))
        {
            var th = new byte[16];
            await using (var s = thumb.OpenReadStream()) _ = await s.ReadAtLeastAsync(th, th.Length, false, ct);
            hasThumb = Sniff(th) is "image/jpeg" or "image/webp" or "image/png";
        }

        var stored = Guid.NewGuid().ToString("N");
        var folder = Folder(noteId);
        Directory.CreateDirectory(folder);
        await using (var target = File.Create(Path.Combine(folder, stored))) await file.CopyToAsync(target, ct);
        if (hasThumb) await using (var t = File.Create(Path.Combine(folder, stored + ".thumb"))) await thumb!.CopyToAsync(t, ct);

        var name = Path.GetFileName(file.FileName ?? "").Trim();
        if (name.Length == 0) name = type == "application/pdf" ? "Dokument.pdf" : "Bild";
        if (name.Length > 200) name = name[^200..];
        using var c = db.Open();
        var id = c.ExecuteScalar<long>("""
            INSERT INTO attachments (note_id, file_name, content_type, size, stored, has_thumb, width, height, position, created, created_by)
            VALUES (@noteId, @name, @type, @size, @stored, @hasThumb, @width, @height,
                    coalesce((SELECT max(position) FROM attachments WHERE note_id = @noteId), 0) + 1, @t, @userId);
            UPDATE notes SET updated = @t WHERE id = @noteId;
            SELECT last_insert_rowid();
            """, new { noteId, name, type, size = file.Length, stored, hasThumb, width = Valid(width), height = Valid(height), t = Db.Now(), userId });
        return (Get(id), null);
    }

    private static int? Valid(int? v) => v is > 0 and < 100_000 ? v : null;

    public bool Delete(AttachmentDto a)
    {
        using (var c = db.Open())
        {
            if (c.Execute("DELETE FROM attachments WHERE id = @Id; UPDATE notes SET updated = @t WHERE id = @NoteId;",
                    new { a.Id, a.NoteId, t = Db.Now() }) == 0) return false;
        }
        TryDelete(FilePath(a));
        TryDelete(FilePath(a, true));
        return true;
    }

    /// <summary>Nach dem Löschen einer Notiz: alle Dateien weg (Einträge entfernt die Datenbank per CASCADE).</summary>
    public void DeleteNoteFiles(long noteId)
    {
        try { if (Directory.Exists(Folder(noteId))) Directory.Delete(Folder(noteId), true); } catch (IOException) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }
}

public static class AttachmentApi
{
    public static void MapAttachmentApi(this RouteGroupBuilder api)
    {
        api.MapPost("/notes/{id:long}/attachments", async (HttpContext ctx, FamilyService family, NoteStore store, AttachmentStore files, LiveHub hub, long id) =>
        {
            var v = await Api.ViewerAsync(ctx, family);
            if (!store.CanSee(v, id)) return Results.NotFound();
            if (!ctx.Request.HasFormContentType) return Results.BadRequest("Datei fehlt.");
            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            var file = form.Files.GetFile("file");
            if (file is null) return Results.BadRequest("Datei fehlt.");
            int? Num(string k) => int.TryParse(form[k], out var n) ? n : null;
            var (item, error) = await files.AddAsync(id, v.Id, file, form.Files.GetFile("thumb"), Num("width"), Num("height"), ctx.RequestAborted);
            if (error is not null) return Results.BadRequest(error);
            hub.NoteChanged(id, ctx.Request.Headers["X-Client-Id"].ToString(), await Api.AudienceAsync(store, family, id, ctx.RequestAborted));
            return Results.Ok(item);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AttachmentStore.MaxSize + AttachmentStore.MaxThumb + 64 * 1024));

        api.MapGet("/attachments/{aid:long}", async (HttpContext ctx, FamilyService family, NoteStore store, AttachmentStore files, long aid, bool? thumb, bool? download) =>
        {
            var a = files.Get(aid);
            if (a is null || !store.CanSee(await Api.ViewerAsync(ctx, family), a.NoteId)) return Results.NotFound();
            var useThumb = thumb == true && a.HasThumb;
            var path = files.FilePath(a, useThumb);
            if (!File.Exists(path)) return Results.NotFound();
            // Inhalt einer ID ändert sich nie → darf im Browser bleiben (privat, nur für diese Anmeldung)
            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            var type = useThumb ? "image/jpeg" : a.ContentType;
            return Results.File(path, type, fileDownloadName: download == true ? a.FileName : null, enableRangeProcessing: true);
        });

        api.MapDelete("/attachments/{aid:long}", async (HttpContext ctx, FamilyService family, NoteStore store, AttachmentStore files, LiveHub hub, long aid) =>
        {
            var a = files.Get(aid);
            var v = await Api.ViewerAsync(ctx, family);
            if (a is null || !store.CanSee(v, a.NoteId)) return Results.NotFound();
            files.Delete(a);
            hub.NoteChanged(a.NoteId, ctx.Request.Headers["X-Client-Id"].ToString(), await Api.AudienceAsync(store, family, a.NoteId, ctx.RequestAborted));
            return Results.NoContent();
        });
    }
}
