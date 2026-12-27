using System.Diagnostics;
using System.Net.Mime;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadEndpoints(AlbumWriter writer, IValidator<RawUploadRequest> validator)
{
    private const int ImageHeaderSampleBytes = 12;
    private const string MetadataFieldName = "metadata";

    public void Map(WebApplication app)
    {
        app.MapPost("/albums", UploadAsync);
        app.MapPut("/albums/{id:int}", ReplaceAsync);
    }

    private async Task<IResult> UploadAsync(HttpRequest request, CancellationToken ct)
    {
        var (upload, error) = await ReadAndParseUploadAsync(request, ct);
        if (error is not null)
        {
            return error;
        }

        var id = await writer.PublishAsync(upload!.Pages, upload.UserInstruction, upload.KeepOriginal, ct);
        return Results.Accepted(value: new { id });
    }

    private async Task<IResult> ReplaceAsync(int id, HttpRequest request, CancellationToken ct)
    {
        var (upload, error) = await ReadAndParseUploadAsync(request, ct);
        if (error is not null)
        {
            return error;
        }

        return await writer.ReplaceAsync(id, upload!.Pages, upload.UserInstruction, upload.KeepOriginal, ct) switch
        {
            ReplaceAlbumResult.Accepted => Results.Accepted(value: new { id }),
            ReplaceAlbumResult.Busy => Results.Conflict(),
            ReplaceAlbumResult.NotFound => Results.NotFound(),
            _ => throw new UnreachableException()
        };
    }

    private async Task<(ParsedUpload? Upload, IResult? Error)> ReadAndParseUploadAsync(HttpRequest request,
        CancellationToken ct)
    {
        var raw = await ReadMultipartAsync(request, ct);
        if (raw is null)
        {
            return (null, Results.BadRequest());
        }

        var validation = await validator.ValidateAsync(raw, ct);
        if (!validation.IsValid)
        {
            return (null, validation.ToBadRequest());
        }

        var pages = raw.Pages
            .Select(p => new UploadedPageInput(
                p.OpenStream,
                p.Extension ?? throw new UnreachableException(),
                p.Full,
                p.Corners))
            .ToList();

        return (new ParsedUpload(raw.UserInstruction, raw.KeepOriginal, pages), null);
    }

    private static async Task<RawUploadRequest?> ReadMultipartAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType ||
            request.GetTypedHeaders().ContentType?.MediaType.Equals(
                MediaTypeNames.Multipart.FormData, StringComparison.OrdinalIgnoreCase) != true)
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
            form = await request.ReadFormAsync(
                new FormOptions
                {
                    MultipartBodyLengthLimit = UploadLimits.MaxImageBytes,
                    ValueCountLimit = int.MaxValue
                }, ct);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (!TryParseMetadata(form[MetadataFieldName].ToString(), out var metadata))
        {
            return null;
        }

        var pageMetadata = metadata.Pages ?? [];
        var pages = new List<RawUploadPage>(form.Files.Count);
        for (var i = 0; i < form.Files.Count; i++)
        {
            var file = form.Files[i];
            var extension = await DetectImageExtensionAsync(file, ct);
            var meta = i < pageMetadata.Length ? pageMetadata[i] : null;
            pages.Add(new RawUploadPage(file.OpenReadStream, extension, meta?.Full ?? false, meta?.Corners));
        }

        return new RawUploadRequest(
            metadata.UserInstruction ?? string.Empty,
            metadata.KeepOriginal,
            pages,
            pageMetadata.Length);
    }

    private static bool TryParseMetadata(string rawJson, out UploadMetadata metadata)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            metadata = new UploadMetadata();
            return true;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<UploadMetadata>(rawJson, JsonSerializerOptions.Web);
            if (parsed is null)
            {
                metadata = new UploadMetadata();
                return false;
            }

            metadata = parsed;
            return true;
        }
        catch (JsonException)
        {
            metadata = new UploadMetadata();
            return false;
        }
    }

    private static async Task<string?> DetectImageExtensionAsync(IFormFile file, CancellationToken ct)
    {
        var headerBuffer = new byte[ImageHeaderSampleBytes];
        int read;
        await using (var stream = file.OpenReadStream())
        {
            read = await stream.ReadAtLeastAsync(headerBuffer, headerBuffer.Length, false, ct);
        }

        return FileHelpers.DetectImageExtension(read == headerBuffer.Length ? headerBuffer : headerBuffer[..read]);
    }

    private sealed record ParsedUpload(
        string UserInstruction,
        bool KeepOriginal,
        IReadOnlyList<UploadedPageInput> Pages);
}
