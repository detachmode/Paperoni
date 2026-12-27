using System.Diagnostics;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Pdf;

namespace Paperoni.AlbumProcessing.Processing;

internal sealed class InProcessAlbumWorkRunner(
    AlbumAiPipeline aiPipeline,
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
        var progress = new AlbumProgress(workingDirectory.GetAlbumDirectory(albumId));

        try
        {
            string? previousName = null;
            if (item.IsRetry)
            {
                var retry = await PrepareRetryAsync(albumId, stoppingToken);
                if (!retry.IsValid)
                {
                    await FailAsync(albumId, retry.ErrorMessage ?? $"Unknown AlbumId {albumId} for retry.",
                        progress, getPendingCount);
                    return false;
                }

                previousName = retry.PreviousName;
            }

            var result = await RunAiSummaryAsync(albumId, progress, getPendingCount, stoppingToken);
            await RunPdfCreationAsync(albumId, progress, getPendingCount, stoppingToken);
            await PublishAsync(albumId, result, previousName, progress, getPendingCount, stoppingToken);

            await notifications.SetReaction(albumId, "👏");
            var durationText = progress.Complete();
            await notifications.EditReply(albumId,
                $"""
                 ✅ Done in {durationText} — Paperoni v{VersionInfo.Version}{(settings.TestMode ? " 🧪" : "")}

                 {result.Filename}
                 """);
            logger.AlbumComplete();
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.AlbumProcessingFailed(e, albumId);
            await FailAsync(albumId, e.Message, progress, getPendingCount);
            return false;
        }
    }

    private async Task<(bool IsValid, string? PreviousName, string? ErrorMessage)> PrepareRetryAsync(
        int albumId, CancellationToken stoppingToken)
    {
        var metaData = await workingDirectory.GetData<MetaData>(albumId, stoppingToken);
        if (metaData is null)
        {
            return (false, null, $"Unknown AlbumId {albumId} for retry.");
        }

        var albumDir = workingDirectory.GetAlbumDirectory(albumId);
        if (FileHelpers.AlbumPages(albumDir, metaData).Count == 0)
        {
            return (false, null, $"No images found for album {albumId}.");
        }

        var tracePath = Path.Combine(albumDir, AlbumFiles.TracesLog);
        File.Delete(tracePath);

        var previousName = (await workingDirectory.GetData<PublishedAlbum>(albumId, stoppingToken))?.Filename
                           ?? (await workingDirectory.GetData<PipelineResult>(albumId, stoppingToken))?.Filename;

        return (true, previousName, null);
    }

    private async Task<AlbumAiResult> RunAiSummaryAsync(
        int albumId, AlbumProgress progress, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        logger.AiSummaryStarting();
        progress.Start(AlbumStepId.Ai, "AI is reading document...");
        await notifications.UpdateDashboard(albumId, "🤖 AI is reading ..", getPendingCount());

        var result = await aiPipeline.RunAsync(albumId,
            desc =>
            {
                progress.Update(desc);
                return notifications.UpdateDashboard(albumId, desc, getPendingCount());
            },
            stoppingToken);

        progress.CompleteStep();
        logger.AiSummaryDone();
        return result;
    }

    private async Task RunPdfCreationAsync(
        int albumId, AlbumProgress progress, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        logger.PdfCreationStarting();
        progress.Start(AlbumStepId.Pdf, "Creating PDF...");
        await notifications.UpdateDashboard(albumId, "📄 Creating PDF ..", getPendingCount());

        await pdfCreator.CreatePdf(albumId,
            status =>
            {
                progress.Update(status);
                return notifications.UpdateDashboard(albumId, status, getPendingCount());
            },
            stoppingToken);

        progress.CompleteStep();
        logger.PdfCreationDone();
    }

    private async Task PublishAsync(
        int albumId, AlbumAiResult result, string? previousName, AlbumProgress progress,
        Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        if (previousName is not null)
        {
            logger.CleaningOldFiles(previousName);
            await markdownPublisher.DeletePreviousAsync(previousName, FileExtensions.Markdown, stoppingToken);
            await pdfPublisher.DeletePreviousAsync(previousName, FileExtensions.Pdf, stoppingToken);
        }

        logger.PublishingMarkdown();
        progress.Start(AlbumStepId.Publish, "Publishing PDF and Markdown...");
        await notifications.UpdateDashboard(albumId, "📤 Publishing..", getPendingCount());

        await markdownPublisher.PublishStringAsync(result.FormattedContent, result.Filename, stoppingToken);

        logger.PublishingPdf();
        var pdfPath = Path.Combine(workingDirectory.RequireWorkingDirectory(albumId),
            $"{result.Filename}{FileExtensions.Pdf}");
        await pdfPublisher.PublishFileAsync(pdfPath, result.Filename, stoppingToken);
        await workingDirectory.WriteData(albumId, new PublishedAlbum(result.Filename, result.FormattedContent),
            stoppingToken);

        progress.CompleteStep();
    }

    private async Task FailAsync(
        int albumId, string errorMessage, AlbumProgress progress, Func<int> getPendingCount)
    {
        progress.Fail(errorMessage);
        await notifications.ReplyError(albumId, errorMessage);
        await notifications.UpdateDashboard(albumId, $"❌ Failed: {errorMessage}", getPendingCount());
    }

    private sealed class AlbumProgress(string albumDir)
    {
        private readonly Dictionary<AlbumStepId, double> _durations = [];
        private readonly DateTime _startedAtUtc = DateTime.UtcNow;
        private readonly Stopwatch _stepSw = new();
        private readonly Stopwatch _totalSw = Stopwatch.StartNew();
        private AlbumStepId? _activeStep;

        public void Start(AlbumStepId step, string message)
        {
            _activeStep = step;
            _stepSw.Restart();
            Persist(ToStage(step), message);
        }

        public void Update(string rawMessage)
        {
            if (_activeStep is { } step)
            {
                Persist(ToStage(step), AlbumStatusStore.CleanStageMessage(rawMessage));
            }
        }

        public void CompleteStep()
        {
            if (_activeStep is { } step)
            {
                _stepSw.Stop();
                _durations[step] = Math.Round(_stepSw.Elapsed.TotalSeconds, 2);
            }
        }

        public string Complete()
        {
            _totalSw.Stop();
            var duration = Math.Round(_totalSw.Elapsed.TotalSeconds, 2);
            var durationText = AlbumStatusStore.FormatDuration(duration);
            Persist(AlbumStage.Done, $"Done in {durationText}", completedAt: DateTime.UtcNow, totalSec: duration);
            return durationText;
        }

        public void Fail(string error)
        {
            _totalSw.Stop();
            var duration = Math.Round(_totalSw.Elapsed.TotalSeconds, 2);
            Persist(AlbumStage.Failed, error, error, totalSec: duration);
        }

        private void Persist(AlbumStage stage, string message, string? error = null,
            DateTime? completedAt = null, double? totalSec = null)
        {
            AlbumStatusStore.Write(albumDir, new AlbumStatusReport(
                stage,
                message,
                _startedAtUtc,
                completedAt,
                totalSec,
                error,
                [
                    new AlbumStepStatus(AlbumStepId.Upload, AlbumStepLabels.Uploaded, AlbumStepState.Done),
                    BuildStep(AlbumStepId.Ai, AlbumStepLabels.AiSummary, stage),
                    BuildStep(AlbumStepId.Pdf, AlbumStepLabels.Pdf, stage),
                    BuildStep(AlbumStepId.Publish, AlbumStepLabels.Publish, stage)
                ]));
        }

        private AlbumStepStatus BuildStep(AlbumStepId step, string label, AlbumStage stage)
        {
            var state = stage switch
            {
                AlbumStage.Done => AlbumStepState.Done,
                _ when _activeStep is null => AlbumStepState.Pending,
                _ when step < _activeStep => AlbumStepState.Done,
                _ when step == _activeStep => stage == AlbumStage.Failed
                    ? AlbumStepState.Failed
                    : AlbumStepState.Running,
                _ => AlbumStepState.Pending
            };

            return new AlbumStepStatus(step, label, state, _durations.TryGetValue(step, out var sec) ? sec : null);
        }

        private static AlbumStage ToStage(AlbumStepId step)
        {
            return step switch
            {
                AlbumStepId.Ai => AlbumStage.AiSummary,
                AlbumStepId.Pdf => AlbumStage.Pdf,
                AlbumStepId.Publish => AlbumStage.Publish,
                _ => throw new ArgumentOutOfRangeException(nameof(step), step, null)
            };
        }
    }
}
