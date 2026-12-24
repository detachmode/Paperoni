using Paperoni.Contract;

namespace Paperoni;

internal interface IAlbumWorkRunner
{
    Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken);
}
