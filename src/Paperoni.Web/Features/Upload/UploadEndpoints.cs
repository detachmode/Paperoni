using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadEndpoints(
    WorkingDirectory directory,
    AlbumQueue queue,
    AlbumStore store)
{
    public void Map(WebApplication app)
    {
        app.MapPost("/albums", UploadAsync);
        app.MapPost("/albums/{id:int}/redo", RedoAsync);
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
            if (!album.HasImages || !store.Retry(id, skipCrop ?? false))
            {
                return Results.Conflict();
            }

            return Results.Accepted();
        }

        if (queue.Status(id) is not null)
        {
            return Results.Conflict();
        }

        var form = await ReadAlbumAsync(request, ct);
        if (form is null || form.Files.Count == 0 || form["caption"].ToString().Length > 2000)
        {
            return Results.BadRequest();
        }

        var existingMeta = await directory.GetData<MetaData>(id, ct);
        var staging = Directory.CreateDirectory(Path.Combine(directory.BasePath, Guid.NewGuid().ToString("N")));
        try
        {
            var metadata = new MetaData
            {
                MessageId = existingMeta?.MessageId ?? id,
                ChatId = existingMeta?.ChatId ?? 0,
                ReplyMessageId = existingMeta?.ReplyMessageId,
                Date = existingMeta?.Date ?? DateTime.UtcNow,
                Caption = [form["caption"].ToString()],
                KeepOriginal = form["keepOriginal"] == "true"
            };
            if (!await StageUploadedFilesAsync(form, staging.FullName, metadata, ct))
            {
                return Results.BadRequest();
            }

            if (!await store.ReplaceAsync(id, staging, metadata, form["skipCrop"] == "on", ct))
            {
                return Results.Conflict();
            }

            return Results.Accepted(value: new { id });
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(true);
            }
        }
    }

    private static async Task<IFormCollection?> ReadAlbumAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        // Only album forms can grow with the page count. Keep a per-part size limit.
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
        {
            body.MaxRequestBodySize = null;
        }

        try
        {
            return await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = 30_000_000,
                ValueCountLimit = int.MaxValue
            }, ct);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static async Task<bool> StageUploadedFilesAsync(IFormCollection form, string stagingDir, MetaData metadata, CancellationToken ct)
    {
        foreach (var file in form.Files)
        {
            var page = 1001 + metadata.AlbumMessageIds.Count;
            if (form[$"full{metadata.AlbumMessageIds.Count}"] == "true")
            {
                await File.WriteAllTextAsync(Path.Combine(stagingDir, $"{page}.full"), "", ct);
            }

            var corners = form[$"corners{metadata.AlbumMessageIds.Count}"].ToString();
            if (corners.Length > 0)
            {
                if (!PageCorners.IsValid(corners))
                {
                    return false;
                }

                await File.WriteAllTextAsync(Path.Combine(stagingDir, $"{page}.corners.json"), corners, ct);
            }

            await using var stream = file.OpenReadStream();
            var header = new byte[8];
            if (await stream.ReadAtLeastAsync(header, header.Length, false, ct) != header.Length)
            {
                return false;
            }

            var extension = header switch
            {
                [137, 80, 78, 71, 13, 10, 26, 10] => ".png",
                [255, 216, 255, ..] => ".jpg",
                _ => null
            };
            if (extension is null)
            {
                return false;
            }

            var rotateRaw = form[$"rotate{metadata.AlbumMessageIds.Count}"].ToString();
            var rotateDegrees = 0;
            if (rotateRaw.Length > 0)
            {
                if (!int.TryParse(rotateRaw, out rotateDegrees) || rotateDegrees is not (0 or 90 or 180 or 270))
                {
                    return false;
                }
            }

            stream.Position = 0;
            var targetPath = Path.Combine(stagingDir, page + extension);
            if (rotateDegrees is 90 or 180 or 270)
            {
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct);
                var rotated = PhotoThumbnails.RotateImage(buffer.ToArray(), extension, rotateDegrees);
                if (rotated is null)
                {
                    return false;
                }

                await File.WriteAllBytesAsync(targetPath, rotated, ct);
            }
            else
            {
                await using var output = File.Create(targetPath);
                await stream.CopyToAsync(output, ct);
            }

            metadata.AlbumMessageIds.Add(page);
        }

        return true;
    }

    private async Task<IResult> UploadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return Results.BadRequest();
        }

        var form = await ReadAlbumAsync(request, ct);
        if (form is null || form.Files.Count == 0 || form["caption"].ToString().Length > 2000)
        {
            return Results.BadRequest();
        }

        var id = Random.Shared.Next(int.MinValue, 0);
        var staging = Directory.CreateDirectory(Path.Combine(directory.BasePath, Guid.NewGuid().ToString("N")));
        try
        {
            var metadata = new MetaData
            {
                MessageId = id,
                Date = DateTime.UtcNow,
                Caption = [form["caption"].ToString()],
                KeepOriginal = form["keepOriginal"] == "true"
            };
            if (!await StageUploadedFilesAsync(form, staging.FullName, metadata, ct))
            {
                return Results.BadRequest();
            }

            await store.PublishDraftAsync(staging, metadata, form["skipCrop"] == "on", ct);
            return Results.Accepted(value: new { id });
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(true);
            }
        }
    }
}
