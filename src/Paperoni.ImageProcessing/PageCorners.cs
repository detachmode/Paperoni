using System.Text.Json;
using OpenCvSharp;

namespace Paperoni.ImageProcessing;

public static class PageCorners
{
    public static CropPoint[]? Detect(byte[] image)
    {
        return DetectPresets(image).Corners;
    }

    public static CropDetectionSet DetectPresets(byte[] image)
    {
        try
        {
            return DocumentEdgeDetector.DetectPresets(image);
        }
        catch (OpenCVException)
        {
            return new CropDetectionSet(null, null, []);
        }
    }

    public static bool IsValid(string json)
    {
        CropPoint[]? points;
        try
        {
            points = JsonSerializer.Deserialize<CropPoint[]>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return false;
        }

        return IsValidCrop(points);
    }

    public static bool IsValidCrop(CropPoint[]? points)
    {
        if (points is not { Length: 4 } || points.Any(p => p is null || p.X is < 0 or > 1 || p.Y is < 0 or > 1))
        {
            return false;
        }

        for (var i = 0; i < 4; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % 4];
            var c = points[(i + 2) % 4];
            if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) <= 0)
            {
                return false;
            }
        }

        return true;
    }

    public static CropPoint[]? Rotate90CW(CropPoint[]? points)
    {
        if (points is not { Length: 4 })
        {
            return points;
        }

        var rotated = points
            .Select(p => new CropPoint(Math.Clamp(1.0 - p.Y, 0, 1), Math.Clamp(p.X, 0, 1)))
            .ToArray();
        return [rotated[3], rotated[0], rotated[1], rotated[2]];
    }

    public static byte[]? RenderPreview(byte[] imageData, CropPoint[]? corners, bool full, int rotation,
        ImageCorrectionMode correctionMode, int maxDimension = 1200, int jpegQuality = 85)
        => PdfCreator.RenderPreview(imageData, corners, full, rotation, correctionMode, maxDimension, jpegQuality);

    public static byte[]? RenderSource(byte[] imageData, int rotation = 0, int maxDimension = 1400, int jpegQuality = 88)
        => PdfCreator.RenderSource(imageData, rotation, maxDimension, jpegQuality);
}
