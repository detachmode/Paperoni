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
    ILogger<InProcessAlbumWorkRunner> logger,
    AlbumProcessingSettings settings) : IAlbumWorkRunner
{
    public async Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        var albumId = item.MessageId;
        var sw = Stopwatch.StartNew();
        var startedAt = DateTime.UtcNow;
        var albumDir = workingDirectory.GetAlbumDirectory(albumId);
        var activeStep = AlbumStepId.Ai;
        double? aiSec = null;
        double? pdfSec = null;
        double? pubSec = null;

        void PersistStatus(AlbumStage stage, string message, AlbumStepState aiState, AlbumStepState pdfState, AlbumStepState pubState,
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
                    new AlbumStepStatus(AlbumStepId.Upload, AlbumStepLabels.Uploaded, AlbumStepState.Done),
                    new AlbumStepStatus(AlbumStepId.Ai, AlbumStepLabels.AiSummary, aiState, aiSec),
                    new AlbumStepStatus(AlbumStepId.Pdf, AlbumStepLabels.Pdf, pdfState, pdfSec),
                    new AlbumStepStatus(AlbumStepId.Publish, AlbumStepLabels.Publish, pubState, pubSec)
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
                var tracePath = Path.Combine(traceDir, AlbumFiles.TracesLog);
                if (File.Exists(tracePath))
                {
                    File.Delete(tracePath);
                }

                var published = await workingDirectory.GetData<PublishedAlbum>(albumId, stoppingToken);
                previousName = published?.Filename ??
                    (await workingDirectory.GetData<PipelineResult>(albumId, stoppingToken))?.Filename;
            }

            logger.AiSummaryStarting();
            activeStep = AlbumStepId.Ai;
            PersistStatus(AlbumStage.AiSummary, "AI is reading document...", AlbumStepState.Running, AlbumStepState.Pending, AlbumStepState.Pending);
            await notifications.UpdateDashboard(albumId, "🤖 AI is reading ..", getPendingCount());
            var aiSw = Stopwatch.StartNew();
            var pendingNotification = Task.CompletedTask;
            var result = await pipeline.RunAsync(albumId,
                (_, desc) =>
                {
                    PersistStatus(AlbumStage.AiSummary, AlbumStatusStore.CleanStageMessage(desc), AlbumStepState.Running, AlbumStepState.Pending, AlbumStepState.Pending);
                    pendingNotification = pendingNotification.ContinueWith(
                        _ => notifications.UpdateDashboard(albumId, desc, getPendingCount()),
                        CancellationToken.None,
                        TaskContinuationOptions.None,
                        TaskScheduler.Default).Unwrap();
                },
                stoppingToken);
            await pendingNotification;
            aiSec = Math.Round(aiSw.Elapsed.TotalSeconds, 2);
            logger.AiSummaryDone();

            logger.PdfCreationStarting();
            activeStep = AlbumStepId.Pdf;
            PersistStatus(AlbumStage.Pdf, "Creating PDF...", AlbumStepState.Done, AlbumStepState.Running, AlbumStepState.Pending);
            await notifications.UpdateDashboard(albumId, "📄 Creating PDF ..", getPendingCount());
            var pdfSw = Stopwatch.StartNew();
            await pdfCreator.CreatePdf(albumId,
                status =>
                {
                    PersistStatus(AlbumStage.Pdf, AlbumStatusStore.CleanStageMessage(status), AlbumStepState.Done, AlbumStepState.Running, AlbumStepState.Pending);
                    return notifications.UpdateDashboard(albumId, status, getPendingCount());
                },
                stoppingToken, item.SkipCrop);
            pdfSec = Math.Round(pdfSw.Elapsed.TotalSeconds, 2);
            logger.PdfCreationDone();

            if (previousName is not null)
            {
                logger.CleaningOldFiles(previousName);
                await markdownPublisher.DeletePreviousAsync(previousName, FileExtensions.Markdown, stoppingToken);
                await pdfPublisher.DeletePreviousAsync(previousName, FileExtensions.Pdf, stoppingToken);
            }

            logger.PublishingMarkdown();
            activeStep = AlbumStepId.Publish;
            PersistStatus(AlbumStage.Publish, "Publishing PDF and Markdown...", AlbumStepState.Done, AlbumStepState.Done, AlbumStepState.Running);
            await notifications.UpdateDashboard(albumId, $"📤 Publishing..", getPendingCount());
            var pubSw = Stopwatch.StartNew();
            await markdownPublisher.PublishStringAsync(result.FormattedContent, result.Filename, stoppingToken);
            logger.PublishingPdf();

            var workingDir = workingDirectory.RequireWorkingDirectory(albumId);
            var pdfPath = Path.Combine(workingDir, $"{result.Filename}{FileExtensions.Pdf}");
            await pdfPublisher.PublishFileAsync(pdfPath, result.Filename, stoppingToken);
            await workingDirectory.WriteData(albumId, new PublishedAlbum(result.Filename, result.FormattedContent),
                stoppingToken);
            pubSec = Math.Round(pubSw.Elapsed.TotalSeconds, 2);

            await notifications.SetReaction(albumId, "👏");

            sw.Stop();
            var duration = Math.Round(sw.Elapsed.TotalSeconds, 2);
            var durationText = AlbumStatusStore.FormatDuration(duration);
            PersistStatus(AlbumStage.Done, $"Done in {durationText}", AlbumStepState.Done, AlbumStepState.Done, AlbumStepState.Done,
                completedAt: DateTime.UtcNow, totalSec: duration);
            var testMode = settings.TestMode;
            await notifications.EditReply(albumId,
                $"""
                 ✅ Done in {durationText} — Paperoni v{VersionInfo.Version}{(testMode ? " 🧪" : "")}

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
                AlbumStage.Failed,
                e.Message,
                activeStep == AlbumStepId.Ai ? AlbumStepState.Failed : AlbumStepState.Done,
                activeStep == AlbumStepId.Pdf ? AlbumStepState.Failed : activeStep == AlbumStepId.Publish ? AlbumStepState.Done : AlbumStepState.Pending,
                activeStep == AlbumStepId.Publish ? AlbumStepState.Failed : AlbumStepState.Pending,
                error: e.Message,
                totalSec: duration);
            logger.AlbumProcessingError(e, albumId);
            await notifications.ReplyError(albumId, e.Message);
            await notifications.UpdateDashboard(albumId, $"❌ Failed: {e.Message}", getPendingCount());
            return false;
        }
    }
}
