using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Preview;

internal sealed class PreviewEndpoints(
    AlbumStore store,
    AlbumCatalog catalog,
    PdfThumbnailRenderer thumbnails,
    IValidator<AlbumPreviewRequest> albumPreviewValidator,
    IValidator<LibraryPreviewRequest> libraryPreviewValidator)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums/{id:int}/{format}", PreviewAsync);
        app.MapGet("/albums/doc-{key}/{format}", LibraryPreviewAsync);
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

    private async Task<IResult> LibraryPreviewAsync(string key, string format, bool? download, CancellationToken ct)
    {
        var request = new LibraryPreviewRequest(key, format, download == true);
        var validation = await libraryPreviewValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return Results.NotFound();
        }

        PreviewFormatParsing.TryParse(request.Format, out var previewFormat);
        var doc = catalog.FindLibraryDocument(request.Key);

        switch (previewFormat)
        {
            case PreviewFormat.Thumbnail:
                return doc?.Pdf is { Exists: true } thumbPdf
                    ? await RenderPdfThumbnailAsync(thumbPdf, ct)
                    : Results.NotFound();

            case PreviewFormat.Pdf:
                return doc?.Pdf is { Exists: true } pdfFile
                    ? Results.File(pdfFile.FullName, MediaTypes.Pdf, request.Download ? pdfFile.Name : null,
                        enableRangeProcessing: true)
                    : Results.NotFound();

            case PreviewFormat.Md:
                if (doc?.Markdown is not { Exists: true } mdFile)
                {
                    return Results.NotFound();
                }

                if (request.Download)
                {
                    return Results.File(mdFile.FullName, MediaTypes.Markdown, mdFile.Name);
                }

                var markdown = await File.ReadAllTextAsync(mdFile.FullName, ct);
                return Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });

            default:
                return Results.NotFound();
        }
    }

    private async Task<IResult> PreviewAsync(int id, string format, bool? download, CancellationToken ct)
    {
        var request = new AlbumPreviewRequest(id, format, download == true);
        var validation = await albumPreviewValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return Results.NotFound();
        }

        PreviewFormatParsing.TryParse(request.Format, out var previewFormat);
        var album = await store.ReadAsync(request.Id, ct);
        if (album?.Version is null || album.Name is null)
        {
            return Results.NotFound();
        }

        var name = album.Name;
        switch (previewFormat)
        {
            case PreviewFormat.Thumbnail:
                if (store.GetPreviewPagePath(request.Id, 1) is { } preview)
                {
                    return Results.File(preview, MediaTypes.Jpeg);
                }

                return store.GetPublishedPdfPath(request.Id, name) is { } thumbPdfPath
                    ? await RenderPdfThumbnailAsync(new FileInfo(thumbPdfPath), ct)
                    : Results.NotFound();

            case PreviewFormat.Pdf:
                return store.GetPublishedPdfPath(request.Id, name) is { } pdfPath
                    ? Results.File(pdfPath, MediaTypes.Pdf, request.Download ? name + FileExtensions.Pdf : null,
                        enableRangeProcessing: true)
                    : Results.NotFound();

            case PreviewFormat.Md:
                var markdown = await store.ReadPublishedMarkdownAsync(request.Id, name, ct);
                if (markdown is null)
                {
                    return Results.NotFound();
                }

                return request.Download
                    ? Results.File(Encoding.UTF8.GetBytes(markdown), MediaTypes.Markdown,
                        name + FileExtensions.Markdown)
                    : Results.Ok(new { html = MarkdownPreview.Render(markdown), markdown });

            default:
                return Results.NotFound();
        }
    }

    private async Task<IResult> RenderPdfThumbnailAsync(FileInfo pdf, CancellationToken ct)
    {
        return await thumbnails.RenderFirstPageAsync(pdf, ct) is { } path
            ? Results.File(path, MediaTypes.Jpeg)
            : Results.NotFound();
    }
}
