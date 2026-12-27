using OpenCvSharp;

namespace Paperoni.ImageProcessing;

internal sealed record OpenCvDetectionResult(
    Point2f[]? Corners,
    CropDetectionConfidence Confidence,
    double Score,
    double AreaRatio,
    string Reason)
{
    public static OpenCvDetectionResult None(string reason) => new(
        null,
        CropDetectionConfidence.Low,
        0,
        0,
        reason);
}
