namespace Paperoni.ImageProcessing;

public enum ImageCorrectionMode
{
    AutoLevels,
    ShadowNormalized,
    None
}

public record ImageProcessingOptions
{
    public const string SectionName = "ImageProcessing";

    public int JpegQuality { get; set; } = 85;
    public ImageCorrectionMode CorrectionMode { get; set; } = ImageCorrectionMode.AutoLevels;
}
