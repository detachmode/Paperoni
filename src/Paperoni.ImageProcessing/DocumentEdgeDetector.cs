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

internal static class DocumentEdgeDetector
{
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
        var labChannels = Cv2.Split(lab);
        using var labL = labChannels[0];
        labChannels[1].Dispose();
        labChannels[2].Dispose();

        using var hsv = new Mat();
        Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
        var hsvChannels = Cv2.Split(hsv);
        hsvChannels[0].Dispose();
        using var hsvS = hsvChannels[1];
        hsvChannels[2].Dispose();

        using var whiteness = BuildWhitenessMap(labL, hsvS);

        var presets = new List<PresetResult>(4)
        {
            RunPaperPreset(whiteness, labL, originalWidth, originalHeight, scaleX, scaleY),
            RunEdgesPreset(labL, originalWidth, originalHeight, scaleX, scaleY),
            RunShadowPreset(whiteness, labL, originalWidth, originalHeight, scaleX, scaleY),
            RunTightPreset(whiteness, labL, originalWidth, originalHeight, scaleX, scaleY)
        };

        // Pick best preset: strong quality + favors tighter real document crop over loose frame boxes.
        var best = presets
            .Where(p => p.PixelCorners is not null)
            .OrderByDescending(p => p.Score)
            .FirstOrDefault();

        return (originalWidth, originalHeight, presets, best);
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
            return OpenCvDetectionResult.None(width, height, "No four-corner document contour found across presets");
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

    private static Mat BuildWhitenessMap(Mat labL, Mat hsvS)
    {
        // White/cream paper has high L and low S; wooden tables and skin/fingers have higher S.
        using var lFloat = new Mat();
        using var sFloat = new Mat();
        labL.ConvertTo(lFloat, MatType.CV_32F);
        hsvS.ConvertTo(sFloat, MatType.CV_32F);

        using var weightedS = new Mat();
        Cv2.Multiply(sFloat, 0.65, weightedS);

        using var diff = new Mat();
        Cv2.Subtract(lFloat, weightedS, diff);

        var result = new Mat();
        diff.ConvertTo(result, MatType.CV_8U);
        return result;
    }

