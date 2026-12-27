using System.Globalization;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadEndpoints(
    AlbumStore store,
    IValidator<UploadAlbumRequest> validator)
{
    public void Map(WebApplication app)
    {
        app.MapPost("/albums", UploadAsync);
        app.MapPost("/albums/{id:int}/redo", RedoAsync);
    }

    private async Task<IResult> UploadAsync(HttpRequest request, CancellationToken ct)
    {
        var formRequest = await ReadAlbumFormAsync(request, ct);
        if (formRequest is null)
        {
            return Results.BadRequest();
        }

        var validation = await validator.ValidateAsync(formRequest, ct);
        if (!validation.IsValid)
        {
            return validation.ToBadRequest();
        }

        var pages = MapValidatedPages(formRequest.Pages);
        var id = await store.StageAndPublishAsync(pages, formRequest.Caption, formRequest.KeepOriginal, formRequest.SkipCrop, ct);
        return id is int albumId ? Results.Accepted(value: new { id = albumId }) : Results.BadRequest();
    }

    private async Task<IResult> RedoAsync(int id, HttpRequest request, bool? skipCrop, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        if (album is null)
        {
            return Results.NotFound();
        }

        if (!request.HasFormContentType)
        {
            return album.HasImages && store.Retry(id, skipCrop ?? false)
                ? Results.Accepted()
                : Results.Conflict();
        }

        var formRequest = await ReadAlbumFormAsync(request, ct);
        if (formRequest is null)
        {
            return Results.BadRequest();
        }

        var validation = await validator.ValidateAsync(formRequest, ct);
        if (!validation.IsValid)
        {
            return validation.ToBadRequest();
        }

        var pages = MapValidatedPages(formRequest.Pages);
        return await store.StageAndReplaceAsync(id, pages, formRequest.Caption, formRequest.KeepOriginal, formRequest.SkipCrop, ct) switch
        {
            ReplaceAlbumResult.Accepted => Results.Accepted(value: new { id }),
            ReplaceAlbumResult.Busy => Results.Conflict(),
            ReplaceAlbumResult.NotFound => Results.NotFound(),
            _ => Results.BadRequest()
        };
    }

    private static async Task<UploadAlbumRequest?> ReadAlbumFormAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType ||
            request.ContentType?.StartsWith(MediaTypes.MultipartFormData, StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        // Only album forms can grow with the page count. Keep a per-part size limit.
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
        {
            body.MaxRequestBodySize = null;
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = UploadLimits.MaxImageBytes,
                ValueCountLimit = int.MaxValue
            }, ct);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var pages = new List<UploadAlbumPage>(form.Files.Count);
        for (var i = 0; i < form.Files.Count; i++)
        {
            var file = form.Files[i];
            var headerBuffer = new byte[UploadLimits.ImageHeaderSampleBytes];
            int read;
            await using (var stream = file.OpenReadStream())
            {
                read = await stream.ReadAtLeastAsync(headerBuffer, headerBuffer.Length, throwOnEndOfStream: false, ct);
            }

            var header = read == headerBuffer.Length ? headerBuffer : headerBuffer[..read];
            pages.Add(new UploadAlbumPage(
                file.OpenReadStream,
                header,
                form[$"{UploadFormFields.FullPrefix}{i}"] == UploadFormFields.TrueValue,
                form[$"{UploadFormFields.CornersPrefix}{i}"].ToString(),
                form[$"{UploadFormFields.RotatePrefix}{i}"].ToString()));
        }

        return new UploadAlbumRequest(
            form[UploadFormFields.Caption].ToString(),
            form[UploadFormFields.KeepOriginal] == UploadFormFields.TrueValue,
            form[UploadFormFields.SkipCrop] == UploadFormFields.OnValue,
            pages);
    }

    private static List<UploadedPageInput> MapValidatedPages(IReadOnlyList<UploadAlbumPage> pages) =>
        pages.Select(p => new UploadedPageInput(
            p.OpenStream,
            FileHelpers.DetectImageExtension(p.Header)!,
            p.Full,
            p.Corners,
            string.IsNullOrEmpty(p.RawRotation)
                ? PageRotation.None
                : (PageRotation)int.Parse(p.RawRotation, CultureInfo.InvariantCulture)))
            .ToList();
}
