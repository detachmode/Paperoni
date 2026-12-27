namespace Paperoni.Ai.Extraction;

public interface IDocumentExtractionService
{
    Task<ExtractionOutcome<T>> ExtractAsync<T>(
        ExtractionRequest request,
        Func<string, int, Task<T>> parseAndValidate,
        Func<ExtractionProgress, Task>? onProgress = null,
        CancellationToken cancellationToken = default);
}
