using System.Text.Json;
using OpenCvSharp;

namespace Paperoni.ImageProcessing;

public static class PageCorners
{
    public static CropPoint[]? Detect(byte[] image)
    {
        try
        {
            var result = PdfCreator.DetectOpenCvCrop(image, new CroppingOptions());
            return result.Corners?.Select(point =>
                new CropPoint((double)point.X / result.OriginalWidth, (double)point.Y / result.OriginalHeight))
                .ToArray();
        }
        catch (OpenCVException)
        {
            return null;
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
