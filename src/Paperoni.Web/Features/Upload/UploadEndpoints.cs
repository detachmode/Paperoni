using System.Diagnostics;
using System.Net.Mime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.ImageProcessing;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadEndpoints(AlbumWriter writer)
{
    private const int MaxCaptionLength = 2000;
    private const int ImageHeaderSampleBytes = 12;

    private static class FormFields
    {
        public const string Caption = "caption";
        public const string KeepOriginal = "keepOriginal";
        public const string FullPrefix = "full";
        public const string CornersPrefix = "corners";
        public const string TrueValue = "true";
    }

    private sealed record RawPageFile(Func<Stream> OpenStream, byte[] Header);

    private sealed record ParsedUpload(
        string Caption,
        bool KeepOriginal,
        IReadOnlyList<UploadedPageInput> Pages);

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

        var id = await writer.PublishAsync(upload!.Pages, upload.Caption, upload.KeepOriginal, ct);
        return Results.Accepted(value: new { id });
    }

    private async Task<IResult> ReplaceAsync(int id, HttpRequest request, CancellationToken ct)
    {
        var (upload, error) = await ReadAndParseUploadAsync(request, ct);
        if (error is not null)
        {
            return error;
        }

        return await writer.ReplaceAsync(id, upload!.Pages, upload.Caption, upload.KeepOriginal, ct) switch
        {
            ReplaceAlbumResult.Accepted => Results.Accepted(value: new { id }),
            ReplaceAlbumResult.Busy => Results.Conflict(),
            ReplaceAlbumResult.NotFound => Results.NotFound(),
            _ => throw new UnreachableException()
        };
    }

    private static async Task<(ParsedUpload? Upload, IResult? Error)> ReadAndParseUploadAsync(HttpRequest request, CancellationToken ct)
    {
        var raw = await ReadMultipartAsync(request, ct);
        if (raw is null)
        {
            return (null, Results.BadRequest());
        }

        var (upload, errors) = ParseUpload(raw.Value.Form, raw.Value.Files);
        if (errors.Count > 0)
        {
            var firstMessage = errors.Values.SelectMany(static m => m).First();
            return (null, Results.BadRequest(new { error = firstMessage, errors }));
        }

        return (upload, null);
    }

    private static async Task<(IFormCollection Form, List<RawPageFile> Files)?> ReadMultipartAsync(HttpRequest request, CancellationToken ct)
    {
        var mediaType = request.GetTypedHeaders().ContentType?.MediaType;
        if (!request.HasFormContentType ||
            !mediaType.HasValue ||
            !mediaType.Value.Equals(MediaTypeNames.Multipart.FormData, StringComparison.OrdinalIgnoreCase))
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

        var files = new List<RawPageFile>(form.Files.Count);
        foreach (var file in form.Files)
        {
            var headerBuffer = new byte[ImageHeaderSampleBytes];
            int read;
            await using (var stream = file.OpenReadStream())
            {
                read = await stream.ReadAtLeastAsync(headerBuffer, headerBuffer.Length, throwOnEndOfStream: false, ct);
            }

            var header = read == headerBuffer.Length ? headerBuffer : headerBuffer[..read];
            files.Add(new RawPageFile(file.OpenReadStream, header));
        }

        return (form, files);
    }

    private static (ParsedUpload? Upload, Dictionary<string, string[]> Errors) ParseUpload(
        IFormCollection form,
        IReadOnlyList<RawPageFile> files)
    {
        var errors = new Dictionary<string, List<string>>();
        var caption = form[FormFields.Caption].ToString();

        if (caption.Length > MaxCaptionLength)
        {
            AddError(errors, nameof(ParsedUpload.Caption), $"Caption must be at most {MaxCaptionLength} characters.");
        }

        if (files.Count == 0)
        {
            AddError(errors, nameof(ParsedUpload.Pages), "At least one photo is required.");
        }

        var pages = new List<UploadedPageInput>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var extension = FileHelpers.DetectImageExtension(file.Header);
            if (extension is null)
            {
                AddError(errors, $"Pages[{i}].Header", "Unsupported or invalid image file.");
            }

            var corners = form[$"{FormFields.CornersPrefix}{i}"].ToString();
            if (!string.IsNullOrEmpty(corners) && !PageCorners.IsValid(corners))
            {
                AddError(errors, $"Pages[{i}].Corners", "Invalid crop corners.");
            }

            if (errors.Count == 0)
            {
                pages.Add(new UploadedPageInput(
                    file.OpenStream,
                    extension!,
                    form[$"{FormFields.FullPrefix}{i}"] == FormFields.TrueValue,
                    corners));
            }
        }

        if (errors.Count > 0)
        {
            return (null, errors.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToArray()));
        }

        return (new ParsedUpload(
            caption,
            form[FormFields.KeepOriginal] == FormFields.TrueValue,
            pages), []);
    }

    private static void AddError(Dictionary<string, List<string>> errors, string key, string message)
    {
        if (!errors.TryGetValue(key, out var list))
        {
            list = [];
            errors[key] = list;
        }

        list.Add(message);
    }
}
