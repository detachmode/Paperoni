using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Scanner;

internal static class ScannerEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/corners", DetectAsync);
    }

    private static async Task<IResult> DetectAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is null or < 8 or > 30_000_000)
        {
            return Results.BadRequest();
        }

        var bytes = new byte[request.ContentLength.Value];
        await request.Body.ReadExactlyAsync(bytes, ct);
        var detection = PageCorners.DetectPresets(bytes);
        return Results.Ok(new { detection.Corners, detection.BestPreset, detection.Presets });
    }
}
