using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.Telegram;

namespace Paperoni;

internal sealed class AlbumProcessor(
    AlbumQueue queue,
    IAlbumWorkRunner workRunner,
    ITelegramReplier telegram,
    AlbumIdAccessor albumIdAccessor,
    ILogger<AlbumProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            WorkItem? item = null;
            bool success = false;
            try
            {
                item = await queue.Dequeue(stoppingToken);

                albumIdAccessor.Id = item.MessageId;

                await ActivityExtensions.Tracer.TraceAsync<AlbumProcessor>(async scope =>
                {
                    scope.SetTag("isRetry", item.IsRetry);
                    scope.SetTag("forceLlmCrop", item.ForceLlmCrop);

                    using var _ = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = item.MessageId });
                    logger.ProcessingAlbum(item.IsRetry);
                    success = await workRunner.RunAsync(item, () => queue.PendingCount, stoppingToken);
                });

                albumIdAccessor.Id = null;
            }
            catch (OperationCanceledException)
            {
                albumIdAccessor.Id = null;
                break;
            }
            catch (Exception e)
            {
                albumIdAccessor.Id = null;
                logger.AlbumProcessingFailed(e, item?.MessageId);
            }

            if (success && queue.PendingCount == 0)
            {
                await telegram.DeleteDashboard();
            }
        }
    }
}
