using OpenCvSharp;

namespace Paperoni.ImageProcessing;

internal static partial class DocumentEdgeDetector
{
    // Check line intersections against the photo. A rectangle can be a text
    // block or a shadow even when all four sides are straight.
    private sealed class PageEvidence
    {
        private readonly byte[] _light;
        private readonly int _width;
        private readonly int _height;
        private readonly Point[] _ink;
        private readonly LineSegmentPoint[] _segments;

        public PageEvidence(Mat light)
        {
            _width = light.Width;
            _height = light.Height;
            using var smooth = new Mat();
            Cv2.GaussianBlur(light, smooth, new Size(5, 5), 0);
            smooth.GetArray(out _light);
            using var edges = new Mat();
            Cv2.Canny(smooth, edges, 15, 50);
            var length = Math.Min(_width, _height);
            // Suppress crosswise texture before voting for horizontal and vertical lines.
            using var dx = new Mat();
            using var dy = new Mat();
            Cv2.Sobel(smooth, dx, MatType.CV_16S, 1, 0);
            Cv2.Sobel(smooth, dy, MatType.CV_16S, 0, 1);
            using var absX = new Mat();
            using var absY = new Mat();
            Cv2.ConvertScaleAbs(dx, absX);
            Cv2.ConvertScaleAbs(dy, absY);
            using var direction = new Mat();
            var segments = new List<LineSegmentPoint>();
            foreach (var tangent in new[] { absY, absX })
            {
                Cv2.Threshold(tangent, direction, 36, 255, ThresholdTypes.BinaryInv);
                Cv2.BitwiseAnd(edges, direction, direction);
                segments.AddRange(Cv2.HoughLinesP(direction, 1, Math.PI / 360, Math.Max(24, length / 12),
                    minLineLength: length * 0.14, maxLineGap: 8));
            }
            _segments = segments.ToArray();

            // Small dark marks on locally bright paper approximate printed characters.
            using var dark = new Mat();
            Cv2.AdaptiveThreshold(light, dark, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv, 21, 22);
            Cv2.FindContours(dark, out var marks, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
            var words = marks.Select(Cv2.BoundingRect)
                .Where(r => r.Height is >= 4 and < 20 && r.Width is >= 2 and < 18 && r.Width < r.Height * 3)
                .GroupBy(r => (r.Bottom / 4, r.X / 72))
                .Where(group => group.Count() >= 5 && group.Max(r => r.X) - group.Min(r => r.X) > 24)
                .Select(group => new Point(group.Average(r => r.X), group.Average(r => r.Y)))
                .ToArray();
            _ink = words.Where(a => words.Any(b => Math.Abs(b.Y - a.Y) < 6 && Math.Abs(b.X - a.X) is > 30 and < 150))
                .ToArray();
        }

        // Represent both orientations as a slope and an offset at the image centre.
        private readonly record struct Side(double Slope, double Offset, double Length);

        private Side[] Sides(bool vertical, bool far)
        {
            var centre = (vertical ? _width : _height) / 2.0;
            var along = (vertical ? _height : _width) / 2.0;
            var candidates = new List<Side>();
            foreach (var segment in _segments)
            {
                var a = segment.P1;
                var b = segment.P2;
                var length = vertical ? b.Y - a.Y : b.X - a.X;
                if (Math.Abs(length) < 30)
                {
                    continue;
                }

                var slope = (vertical ? b.X - a.X : b.Y - a.Y) / (double)length;
                var offset = (vertical ? a.X : a.Y) + slope * (along - (vertical ? a.Y : a.X));
                if (Math.Abs(slope) < 0.65 && (far ? offset - centre : centre - offset) > centre * 0.12)
                {
                    candidates.Add(new Side(slope, offset, Math.Abs(length)));
                }
            }

            // Combine collinear fragments split by fingers or folds. Bound the
            // search even on heavily textured desks and dense tables.
            var sides = new List<Side>();
            foreach (var line in candidates.OrderByDescending(c => c.Length).Take(100))
            {
                var index = sides.FindIndex(s => Math.Abs(s.Offset - line.Offset) < 6 &&
                                                 Math.Abs(s.Slope - line.Slope) < 0.035);
                if (index < 0)
                {
                    sides.Add(line);
                    continue;
                }

                var previous = sides[index];
                var total = previous.Length + line.Length;
                sides[index] = new Side(
                    (previous.Slope * previous.Length + line.Slope * line.Length) / total,
                    (previous.Offset * previous.Length + line.Offset * line.Length) / total, total);
            }

            return sides.OrderByDescending(s =>
            {
                var a = new Point2f((float)(s.Offset - along * s.Slope), 0);
                var b = new Point2f((float)(s.Offset + along * s.Slope), (float)(2 * along));
                if (!vertical)
                {
                    a = new Point2f(a.Y, a.X);
                    b = new Point2f(b.Y, b.X);
                }
                var support = vertical == far ? Support(a, b, out _) : Support(b, a, out _);
                return s.Length * (0.25 + support);
            }).Take(9).ToArray();
        }

        private Point2f Corner(Side horizontal, Side vertical)
        {
            var x = (vertical.Offset - _width / 2.0 + vertical.Slope * (horizontal.Offset - _height / 2.0))
                    / (1 - horizontal.Slope * vertical.Slope);
            return new Point2f((float)(x + _width / 2.0), (float)(horizontal.Offset + horizontal.Slope * x));
        }

        public PresetResult FindLines(double scaleX, double scaleY)
        {
            var left = Sides(true, false);
            var right = Sides(true, true);
            var top = Sides(false, false);
            var bottom = Sides(false, true);
            Point2f[]? best = null;
            var score = 0.0;
            static IEnumerable<(Side, Side)> Pairs(Side[] near, Side[] far) =>
                from first in near
                from second in far
                where Math.Abs(first.Slope - second.Slope) <= 0.35
                select (first, second);

            var vertical = Pairs(left, right);
            var horizontal = Pairs(top, bottom).ToArray();
            foreach (var (l, r) in vertical)
            {
                foreach (var (t, b) in horizontal)
                {
                    Point2f[] quad = [Corner(t, l), Corner(t, r), Corner(b, r), Corner(b, l)];
                    if (quad.Any(p => p.X < 0 || p.Y < 0 || p.X >= _width || p.Y >= _height) ||
                        !IsConvexQuad(quad))
                    {
                        continue;
                    }

                    var size = ComputeDestSize(quad);
                    if (size.Width * scaleX < 201 || size.Height * scaleY < 201)
                    {
                        continue;
                    }

                    var quality = Quality(quad);
                    if (quality > score)
                    {
                        best = quad;
                        score = quality;
                    }
                }
            }

            if (best is null)
            {
                return new PresetResult("lines", "Auto crop", null, 0, 0, 0, 0, 0, "No supported line intersections");
            }

            var pixels = best.Select(p => new Point2f((float)(p.X * scaleX), (float)(p.Y * scaleY))).ToArray();
            var margin = best.Min(p => Math.Min(Math.Min(p.X, _width - p.X), Math.Min(p.Y, _height - p.Y)));
            var dest = ComputeDestSize(pixels);
            var aspect = AspectPlausibility(dest);
            return new PresetResult("lines", "Auto crop", pixels, score, PolygonArea(best) / (_width * _height),
                Math.Clamp(margin * 4 / Math.Min(_width, _height), 0, 1), ComputeRectangularity(pixels),
                aspect, "Detected via Auto crop");
        }

        public double Quality(Point2f[] quad)
        {
            var area = PolygonArea(quad) / (_width * _height);
            if (area is < 0.08 or > 0.97)
            {
                return 0;
            }

            var deviation = 0.0;
            for (var i = 0; i < 4; i++)
            {
                var a = quad[i];
                var b = quad[(i + 1) % 4];
                var c = quad[(i + 2) % 4];
                var d = quad[(i + 3) % 4];
                deviation = Math.Max(deviation, Math.Abs(90 - Angle(a, b, c)));
                // Allow casual handheld perspective while still rejecting severe distortion.
                if (deviation > 18 || Distance(a, b) > Distance(c, d) * 1.30)
                {
                    return 0;
                }
            }

            var support = 0.0;
            var weakest = 1.0;
            var contrast = 0.0;
            for (var i = 0; i < 4; i++)
            {
                var edge = Support(quad[i], quad[(i + 1) % 4], out var step);
                contrast += step / 4;
                if (edge < 0.12)
                {
                    return 0;
                }
                support += edge / 4;
                weakest = Math.Min(weakest, edge);
            }

            // A printed rule can cast a dark stripe with white paper on both sides.
            if (support < 0.42 || contrast < 2)
            {
                return 0;
            }

            var inside = 0;
            foreach (var mark in _ink)
            {
                if (Contains(quad, mark))
                {
                    inside++;
                }
            }

            var retained = _ink.Length == 0 ? 1 : inside / (double)_ink.Length;
            if (retained < 0.5 || (retained < 0.85 && _ink.Length - inside > 2))
            {
                return 0;
            }

            var score = 0.40 * support + 0.15 * weakest + 0.20 * retained +
                   0.15 * Math.Max(0, 1 - deviation / 22) + 0.10 * Math.Min(area / 0.5, 1);
            return 0.94 * score + 0.06 * AspectPlausibility(ComputeDestSize(quad));
        }

        private static bool Contains(Point2f[] quad, Point point)
        {
            for (var i = 0; i < 4; i++)
            {
                var a = quad[i];
                var b = quad[(i + 1) % 4];
                if ((b.X - a.X) * (point.Y - a.Y) < (b.Y - a.Y) * (point.X - a.X))
                {
                    return false;
                }
            }
            return true;
        }

        private double Support(Point2f a, Point2f b, out double contrast)
        {
            var length = Distance(a, b);
            var nx = (a.Y - b.Y) / length;
            var ny = (b.X - a.X) / length;
            var sum = 0.0;
            contrast = 0;
            const int samples = 32;
            for (var i = 1; i <= samples; i++)
            {
                var t = i / (samples + 1.0);
                var x = a.X + (b.X - a.X) * t;
                var y = a.Y + (b.Y - a.Y) * t;
                if (x < 9 || x >= _width - 9 || y < 9 || y >= _height - 9)
                {
                    continue;
                }

                int Light(int offset) => _light[(int)Math.Round(y + ny * offset) * _width + (int)Math.Round(x + nx * offset)];
                var paper = (Light(8) + Light(5)) * 0.5;
                var outside = (Light(-4) + Light(-8)) * 0.5;
                contrast += (paper - Light(-8)) / samples;
                var shadow = Math.Min(Light(0), Math.Min(Light(-1), Light(2)));
                sum += Math.Clamp((paper - Math.Min(outside, shadow * 0.7 + outside * 0.3)) / 48.0, 0, 1);
            }
            return sum / samples;
        }
    }
}
