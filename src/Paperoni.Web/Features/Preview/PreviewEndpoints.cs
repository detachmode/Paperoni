using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Pdf;

namespace Paperoni.Web.Features.Preview;

internal sealed class PreviewEndpoints(
    AlbumStore store,
    AlbumCatalog catalog,
    PdfThumbnailRenderer thumbnails)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums/{id:int}/thumbnail", AlbumThumbnailAsync);
        app.MapGet("/albums/{id:int}/pdf", AlbumPdfAsync);
        app.MapGet("/albums/{id:int}/md", AlbumMarkdownAsync);

        app.MapGet("/albums/doc-{key}/thumbnail", LibraryThumbnailAsync);
        app.MapGet("/albums/doc-{key}/pdf", LibraryPdf);
        app.MapGet("/albums/doc-{key}/md", LibraryMarkdownAsync);

        app.MapGet("/albums/{id:int}/pages/{page:int:min(1)}", PageAsync);
        app.MapGet("/albums/{id:int}/photos/{photo:int:min(1)}", PhotoAsync);
    }

    private async Task<IResult> PhotoAsync(int id, int photo, bool? thumb, CancellationToken ct)
    {
        var file = await store.GetPhotoFileAsync(id, photo, thumb == true, ct);
        return file is { } found
            ? Results.File(found.Path, found.ContentType)
            : Results.NotFound();
    }

    private async Task<IResult> PageAsync(int id, int page, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        if (album?.Version is null || page > album.Pages)
        {
            return Results.NotFound();
        }

        return store.GetPreviewPagePath(id, page) is { } path
            ? Results.File(path, MediaTypes.Jpeg)
            : Results.NotFound();
    }

    private async Task<IResult> LibraryThumbnailAsync(string key, CancellationToken ct)
    {
        var doc = catalog.FindLibraryDocument(key);
        return doc?.Pdf is { Exists: true } thumbPdf
            ? await RenderPdfThumbnailAsync(thumbPdf, ct)
            : Results.NotFound();
    }

    private IResult LibraryPdf(string key, bool? download)
    {
        var doc = catalog.FindLibraryDocument(key);
        return doc?.Pdf is { Exists: true } pdfFile
            ? Results.File(pdfFile.FullName, MediaTypes.Pdf, download == true ? pdfFile.Name : null,
                enableRangeProcessing: true)
            : Results.NotFound();
    }

    private async Task<IResult> LibraryMarkdownAsync(string key, bool? download, CancellationToken ct)
    {
        var doc = catalog.FindLibraryDocument(key);
        if (doc?.Markdown is not { Exists: true } mdFile)
        {
            return Results.NotFound();
        }

        if (download == true)
        {
            return Results.File(mdFile.FullName, MediaTypes.Markdown, mdFile.Name);
        }

        var markdown = await File.ReadAllTextAsync(mdFile.FullName, ct);
        return Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });
    }

    private async Task<IResult> AlbumThumbnailAsync(int id, CancellationToken ct)
    {
        if (await TryGetPublishedAlbumNameAsync(id, ct) is not { } name)
        {
            return Results.NotFound();
        }

        if (store.GetPreviewPagePath(id, 1) is { } preview)
        {
            return Results.File(preview, MediaTypes.Jpeg);
        }

        return store.GetPublishedPdfPath(id, name) is { } thumbPdfPath
            ? await RenderPdfThumbnailAsync(new FileInfo(thumbPdfPath), ct)
            : Results.NotFound();
    }

    private async Task<IResult> AlbumPdfAsync(int id, bool? download, CancellationToken ct)
    {
        if (await TryGetPublishedAlbumNameAsync(id, ct) is not { } name)
        {
            return Results.NotFound();
        }

        return store.GetPublishedPdfPath(id, name) is { } pdfPath
            ? Results.File(pdfPath, MediaTypes.Pdf, download == true ? name + FileExtensions.Pdf : null,
                enableRangeProcessing: true)
            : Results.NotFound();
    }

    private async Task<IResult> AlbumMarkdownAsync(int id, bool? download, CancellationToken ct)
    {
        if (await TryGetPublishedAlbumNameAsync(id, ct) is not { } name)
        {
            return Results.NotFound();
        }

        var markdown = await store.ReadPublishedMarkdownAsync(id, name, ct);
        if (markdown is null)
        {
            return Results.NotFound();
        }

        return download == true
            ? Results.File(Encoding.UTF8.GetBytes(markdown), MediaTypes.Markdown, name + FileExtensions.Markdown)
            : Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });
    }

    private async Task<string?> TryGetPublishedAlbumNameAsync(int id, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        return album?.Version is not null ? album.Name : null;
    }

    private async Task<IResult> RenderPdfThumbnailAsync(FileInfo pdf, CancellationToken ct)
    {
        return await thumbnails.RenderFirstPageAsync(pdf, ct) is { } path
            ? Results.File(path, MediaTypes.Jpeg)
            : Results.NotFound();
    }
}
