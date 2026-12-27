namespace Paperoni.ImageProcessing;

public enum CroppingMode
{
    Auto,
    Off,
    OpenCvOnly
}

public enum CropDetectionConfidence
{
    High,
    Medium,
    Low
}

public enum CropStrategy
{
    NoCrop,
    OpenCv,
    Manual
}

public sealed record CroppingOptions
{
    public CroppingMode Mode { get; init; } = CroppingMode.Auto;
    public double HighConfidenceThreshold { get; init; } = 0.75;
    public double MediumConfidenceThreshold { get; init; } = 0.45;
}
