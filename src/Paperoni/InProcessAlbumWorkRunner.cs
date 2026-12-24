using System.Diagnostics;
using Paperoni.Ai;
using Paperoni.Contract;
using Paperoni.ImageProcessing;
using Paperoni.Telegram;

namespace Paperoni;

internal sealed record PublishedAlbum(string Filename, string Markdown);

internal sealed class InProcessAlbumWorkRunner(
    IPipelineService pipeline,
    [FromKeyedServices(PublisherTarget.Markdown)]
    IFilePublisher markdownPublisher,
    [FromKeyedServices(PublisherTarget.Pdf)]
    IFilePublisher pdfPublisher,
    IPdfCreator pdfCreator,
    ITelegramReplier telegram,
    WorkingDirectory workingDirectory,
    ILogger<AlbumProcessor> logger,
    AlbumProcessingSettings settings) : IAlbumWorkRunner
{
    public async Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        var albumId = item.MessageId;
        var sw = Stopwatch.StartNew();

        try
        {
            string? previousName = null;
            if (item.IsRetry)
            {
                var retryMetaData = await workingDirectory.GetData<MetaData>(albumId, stoppingToken);
                if (retryMetaData is null)
                {
                    var errorMessage = $"Unknown AlbumId {albumId} for retry.";
                    await telegram.ReplyError(albumId, errorMessage);
                    await telegram.UpdateDashboard(albumId, $"❌ Failed: {errorMessage}", getPendingCount());
                    return false;
                }

                var traceDir = workingDirectory.RequireWorkingDirectory(albumId);
                var tracePath = Path.Combine(traceDir, "traces.log");
                if (File.Exists(tracePath))
                {
                    File.Delete(tracePath);
                }

                var published = await workingDirectory.GetData<PublishedAlbum>(albumId, stoppingToken);
                previousName = published?.Filename ??
                    (await workingDirectory.GetData<PipelineResult>(albumId, stoppingToken))?.Filename;
            }

            logger.AiSummaryStarting();
            await telegram.UpdateDashboard(albumId, "🤖 AI is reading ..", getPendingCount());
            var result = await pipeline.RunAsync(albumId,
                (_, desc) => { telegram.UpdateDashboard(albumId, desc, getPendingCount()).ConfigureAwait(false); },
                stoppingToken);
            logger.AiSummaryDone();

            logger.PdfCreationStarting();
            await telegram.UpdateDashboard(albumId, "📄 Creating PDF ..", getPendingCount());
            await pdfCreator.CreatePdf(albumId,
                status => telegram.UpdateDashboard(albumId, status, getPendingCount()),
                item.ForceLlmCrop,
                stoppingToken, item.SkipCrop);
            logger.PdfCreationDone();

            if (previousName is not null)
            {
                logger.CleaningOldFiles(previousName);
                await markdownPublisher.DeletePreviousAsync(previousName, ".md", stoppingToken);
                await pdfPublisher.DeletePreviousAsync(previousName, ".pdf", stoppingToken);
            }

            logger.PublishingMarkdown();
            await telegram.UpdateDashboard(albumId, $"📤 Publishing..", getPendingCount());
            await markdownPublisher.PublishStringAsync(result.FormattedContent, result.Filename, stoppingToken);
            logger.PublishingPdf();

            var workingDir = workingDirectory.RequireWorkingDirectory(albumId);
            var pdfPath = Path.Combine(workingDir, $"{result.Filename}.pdf");
            await pdfPublisher.PublishFileAsync(pdfPath, result.Filename, stoppingToken);
            await workingDirectory.WriteData(albumId, new PublishedAlbum(result.Filename, result.FormattedContent),
                stoppingToken);

            await telegram.SetReaction(albumId, "👏");

            sw.Stop();
            var duration = sw.Elapsed.TotalSeconds;
            var testMode = settings.TestMode;
            await telegram.EditReply(albumId,
                $"""
                 ✅ Done in {FormatDuration(TimeSpan.FromSeconds(duration))} — Paperoni v{VersionInfo.Version}{(testMode ? " 🧪" : "")}

                 {result.Filename}
                 """);
            logger.AlbumComplete();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.AlbumProcessingError(e, albumId);
            await telegram.ReplyError(albumId, e.Message);
            await telegram.UpdateDashboard(albumId, $"❌ Failed: {e.Message}", getPendingCount());
            return false;
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalMinutes >= 1)
        {
            return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
        }

        return $"{duration.TotalSeconds:F1}s";
    }
}
