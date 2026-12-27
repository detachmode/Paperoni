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
    public const string SectionName = "Cropping";

    public CroppingMode Mode { get; set; } = CroppingMode.Auto;
    public double HighConfidenceThreshold { get; set; } = 0.75;
    public double MediumConfidenceThreshold { get; set; } = 0.45;
}
