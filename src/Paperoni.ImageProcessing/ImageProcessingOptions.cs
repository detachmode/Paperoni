namespace Paperoni.ImageProcessing;

public record ImageProcessingOptions
{
    public const string SectionName = "ImageProcessing";

    public int JpegQuality { get; set; } = 85;
}
