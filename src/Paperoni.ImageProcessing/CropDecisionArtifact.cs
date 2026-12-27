namespace Paperoni.ImageProcessing;

public enum CropStrategy
{
    NoCrop,
    Manual
}

public sealed record CropDecisionArtifact
{
    public required string SourceFile { get; init; }
    public required CropStrategy FinalStrategy { get; init; }
    public required string Reason { get; init; }
}
