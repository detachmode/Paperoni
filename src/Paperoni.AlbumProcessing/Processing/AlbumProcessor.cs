using System.Runtime;
using System.Runtime.InteropServices;
using Paperoni.Contract;
using Paperoni.Diagnostics;

namespace Paperoni.AlbumProcessing.Processing;

internal sealed partial class AlbumProcessor(
    AlbumQueue queue,
    WorkingDirectory workingDirectory,
    InProcessAlbumWorkRunner workRunner,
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
                    success = await workRunner.RunAsync(item, () => queue.PendingCount, stoppingToken);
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
                    TrimMemory();
                }
            }
        }
    }

    private static void TrimMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        if (OperatingSystem.IsLinux())
        {
            try
            {
                _ = malloc_trim(0);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "malloc_trim")]
    private static partial int malloc_trim(nuint pad);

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
