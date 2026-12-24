using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.Telegram;

namespace Paperoni;

internal sealed class AlbumProcessor(
    AlbumQueue queue,
    WorkingDirectory workingDirectory,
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
            var success = false;
            try
            {
                item = await queue.Dequeue(stoppingToken);

                albumIdAccessor.Id = item.MessageId;

                await ActivityExtensions.Tracer.TraceAsync<AlbumProcessor>(async scope =>
                {
                    scope.SetTag("isRetry", item.IsRetry);
                    scope.SetTag("forceLlmCrop", item.ForceLlmCrop);
                    scope.SetTag("skipCrop", item.SkipCrop);

                    using var _ = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = item.MessageId });
                    logger.ProcessingAlbum(item.IsRetry);
                    success = await workRunner.RunAsync(item, () => queue.PendingCount, stoppingToken);
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.AlbumProcessingFailed(e, item?.MessageId);
            }
            finally
            {
                albumIdAccessor.Id = null;
                if (item is not null)
                {
                    RecordOutcome(item.MessageId, success);
                    queue.Complete(item.MessageId);
                }
            }

            if (success && queue.PendingCount == 0)
            {
                await telegram.DeleteDashboard();
            }
        }
    }

    private void RecordOutcome(int id, bool success)
    {
        var path = Path.Combine(workingDirectory.BasePath, id.ToString());
        var marker = Path.Combine(path, "failed");
        try
        {
            if (success)
            {
                File.Delete(marker);
            }
            else if (Directory.Exists(path))
            {
                File.WriteAllText(marker, "");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to update status for album {Id}", id);
        }
    }
}