    private static PresetResult RunPaperPreset(Mat whiteness, Mat labL, int origW, int origH, double scaleX, double scaleY)
    {
        using var blurred = new Mat();
        Cv2.GaussianBlur(whiteness, blurred, new Size(15, 15), 0);

        using var otsuMask = new Mat();
        var otsu = Cv2.Threshold(blurred, otsuMask, 0, 255, ThresholdTypes.Otsu);
        // Slightly lower than raw Otsu so mild lamp falloff across a sheet stays intact.
        using var binary = new Mat();
        Cv2.Threshold(blurred, binary, Math.Max(18, otsu * 0.80), 255, ThresholdTypes.Binary);

        using var openKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(9, 9));
        using var closeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(25, 25));
        Cv2.MorphologyEx(binary, binary, MorphTypes.Open, openKernel);
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, closeKernel);

        return EvaluateMask("paper", "Paper", binary, labL, origW, origH, scaleX, scaleY, preferTighter: false);
    }

    private static PresetResult RunEdgesPreset(Mat labL, int origW, int origH, double scaleX, double scaleY)
    {
        using var filtered = new Mat();
        Cv2.BilateralFilter(labL, filtered, 7, 55, 55);

        using var blurred = new Mat();
        Cv2.GaussianBlur(filtered, blurred, new Size(5, 5), 0);

        var median = ComputeMedian(blurred);
        var low = Math.Max(15, 0.45 * median);
        var high = Math.Min(230, Math.Max(low + 25, 1.25 * median));

        using var edges = new Mat();
        Cv2.Canny(blurred, edges, low, high);

        using var dilateKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        using var closeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(21, 21));
        Cv2.Dilate(edges, edges, dilateKernel, iterations: 2);
        Cv2.MorphologyEx(edges, edges, MorphTypes.Close, closeKernel);

        return EvaluateMask("edges", "Edges", edges, labL, origW, origH, scaleX, scaleY, preferTighter: false);
    }

    private static PresetResult RunShadowPreset(Mat whiteness, Mat labL, int origW, int origH, double scaleX, double scaleY)
    {
        // Shadow-lifting gamma on whiteness pulls shadowed paper regions up without brightening dark/colored desks.
        using var lut = new Mat(1, 256, MatType.CV_8UC1);
        var lutIdx = lut.GetGenericIndexer<byte>();
        for (var i = 0; i < 256; i++)
        {
            lutIdx[0, i] = (byte)Math.Clamp(Math.Round(255.0 * Math.Pow(i / 255.0, 0.52)), 0, 255);
        }

        using var lifted = new Mat();
        Cv2.LUT(whiteness, lut, lifted);

        using var blurred = new Mat();
        Cv2.GaussianBlur(lifted, blurred, new Size(17, 17), 0);

        using var otsuMask = new Mat();
        var otsu = Cv2.Threshold(blurred, otsuMask, 0, 255, ThresholdTypes.Otsu);

        using var binary = new Mat();
        Cv2.Threshold(blurred, binary, Math.Max(20, otsu * 0.86), 255, ThresholdTypes.Binary);

        using var openKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(11, 11));
        using var closeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(27, 27));
        Cv2.MorphologyEx(binary, binary, MorphTypes.Open, openKernel);
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, closeKernel);

        return EvaluateMask("shadow", "Shadow", binary, labL, origW, origH, scaleX, scaleY, preferTighter: false);
    }

    private static PresetResult RunTightPreset(Mat whiteness, Mat labL, int origW, int origH, double scaleX, double scaleY)
    {
        using var clahe = Cv2.CreateCLAHE(2.4, new Size(8, 8));
        using var enhanced = new Mat();
        clahe.Apply(whiteness, enhanced);

        using var blurred = new Mat();
        Cv2.GaussianBlur(enhanced, blurred, new Size(11, 11), 0);

        using var binary = new Mat();
        Cv2.Threshold(blurred, binary, 0, 255, ThresholdTypes.Otsu);

        // Erode slightly inward to shave off desk halos and fingers overlapping the sheet edge.
        using var erodeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(13, 13));
        using var closeKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(21, 21));
        Cv2.Erode(binary, binary, erodeKernel);
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, closeKernel);

        return EvaluateMask("tight", "Tight", binary, labL, origW, origH, scaleX, scaleY, preferTighter: true);
    }

    private static PresetResult EvaluateMask(
        string id,
        string label,
        Mat mask,
        Mat labL,
        int origW,
        int origH,
        double scaleX,
        double scaleY,
        bool preferTighter)
    {
        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        if (contours.Length == 0)
        {
            Cv2.FindContours(mask, out contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
        }

        var smallArea = mask.Width * (double)mask.Height;
        var minArea = smallArea * 0.08;
        var maxArea = smallArea * 0.975;

        var topContours = contours
            .Select(c => new { Contour = c, Area = Cv2.ContourArea(c) })
            .Where(x => x.Area >= minArea && x.Area <= maxArea)
            .OrderByDescending(x => x.Area)
            .Take(6)
            .ToList();

        PresetResult? best = null;
        foreach (var item in topContours)
        {
            var hull = Cv2.ConvexHull(item.Contour);
            var hullArea = Cv2.ContourArea(hull);
            if (hullArea < minArea)
            {
                continue;
            }

            foreach (var smallQuad in ExtractCandidateQuads(hull, mask.Width, mask.Height))
            {
                var orderedSmall = OrderCornersClockwise(smallQuad);
                if (!IsConvexQuad(orderedSmall))
                {
                    continue;
                }

                var quadAreaSmall = PolygonArea(orderedSmall);
                if (quadAreaSmall < minArea)
                {
                    continue;
                }

                var fillRatio = Math.Clamp(hullArea / quadAreaSmall, 0, 1.2);
                if (fillRatio < 0.76)
                {
                    continue;
                }

                // Reject severely skewed non-document quads
                if (!HasPlausibleAngles(orderedSmall))
                {
                    continue;
                }

                var pixelCorners = orderedSmall
                    .Select(p => new Point2f(
                        Math.Clamp((float)(p.X * scaleX), 0, origW - 1),
                        Math.Clamp((float)(p.Y * scaleY), 0, origH - 1)))
                    .ToArray();

                var destSize = ComputeDestSize(pixelCorners);
                if (destSize.Width < 200 || destSize.Height < 200)
                {
                    continue;
                }

                var areaRatio = PolygonArea(pixelCorners) / (origW * (double)origH);
                if (areaRatio < 0.08 || areaRatio > 0.985)
                {
                    continue;
                }

                var edgeMarginPixels = pixelCorners.Min(p =>
                    Math.Min(Math.Min(p.X, origW - p.X), Math.Min(p.Y, origH - p.Y)));
                var edgeMargin = Math.Clamp(edgeMarginPixels / Math.Min(origW, origH) * 4, 0, 1);
                var rectangularity = ComputeRectangularity(pixelCorners);
                var aspect = destSize.Width / (double)destSize.Height;
                var normAspect = aspect < 1 ? aspect : 1.0 / aspect;
                // Standard sheets (A4 ~0.707, Letter ~0.773) score highest; half-cut squares (~0.92..1.0) score lower.
                var aspectPlausibility = normAspect is >= 0.56 and <= 0.85
                    ? 1.0
                    : normAspect is >= 0.42 and <= 0.96 ? 0.78 : 0.45;

                var borderScore = MeasurePaperBorderContrast(labL, orderedSmall);
                var fillScore = Math.Clamp(fillRatio, 0, 1);

                // Tightness reward: strongly penalize near-full-frame non-crops (>95%),
                // reward real document crops that trim background cleanly without being tiny slivers.
                var tightnessScore = ComputeTightnessScore(areaRatio, preferTighter);

                var score = Math.Clamp(
                    borderScore * 0.34 +
                    rectangularity * 0.26 +
                    fillScore * 0.16 +
                    tightnessScore * 0.16 +
                    aspectPlausibility * 0.08,
                    0,
                    1);

                // Penalize candidates pinned to 3+ image edges (usually grabbed whole frame)
                var pinnedEdges = CountPinnedCorners(orderedSmall, mask.Width, mask.Height);
                if (pinnedEdges >= 4 && areaRatio > 0.92)
                {
                    score *= 0.6;
                }

                if (best is null || score > best.Score)
                {
                    best = new PresetResult(
                        id,
                        label,
                        pixelCorners,
                        score,
                        areaRatio,
                        edgeMargin,
                        rectangularity,
                        aspectPlausibility,
                        $"Detected via {label} preset");
                }
            }
        }

        return best ?? new PresetResult(id, label, null, 0, 0, 0, 0, 0, $"No valid document quad in {label} preset");
    }

    private static IEnumerable<Point2f[]> ExtractCandidateQuads(Point[] hull, int width, int height)
    {
        var perimeter = Cv2.ArcLength(hull, true);
        var foundDirect = false;

        foreach (var eps in new[] { 0.015, 0.02, 0.03, 0.045, 0.06, 0.08 })
        {
            var approx = Cv2.ApproxPolyDP(hull, eps * perimeter, true);
            if (approx.Length == 4)
            {
                foundDirect = true;
                yield return approx.Select(p => new Point2f(p.X, p.Y)).ToArray();
            }
        }

        // Fit 4 dominant edge lines from hull segments (handles finger-notched or clipped corners)
        var lineQuad = FitQuadByDominantEdges(hull, width, height);
        if (lineQuad is not null)
        {
            yield return lineQuad;
        }

        // Reliable rotated bounding box fallback when hull has slightly rounded corners
        if (!foundDirect)
        {
            var rect = Cv2.MinAreaRect(hull);
            var pts = rect.Points()
                .Select(p => new Point2f(
                    Math.Clamp(p.X, 0, width - 1),
                    Math.Clamp(p.Y, 0, height - 1)))
                .ToArray();
            yield return pts;
        }
    }

    private static Point2f[]? FitQuadByDominantEdges(Point[] hull, int width, int height)
    {
        if (hull.Length < 4)
        {
            return null;
        }

        var segments = new List<(Point2f A, Point2f B, double Len, double Angle)>();
        for (var i = 0; i < hull.Length; i++)
        {
            var a = new Point2f(hull[i].X, hull[i].Y);
            var b = new Point2f(hull[(i + 1) % hull.Length].X, hull[(i + 1) % hull.Length].Y);
            var len = Distance(a, b);
            if (len < 12)
            {
                continue;
            }

            var angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
            if (angle < 0)
            {
                angle += Math.PI;
            }
            segments.Add((a, b, len, angle));
        }

        if (segments.Count < 4)
        {
            return null;
        }

        // Dominant axis from longest segment
        var primaryAngle = segments.OrderByDescending(s => s.Len).First().Angle;
        var secondaryAngle = (primaryAngle + Math.PI / 2) % Math.PI;

        var cx = hull.Average(p => (double)p.X);
        var cy = hull.Average(p => (double)p.Y);

        var axis1Pos = new List<(Point2f A, Point2f B, double Len)>();
        var axis1Neg = new List<(Point2f A, Point2f B, double Len)>();
        var axis2Pos = new List<(Point2f A, Point2f B, double Len)>();
        var axis2Neg = new List<(Point2f A, Point2f B, double Len)>();

        static double AngleDiff(double a, double b)
        {
            var d = Math.Abs(a - b) % Math.PI;
            return Math.Min(d, Math.PI - d);
        }

        var nx1 = -Math.Sin(primaryAngle);
        var ny1 = Math.Cos(primaryAngle);
        var nx2 = -Math.Sin(secondaryAngle);
        var ny2 = Math.Cos(secondaryAngle);

        foreach (var seg in segments)
        {
            var mx = (seg.A.X + seg.B.X) * 0.5 - cx;
            var my = (seg.A.Y + seg.B.Y) * 0.5 - cy;
            var d1 = AngleDiff(seg.Angle, primaryAngle);
            var d2 = AngleDiff(seg.Angle, secondaryAngle);

            if (d1 <= d2 && d1 < Math.PI / 5)
            {
                if (mx * nx1 + my * ny1 >= 0)
                {
                    axis1Pos.Add((seg.A, seg.B, seg.Len));
                }
                else
                {
                    axis1Neg.Add((seg.A, seg.B, seg.Len));
                }
            }
            else if (d2 < Math.PI / 5)
            {
                if (mx * nx2 + my * ny2 >= 0)
                {
                    axis2Pos.Add((seg.A, seg.B, seg.Len));
                }
                else
                {
                    axis2Neg.Add((seg.A, seg.B, seg.Len));
                }
            }
        }

        if (axis1Pos.Count == 0 || axis1Neg.Count == 0 || axis2Pos.Count == 0 || axis2Neg.Count == 0)
        {
            return null;
        }

        var l1 = FitWeightedLine(axis1Pos);
        var l2 = FitWeightedLine(axis2Pos);
        var l3 = FitWeightedLine(axis1Neg);
        var l4 = FitWeightedLine(axis2Neg);

        if (l1 is null || l2 is null || l3 is null || l4 is null)
        {
            return null;
        }

        var p1 = IntersectLines(l1.Value, l2.Value);
        var p2 = IntersectLines(l2.Value, l3.Value);
        var p3 = IntersectLines(l3.Value, l4.Value);
        var p4 = IntersectLines(l4.Value, l1.Value);

        if (p1 is null || p2 is null || p3 is null || p4 is null)
        {
            return null;
        }

        var margin = Math.Max(width, height) * 0.08;
        var quad = new[] { p1.Value, p2.Value, p3.Value, p4.Value };
        if (quad.Any(p => p.X < -margin || p.X > width + margin || p.Y < -margin || p.Y > height + margin))
        {
            return null;
        }

        return quad.Select(p => new Point2f(
            Math.Clamp(p.X, 0, width - 1),
            Math.Clamp(p.Y, 0, height - 1))).ToArray();
    }

    private static (double A, double B, double C)? FitWeightedLine(List<(Point2f A, Point2f B, double Len)> segs)
    {
        // Use the longest segment in the cluster, or fit across all endpoints weighted by segment length
        var best = segs.OrderByDescending(s => s.Len).First();
        if (segs.Count == 1)
        {
            return LineFromPoints(best.A, best.B);
        }

        var pts = new List<Point2f>(segs.Count * 2);
        foreach (var seg in segs)
        {
            var repeats = Math.Clamp((int)Math.Round(seg.Len / 20.0), 1, 8);
            for (var r = 0; r < repeats; r++)
            {
                pts.Add(seg.A);
                pts.Add(seg.B);
            }
        }

        var line = Cv2.FitLine(pts, DistanceTypes.L2, 0, 0.01, 0.01);
        var vx = line.Vx;
        var vy = line.Vy;
        var x0 = line.X1;
        var y0 = line.Y1;
        if (Math.Abs(vx) < 1e-6 && Math.Abs(vy) < 1e-6)
        {
            return LineFromPoints(best.A, best.B);
        }

        // Line equation: A*x + B*y + C = 0
        var a = -vy;
        var b = vx;
        var c = -(a * x0 + b * y0);
        return (a, b, c);
    }

    private static (double A, double B, double C)? LineFromPoints(Point2f p1, Point2f p2)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        if (Math.Abs(dx) < 1e-6 && Math.Abs(dy) < 1e-6)
        {
            return null;
        }
        var a = -dy;
        var b = dx;
        var c = -(a * p1.X + b * p1.Y);
        return (a, b, c);
    }

    private static Point2f? IntersectLines((double A, double B, double C) l1, (double A, double B, double C) l2)
    {
        var det = l1.A * l2.B - l2.A * l1.B;
        if (Math.Abs(det) < 1e-6)
        {
            return null;
        }
        var x = (l1.B * l2.C - l2.B * l1.C) / det;
        var y = (l2.A * l1.C - l1.A * l2.C) / det;
        if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
        {
            return null;
        }
        return new Point2f((float)x, (float)y);
    }

    private static double MeasurePaperBorderContrast(Mat labL, Point2f[] quad)
    {
        var cx = quad.Average(p => (double)p.X);
        var cy = quad.Average(p => (double)p.Y);
        var idx = labL.GetGenericIndexer<byte>();
        var w = labL.Width;
        var h = labL.Height;
        const int samplesPerEdge = 12;
        const double offset = 7.0;

        var edgeMeans = new List<double>(4);

        for (var e = 0; e < 4; e++)
        {
            var a = quad[e];
            var b = quad[(e + 1) % 4];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 10)
            {
                continue;
            }

            // Normal pointing inward toward centroid
            var nx = -dy / len;
            var ny = dx / len;
            var midX = (a.X + b.X) * 0.5;
            var midY = (a.Y + b.Y) * 0.5;
            if ((cx - midX) * nx + (cy - midY) * ny < 0)
            {
                nx = -nx;
                ny = -ny;
            }

            var edgeSum = 0.0;
            var edgeCount = 0;
            for (var s = 1; s <= samplesPerEdge; s++)
            {
                var t = (double)s / (samplesPerEdge + 1);
                var px = a.X + dx * t;
                var py = a.Y + dy * t;
                var inX = (int)Math.Round(px + nx * offset);
                var inY = (int)Math.Round(py + ny * offset);
                var outX = (int)Math.Round(px - nx * offset);
                var outY = (int)Math.Round(py - ny * offset);

                if (inX < 0 || inX >= w || inY < 0 || inY >= h ||
                    outX < 0 || outX >= w || outY < 0 || outY >= h)
                {
                    continue;
                }

                var lIn = idx[inY, inX];
                var lOut = idx[outY, outX];
                // Real paper edge has strong brightness contrast (and paper is brighter inside)
                var diff = lIn >= lOut ? (lIn - lOut) : (lOut - lIn) * 0.45;
                edgeSum += Math.Clamp(diff / 50.0, 0, 1);
                edgeCount++;
            }

            if (edgeCount > 0)
            {
                edgeMeans.Add(edgeSum / edgeCount);
            }
        }

        if (edgeMeans.Count == 0)
        {
            return 0.25;
        }

        // Blend average and weakest edge so a quad that cuts across mid-paper (low contrast on 1 edge) loses to a full 4-edge boundary.
        return edgeMeans.Average() * 0.60 + edgeMeans.Min() * 0.40;
    }

    private static double ComputeTightnessScore(double areaRatio, bool preferTighter)
    {
        if (areaRatio > 0.95)
        {
            return 0.15;
        }

        if (areaRatio < 0.15)
        {
            return Math.Clamp(areaRatio / 0.15, 0.2, 0.7);
        }

        // Between 0.25 and 0.90: crops that trim away genuine desk margins score highest.
        var trimmed = Math.Clamp((0.95 - areaRatio) / 0.55, 0, 1);
        return preferTighter
            ? 0.55 + 0.45 * trimmed
            : 0.65 + 0.35 * trimmed;
    }

    private static int CountPinnedCorners(Point2f[] corners, int width, int height)
    {
        var padX = Math.Max(4, width * 0.012);
        var padY = Math.Max(4, height * 0.012);
        return corners.Count(p => p.X <= padX || p.X >= width - padX || p.Y <= padY || p.Y >= height - padY);
    }

    private static double ComputeMedian(Mat gray)
    {
        using var hist = new Mat();
        Cv2.CalcHist([gray], [0], null, hist, 1, [256], [new[] { 0f, 256f }]);
        var half = gray.Width * gray.Height / 2.0;
        var sum = 0.0;
        for (var i = 0; i < 256; i++)
        {
            sum += hist.Get<float>(i);
            if (sum >= half)
            {
                return i;
            }
        }
        return 128;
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

    private static Point2f[] OrderCornersClockwise(Point2f[] corners)
    {
        var centroid = new Point2f(corners.Average(p => p.X), corners.Average(p => p.Y));
        var clockwise = corners.OrderBy(p => Math.Atan2(p.Y - centroid.Y, p.X - centroid.X)).ToArray();

        // Rotate array so index 0 is top-left (smallest x + y)
        var tlIndex = 0;
        var minSum = float.MaxValue;
        for (var i = 0; i < 4; i++)
        {
            var sum = clockwise[i].X + clockwise[i].Y;
            if (sum < minSum)
            {
                minSum = sum;
                tlIndex = i;
            }
        }

        return
        [
            clockwise[tlIndex],
            clockwise[(tlIndex + 1) % 4],
            clockwise[(tlIndex + 2) % 4],
            clockwise[(tlIndex + 3) % 4]
        ];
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

    private static bool HasPlausibleAngles(Point2f[] pts)
    {
        for (var i = 0; i < 4; i++)
        {
            var prev = pts[(i + 3) % 4];
            var curr = pts[i];
            var next = pts[(i + 1) % 4];
            var angle = Angle(prev, curr, next);
            if (angle < 48 || angle > 132)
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
