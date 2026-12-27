namespace Paperoni.Ai.Extraction;

public sealed record ExtractionRequest(
    string Prompt,
    Type Schema,
    IReadOnlyList<string> ImagePaths);
