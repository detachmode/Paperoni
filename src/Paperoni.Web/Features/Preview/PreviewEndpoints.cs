using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Preview;

internal sealed class PreviewEndpoints(
    WorkingDirectory directory,
    AlbumStore store,
    PublishedLibrary library,
    ILogger<PreviewEndpoints> logger)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums/{id:int}/{format}", PreviewAsync);
        app.MapGet("/albums/doc-{key}/{format}", LibraryPreviewAsync);
        app.MapGet("/albums/{id:int}/pages/{page:int:min(1)}", PageAsync);
        app.MapGet("/albums/{id:int}/photos/{photo:int:min(1)}", PhotoAsync);
    }

    private readonly PdfThumbnails _thumbnails = new(Path.GetFullPath(directory.BasePath), logger);

    private async Task<IResult> PhotoAsync(int id, int photo, bool? thumb, CancellationToken ct)
    {
        var metadata = await directory.GetData<MetaData>(id, ct);
        if (metadata is null)
        {
            return Results.NotFound();
        }

        var albumDir = Path.Combine(directory.BasePath, id.ToString());
        var files = AlbumStore.ResolvePhotoFiles(albumDir, metadata);
        if (photo < 1 || photo > files.Count)
        {
            return Results.NotFound();
        }

        var source = files[photo - 1];
        if (thumb == true)
        {
            var thumbPath = Path.Combine(albumDir, "thumbs", $"{photo}_720.jpg");
            var generated = PhotoThumbnails.EnsureThumbnail(source, thumbPath);
            if (generated is not null && File.Exists(generated))
            {
                return Results.File(Path.GetFullPath(generated), "image/jpeg");
            }
        }

        var contentType = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => "image/jpeg"
        };
        return Results.File(Path.GetFullPath(source), contentType);
    }

    private async Task<IResult> PageAsync(int id, int page, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        var path = Path.Combine(directory.BasePath, id.ToString(), "preview", $"{page}.jpg");
        return album?.Version is not null && page <= album.Pages && File.Exists(path)
            ? Results.File(Path.GetFullPath(path), "image/jpeg")
            : Results.NotFound();
    }

    private async Task<IResult> LibraryPreviewAsync(string key, string format, bool? download, CancellationToken ct)
    {
        var doc = library.Scan().FirstOrDefault(d => d.Id == "doc-" + key);
        if (format == "thumbnail" && doc?.Pdf is { } pdf)
        {
            return await _thumbnails.FirstPageAsync(pdf, ct);
        }

        var file = format switch
        {
            "pdf" => doc?.Pdf,
            "md" => doc?.Markdown,
            _ => null
        };
        if (file is null)
        {
            return Results.NotFound();
        }

        if (format == "pdf")
        {
            return Results.File(file.FullName, "application/pdf", download == true ? file.Name : null,
                enableRangeProcessing: true);
        }

        if (download == true)
        {
            return Results.File(file.FullName, "text/markdown", file.Name);
        }

        var markdown = await File.ReadAllTextAsync(file.FullName, ct);
        return Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });
    }

    private async Task<IResult> PreviewAsync(int id, string format, bool? download, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        if (album?.Version is null || album.Name is null)
        {
            return Results.NotFound();
        }

        var name = album.Name;
        if (format == "thumbnail")
        {
            var folder = Path.Combine(directory.BasePath, id.ToString());
            var preview = Path.GetFullPath(Path.Combine(folder, "preview", "1.jpg"));
            return File.Exists(preview)
                ? Results.File(preview, "image/jpeg")
                : await _thumbnails.FirstPageAsync(new FileInfo(Path.Combine(folder, name + ".pdf")), ct);
        }

        if (format == "pdf")
        {
            return Results.File(Path.GetFullPath(Path.Combine(directory.BasePath, id.ToString(), name + ".pdf")),
                "application/pdf", download == true ? name + ".pdf" : null, enableRangeProcessing: true);
        }

        if (format != "md")
        {
            return Results.NotFound();
        }

        var markdown = (await directory.GetData<PublishedAlbum>(id, ct))?.Markdown ??
                       await File.ReadAllTextAsync(store.MarkdownPath(name), ct);
        return download == true
            ? Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/markdown", name + ".md")
            : Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });
    }
}
