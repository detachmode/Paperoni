namespace Paperoni.ImageProcessing;

public interface IPdfCreator
{
    Task CreatePdf(int messageId, Func<string, Task>? statusCallback = null,
        CancellationToken cancellationToken = default, bool skipCrop = false);
}
