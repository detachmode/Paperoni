using OpenCvSharp;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.Tests;

public class DocumentEdgeTests
{
    [Fact]
    public void InterruptedEdgesKeepThePageRectangular()
    {
        using var photo = new Mat(1000, 800, MatType.CV_8UC3, Scalar.All(45));
        Cv2.Rectangle(photo, new Point(100, 75), new Point(700, 925), Scalar.All(240), -1);
        Cv2.Line(photo, new Point(100, 500), new Point(700, 505), Scalar.All(170), 6);
        Cv2.Rectangle(photo, new Point(0, 320), new Point(160, 410), new Scalar(90, 130, 180), -1);

        var result = PageCorners.DetectPresets(photo.ToBytes(".png"));
        var lines = Assert.Single(result.Presets);
        Assert.Equal("lines", result.BestPreset);
        Assert.True(lines.Recommended);
        AssertPage(lines.Corners);
        AssertPage(result.Corners);
    }

    [Fact]
    public void PrintedBoxDoesNotReplaceOuterSheet()
    {
        using var photo = new Mat(1000, 800, MatType.CV_8UC3, Scalar.All(180));
        Cv2.Rectangle(photo, new Point(100, 75), new Point(700, 925), Scalar.All(245), -1);
        Cv2.Rectangle(photo, new Point(200, 200), new Point(600, 770), Scalar.All(10), 3);
        AssertPage(PageCorners.Detect(photo.ToBytes(".png")));
    }

    [Fact]
    public void SeverePerspectiveIsLeftForManualAdjustment()
    {
        using var photo = new Mat(1000, 800, MatType.CV_8UC3, Scalar.All(45));
        Point[] page = [new(260, 100), new(540, 100), new(740, 900), new(60, 900)];
        Cv2.FillConvexPoly(photo, page, Scalar.All(245));
        var result = PageCorners.DetectPresets(photo.ToBytes(".png"));
        Assert.Null(result.Corners);
        Assert.False(Assert.Single(result.Presets).Recommended);
    }

    [Fact]
    public void TextOutsideACandidatePreventsAutomaticCropping()
    {
        using var photo = new Mat(1000, 800, MatType.CV_8UC3, Scalar.All(145));
        Cv2.Rectangle(photo, new Point(100, 200), new Point(700, 925), Scalar.All(245), -1);
        Assert.NotNull(PageCorners.Detect(photo.ToBytes(".png")));
        for (var y = 30; y < 180; y += 25)
        {
            for (var x = 120; x < 680; x += 10)
            {
                Cv2.Rectangle(photo, new Point(x, y), new Point(x + 4, y + 10), Scalar.Black, -1);
            }
        }

        Assert.Null(PageCorners.Detect(photo.ToBytes(".png")));
    }

    private static void AssertPage(CropPoint[]? corners)
    {
        Assert.NotNull(corners);
        Assert.True(PageCorners.IsValidCrop(corners));
        CropPoint[] expected = [new(.125, .075), new(.875, .075), new(.875, .925), new(.125, .925)];
        for (var i = 0; i < 4; i++)
        {
            Assert.InRange(Math.Abs(corners[i].X - expected[i].X), 0, .025);
            Assert.InRange(Math.Abs(corners[i].Y - expected[i].Y), 0, .025);
        }
    }
}
