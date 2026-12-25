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
}
