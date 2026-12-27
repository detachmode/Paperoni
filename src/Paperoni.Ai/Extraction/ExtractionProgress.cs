namespace Paperoni.Ai.Extraction;

public readonly record struct ExtractionProgress(
    ExtractionPhase Phase,
    int Attempt,
    int MaxRetries);
