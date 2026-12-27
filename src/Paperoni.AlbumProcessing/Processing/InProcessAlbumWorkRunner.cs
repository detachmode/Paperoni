using System.Diagnostics;
using Paperoni.Ai;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.AlbumProcessing.Processing;

internal sealed class InProcessAlbumWorkRunner(
    IPipelineService pipeline,
    [FromKeyedServices(PublisherTarget.Markdown)]
    IFilePublisher markdownPublisher,
    [FromKeyedServices(PublisherTarget.Pdf)]
    IFilePublisher pdfPublisher,
    IPdfCreator pdfCreator,
    IAlbumNotifications notifications,
    WorkingDirectory workingDirectory,
    ILogger<AlbumProcessor> logger,
    AlbumProcessingSettings settings) : IAlbumWorkRunner
{
    public async Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        var albumId = item.MessageId;
        var sw = Stopwatch.StartNew();
        var startedAt = DateTime.UtcNow;
        var albumDir = Path.Combine(workingDirectory.BasePath, albumId.ToString());
        var activeStep = "ai";
        double? aiSec = null;
        double? pdfSec = null;
        double? pubSec = null;

        void PersistStatus(string stage, string message, string aiState, string pdfState, string pubState,
            string? error = null, DateTime? completedAt = null, double? totalSec = null)
        {
            AlbumStatusStore.Write(albumDir, new AlbumStatusReport(
                Stage: stage,
                Message: message,
                StartedAtUtc: startedAt,
                CompletedAtUtc: completedAt,
                DurationSeconds: totalSec,
                Error: error,
                Steps:
                [
                    new AlbumStepStatus("upload", "Uploaded", "done"),
                    new AlbumStepStatus("ai", "AI summary", aiState, aiSec),
                    new AlbumStepStatus("pdf", "PDF", pdfState, pdfSec),
                    new AlbumStepStatus("publish", "Publish", pubState, pubSec)
                ]));
        }

        try
        {
            string? previousName = null;
            if (item.IsRetry)
            {
                var retryMetaData = await workingDirectory.GetData<MetaData>(albumId, stoppingToken);
                if (retryMetaData is null)
                {
                    var errorMessage = $"Unknown AlbumId {albumId} for retry.";
                    await notifications.ReplyError(albumId, errorMessage);
                    await notifications.UpdateDashboard(albumId, $"❌ Failed: {errorMessage}", getPendingCount());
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
            activeStep = "ai";
            PersistStatus("AI summary", "AI is reading document...", "running", "pending", "pending");
            await notifications.UpdateDashboard(albumId, "🤖 AI is reading ..", getPendingCount());
            var aiSw = Stopwatch.StartNew();
            var result = await pipeline.RunAsync(albumId,
                (_, desc) =>
                {
                    PersistStatus("AI summary", AlbumStatusStore.CleanStageMessage(desc), "running", "pending", "pending");
                    notifications.UpdateDashboard(albumId, desc, getPendingCount()).ConfigureAwait(false);
                },
                stoppingToken);
            aiSec = Math.Round(aiSw.Elapsed.TotalSeconds, 2);
            logger.AiSummaryDone();

            logger.PdfCreationStarting();
            activeStep = "pdf";
            PersistStatus("PDF", "Creating PDF...", "done", "running", "pending");
            await notifications.UpdateDashboard(albumId, "📄 Creating PDF ..", getPendingCount());
            var pdfSw = Stopwatch.StartNew();
            await pdfCreator.CreatePdf(albumId,
                status =>
                {
                    PersistStatus("PDF", AlbumStatusStore.CleanStageMessage(status), "done", "running", "pending");
                    return notifications.UpdateDashboard(albumId, status, getPendingCount());
                },
                stoppingToken, item.SkipCrop);
            pdfSec = Math.Round(pdfSw.Elapsed.TotalSeconds, 2);
            logger.PdfCreationDone();

            if (previousName is not null)
            {
                logger.CleaningOldFiles(previousName);
                await markdownPublisher.DeletePreviousAsync(previousName, ".md", stoppingToken);
                await pdfPublisher.DeletePreviousAsync(previousName, ".pdf", stoppingToken);
            }

            logger.PublishingMarkdown();
            activeStep = "publish";
            PersistStatus("Publish", "Publishing PDF and Markdown...", "done", "done", "running");
            await notifications.UpdateDashboard(albumId, $"📤 Publishing..", getPendingCount());
            var pubSw = Stopwatch.StartNew();
            await markdownPublisher.PublishStringAsync(result.FormattedContent, result.Filename, stoppingToken);
            logger.PublishingPdf();

            var workingDir = workingDirectory.RequireWorkingDirectory(albumId);
            var pdfPath = Path.Combine(workingDir, $"{result.Filename}.pdf");
            await pdfPublisher.PublishFileAsync(pdfPath, result.Filename, stoppingToken);
            await workingDirectory.WriteData(albumId, new PublishedAlbum(result.Filename, result.FormattedContent),
                stoppingToken);
            pubSec = Math.Round(pubSw.Elapsed.TotalSeconds, 2);

            await notifications.SetReaction(albumId, "👏");

            sw.Stop();
            var duration = Math.Round(sw.Elapsed.TotalSeconds, 2);
            PersistStatus("Done", $"Done in {AlbumStatusStore.FormatDuration(duration)}", "done", "done", "done",
                completedAt: DateTime.UtcNow, totalSec: duration);
            var testMode = settings.TestMode;
            await notifications.EditReply(albumId,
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
            sw.Stop();
            var duration = Math.Round(sw.Elapsed.TotalSeconds, 2);
            PersistStatus(
                "Failed",
                e.Message,
                activeStep == "ai" ? "failed" : "done",
                activeStep == "pdf" ? "failed" : activeStep == "publish" ? "done" : "pending",
                activeStep == "publish" ? "failed" : "pending",
                error: e.Message,
                totalSec: duration);
            logger.AlbumProcessingError(e, albumId);
            await notifications.ReplyError(albumId, e.Message);
            await notifications.UpdateDashboard(albumId, $"❌ Failed: {e.Message}", getPendingCount());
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
