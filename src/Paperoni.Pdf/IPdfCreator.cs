namespace Paperoni.Pdf;

public interface IPdfCreator
{
    Task CreatePdf(int messageId, Func<string, Task>? statusCallback = null,
        CancellationToken cancellationToken = default);
}
