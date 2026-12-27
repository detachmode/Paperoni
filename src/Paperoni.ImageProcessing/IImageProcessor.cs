using Paperoni.Contract;

namespace Paperoni.ImageProcessing;

public interface IImageProcessor
{
    Task<List<byte[]>> AutoCorrect(IReadOnlyList<string> originalImages, MetaData? metadata,
        string workingDirectoryPath, Func<string, Task>? statusCallback = null,
        CancellationToken cancellationToken = default);
}
