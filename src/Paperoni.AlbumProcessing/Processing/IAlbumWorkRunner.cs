using Paperoni.Contract;

namespace Paperoni.AlbumProcessing.Processing;

internal interface IAlbumWorkRunner
{
    Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken);
}
