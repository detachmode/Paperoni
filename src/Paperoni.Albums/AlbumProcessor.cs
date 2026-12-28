using Paperoni.Contract;
using Paperoni.Diagnostics;

namespace Paperoni.Albums;

/// <summary>
///     Background queue consumer that dequeues albums one at a time, delegates execution to the configured
///     <see cref="AlbumExecutor" /> (worker subprocess in the daemon, or in-process runner in tests), and
///     persists the per-album failed marker on failure.
/// </summary>
internal sealed class AlbumProcessor(
    AlbumQueue queue,
    WorkingDirectory workingDirectory,
    AlbumExecutor executeAlbum,
    AlbumIdAccessor albumIdAccessor,
    ILogger<AlbumProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            WorkItem? item = null;
            var success = false;
            var cancelled = false;
            try
            {
                item = await queue.Dequeue(stoppingToken);

                albumIdAccessor.Id = item.AlbumId;

                await ActivityExtensions.Tracer.TraceAsync<AlbumProcessor>(async scope =>
                {
                    scope.SetTag("isRetry", item.IsRetry);

                    using var _ = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = item.AlbumId });
                    logger.ProcessingAlbum(item.IsRetry);
                    success = await executeAlbum(item, () => queue.PendingCount, stoppingToken);
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            catch (Exception e)
            {
                logger.AlbumProcessingFailed(e, item?.AlbumId);
            }
            finally
            {
                albumIdAccessor.Id = null;
                if (item is not null)
                {
                    if (!cancelled)
                    {
                        RecordOutcome(item.AlbumId, success);
                    }

                    queue.Complete(item.AlbumId);
                }
            }
        }
    }

    private void RecordOutcome(int id, bool success)
    {
        var path = workingDirectory.GetAlbumDirectory(id);
        var marker = Path.Combine(path, AlbumFiles.FailedMarker);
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
