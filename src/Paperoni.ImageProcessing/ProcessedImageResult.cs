namespace Paperoni.ImageProcessing;

internal sealed record ProcessedImageResult
{
    public required byte[] ProcessedImage { get; init; }
    public bool DocumentDetected { get; init; }
    public TimeSpan ProcessingTime { get; init; }
    public CropStrategy CropStrategy { get; init; }
    public CropDetectionConfidence CropConfidence { get; init; }
    public double CropScore { get; init; }
    public required string CropStatus { get; init; }
}
