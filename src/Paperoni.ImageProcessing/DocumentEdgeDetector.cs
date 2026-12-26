using OpenCvSharp;

namespace Paperoni.ImageProcessing;

public sealed record CropPresetCandidate(
    string Id,
    string Label,
    CropPoint[]? Corners,
    double Score,
    int CropPercent,
    bool Recommended);

public sealed record CropDetectionSet(
    CropPoint[]? Corners,
    string? BestPreset,
    IReadOnlyList<CropPresetCandidate> Presets);

internal static partial class DocumentEdgeDetector
{
    private const double MinimumAutomaticScore = 0.70;
    private const int TargetLongSide = 1000;

    internal sealed record PresetResult(
        string Id,
        string Label,
        Point2f[]? PixelCorners,
        double Score,
        double AreaRatio,
        double EdgeMargin,
        double Rectangularity,
        double AspectPlausibility,
        string Reason);

    internal static (int Width, int Height, List<PresetResult> Presets, PresetResult? Best) Analyze(byte[] imageData)
    {
        using var src = Cv2.ImDecode(imageData, ImreadModes.Color);
        if (src.Empty())
        {
            return (0, 0, [], null);
        }

        var originalWidth = src.Width;
        var originalHeight = src.Height;

        using var small = ResizeForDetection(src);
        var scaleX = (double)originalWidth / small.Width;
        var scaleY = (double)originalHeight / small.Height;

        using var lab = new Mat();
        Cv2.CvtColor(small, lab, ColorConversionCodes.BGR2Lab);
        using var light = lab.ExtractChannel(0);
        var lines = new PageEvidence(light).FindLines(scaleX, scaleY);
        var best = lines.Score >= MinimumAutomaticScore ? lines : null;
        return (originalWidth, originalHeight, [lines], best);
    }

    internal static OpenCvDetectionResult DetectBest(byte[] imageData, CroppingOptions options)
    {
        var (width, height, _, best) = Analyze(imageData);
        if (width == 0 || height == 0)
        {
            return OpenCvDetectionResult.None(width, height, "Unable to decode image");
        }

        if (best?.PixelCorners is null)
        {
            return OpenCvDetectionResult.None(width, height, "No reliable document boundary found");
        }

        var confidence = best.Score >= options.HighConfidenceThreshold
            ? CropDetectionConfidence.High
            : best.Score >= options.MediumConfidenceThreshold
                ? CropDetectionConfidence.Medium
                : CropDetectionConfidence.Low;

        return new OpenCvDetectionResult(
            width,
            height,
            best.PixelCorners,
            confidence,
            best.Score,
            best.AreaRatio,
            best.EdgeMargin,
            best.Rectangularity,
            best.AspectPlausibility,
            $"Detected via {best.Label} preset");
    }

    internal static CropDetectionSet DetectPresets(byte[] imageData)
    {
        var (width, height, presets, best) = Analyze(imageData);
        if (width == 0 || height == 0)
        {
            return new CropDetectionSet(null, null, []);
        }

        var items = presets.Select(p =>
        {
            CropPoint[]? normalized = p.PixelCorners?.Select(pt => new CropPoint(
                Math.Clamp((double)pt.X / width, 0, 1),
                Math.Clamp((double)pt.Y / height, 0, 1))).ToArray();
            var cropPct = p.PixelCorners is not null
                ? Math.Clamp((int)Math.Round((1.0 - p.AreaRatio) * 100), 0, 99)
                : 0;
            return new CropPresetCandidate(
                p.Id,
                p.Label,
                normalized,
                Math.Round(p.Score, 3),
                cropPct,
                best is not null && p.Id == best.Id);
        }).ToList();

        var bestItem = items.FirstOrDefault(i => i.Recommended);
        return new CropDetectionSet(bestItem?.Corners, bestItem?.Id, items);
    }

    private static double AspectPlausibility(Size size)
    {
        var ratio = Math.Min(size.Width, size.Height) / (double)Math.Max(size.Width, size.Height);
        return ratio is >= 0.56 and <= 0.85 ? 1.0 : ratio is >= 0.42 and <= 0.96 ? 0.78 : 0.45;
    }

    private static Mat ResizeForDetection(Mat src)
    {
        var maxSide = Math.Max(src.Width, src.Height);
        if (maxSide <= TargetLongSide)
        {
            return src.Clone();
        }

        var scale = (double)TargetLongSide / maxSide;
        var resized = new Mat();
        Cv2.Resize(src, resized, new Size((int)Math.Round(src.Width * scale), (int)Math.Round(src.Height * scale)),
            interpolation: InterpolationFlags.Area);
        return resized;
    }

    private static bool IsConvexQuad(Point2f[] pts)
    {
        for (var i = 0; i < 4; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % 4];
            var c = pts[(i + 2) % 4];
            if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) <= 0)
            {
                return false;
            }
        }
        return true;
    }

    private static double PolygonArea(Point2f[] corners)
    {
        var area = 0.0;
        for (var i = 0; i < corners.Length; i++)
        {
            var j = (i + 1) % corners.Length;
            area += corners[i].X * corners[j].Y - corners[j].X * corners[i].Y;
        }
        return Math.Abs(area) / 2.0;
    }

    private static double ComputeRectangularity(Point2f[] corners)
    {
        var totalDeviation = 0.0;
        for (var i = 0; i < 4; i++)
        {
            var prev = corners[(i + 3) % 4];
            var curr = corners[i];
            var next = corners[(i + 1) % 4];
            totalDeviation += Math.Abs(90 - Angle(prev, curr, next));
        }
        return Math.Clamp(1 - totalDeviation / 180.0, 0, 1);
    }

    private static double Angle(Point2f a, Point2f b, Point2f c)
    {
        var abx = a.X - b.X;
        var aby = a.Y - b.Y;
        var cbx = c.X - b.X;
        var cby = c.Y - b.Y;
        var dot = abx * cbx + aby * cby;
        var mag1 = Math.Sqrt(abx * abx + aby * aby);
        var mag2 = Math.Sqrt(cbx * cbx + cby * cby);
        if (mag1 < 1e-6 || mag2 < 1e-6)
        {
            return 0;
        }
        return Math.Acos(Math.Clamp(dot / (mag1 * mag2), -1, 1)) * 180 / Math.PI;
    }

    private static Size ComputeDestSize(Point2f[] ordered)
    {
        var maxWidth = Math.Max(Distance(ordered[0], ordered[1]), Distance(ordered[3], ordered[2]));
        var maxHeight = Math.Max(Distance(ordered[0], ordered[3]), Distance(ordered[1], ordered[2]));
        return new Size((int)maxWidth, (int)maxHeight);
    }

    private static double Distance(Point2f a, Point2f b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
