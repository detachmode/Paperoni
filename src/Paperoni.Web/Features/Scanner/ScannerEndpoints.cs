using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.ImageProcessing;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Scanner;

internal sealed class ScannerEndpoints(IValidator<DetectCornersRequest> validator)
{
    public void Map(WebApplication app)
    {
        app.MapPost("/corners", DetectAsync);
    }

    private async Task<IResult> DetectAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > UploadLimits.MaxImageBytes)
        {
            return Results.BadRequest();
        }

        var capacity = request.ContentLength is > 0 ? (int)request.ContentLength.Value : 0;
        using var buffer = new MemoryStream(capacity);
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            var remaining = UploadLimits.MaxImageBytes + 1 - (int)buffer.Length;
            if (remaining <= 0)
            {
                break;
            }

            buffer.Write(chunk, 0, Math.Min(read, remaining));
        }

        var detectRequest = new DetectCornersRequest(buffer.ToArray());
        var validation = await validator.ValidateAsync(detectRequest, ct);
        if (!validation.IsValid)
        {
            return validation.ToBadRequest();
        }

        var detection = PageCorners.DetectPresets(detectRequest.ImageBytes);
        return Results.Ok(new { detection.Corners, detection.BestPreset, detection.Presets });
    }
}
