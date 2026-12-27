namespace Paperoni.Ai.Extraction;

public sealed record ExtractionOutcome<T>(
    T Value,
    string RawJson,
    int PagesSent,
    int Attempts);
