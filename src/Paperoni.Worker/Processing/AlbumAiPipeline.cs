using System.Diagnostics;
using System.Text.Json;
using Paperoni.Ai.Extraction;
using Paperoni.Albums;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.Worker.Scripting;

namespace Paperoni.Worker.Processing;

internal sealed record AlbumAiResult(string Filename, string FormattedContent);

internal sealed class AlbumAiPipeline(
    WorkingDirectory workingDirectory,
    ILogger<AlbumAiPipeline> logger,
    AlbumProcessingSettings albumSettings,
    IScriptLoader scriptLoader,
    IDocumentExtractionService extractionService)
{
    public async Task<AlbumAiResult> RunAsync(
        int albumId,
        Func<string, Task>? statusCallback = null,
        CancellationToken stoppingToken = default)
    {
        return await ActivityExtensions.Tracer.TraceAsync<AlbumAiPipeline, AlbumAiResult>(async scope =>
        {
            PipelineScript script;
            var metaData = await workingDirectory.GetData<MetaData>(albumId, stoppingToken);
            try
            {
                var globals = new ScriptGlobals(
                    string.IsNullOrWhiteSpace(metaData?.UserInstruction) ? [] : [metaData.UserInstruction],
                    DateTime.Now);

                script = await scriptLoader.LoadAsync(albumSettings.ScriptFilePath!, globals);
            }
            catch (InvalidPipelineScriptException ex)
            {
                logger.AlbumProcessingFailed(ex, albumId);
                throw;
            }

            var workingDir = workingDirectory.RequireWorkingDirectory(albumId);
            var files = FileHelpers.AlbumPages(workingDir, metaData);
            if (files.Count == 0)
            {
                throw new InvalidOperationException($"No images found for album {albumId}.");
            }

            var sw = Stopwatch.StartNew();
            var request = new ExtractionRequest(script.Prompt, script.Schema, files);

            var outcome = await extractionService.ExtractAsync(
                request,
                async (aiResponse, attempt) =>
                {
                    var responseFileName = attempt == 0 ? "aiResponse.json" : $"aiResponse_attempt{attempt + 1}.json";
                    await File.WriteAllTextAsync(
                        Path.Combine(workingDir, responseFileName), aiResponse, stoppingToken);

                    var record = DeserializeToType(aiResponse, script.Schema);
                    script.InvokeValidate(record);
                    var filename = script.InvokeGetFilename(record);
                    var formatted = script.InvokeFormat(record);

                    if (string.IsNullOrWhiteSpace(filename))
                    {
                        throw new InvalidOperationException($"GetFilename returned empty for album {albumId}");
                    }

                    if (filename != Path.GetFileName(filename) || filename.Contains('\\'))
                    {
                        throw new InvalidOperationException("GetFilename must return a filename without a directory.");
                    }

                    return new AlbumAiResult(filename, formatted);
                },
                statusCallback is null
                    ? null
                    : progress => statusCallback(FormatStatus(progress)),
                stoppingToken);

            var pipelineResult = new PipelineResult(outcome.Value.Filename,
                JsonSerializer.Deserialize<Dictionary<string, object>>(outcome.RawJson,
                    JsonSerializerOptions.Web) ?? []);

            await workingDirectory.WriteData(albumId, pipelineResult, stoppingToken);

            sw.Stop();
            scope.SetTag("fileCount", outcome.PagesSent);
            scope.SetTag("title", outcome.Value.Filename);
            scope.SetTag("length", outcome.RawJson.Length);
            scope.SetTag("latencySec", sw.Elapsed.TotalSeconds);
            scope.SetTag("attempts", outcome.Attempts);

            logger.AiSummaryCompleted(outcome.RawJson.Length, sw.Elapsed.TotalSeconds, outcome.Value.Filename);

            return outcome.Value;
        });
    }

    private static string FormatStatus(ExtractionProgress progress)
    {
        var isRetry = progress.Attempt > 0;
        return progress.Phase switch
        {
            ExtractionPhase.Thinking => isRetry
                ? $"🤖 AI retry {progress.Attempt}/{progress.MaxRetries} — thinking .."
                : "🤖 AI is thinking ..",
            ExtractionPhase.Formulating => isRetry
                ? $"🤖 AI retry {progress.Attempt}/{progress.MaxRetries} — formulating .."
                : "🤖 AI is formulating the final output ..",
            ExtractionPhase.Retrying => $"🤖 AI retry {progress.Attempt}/{progress.MaxRetries} — fixing response ..",
            _ => throw new ArgumentOutOfRangeException(nameof(progress), progress.Phase, null)
        };
    }

    private static object DeserializeToType(string json, Type type)
    {
        return JsonSerializer.Deserialize(json, type, JsonSerializerOptions.Web)
               ?? throw new InvalidOperationException($"Failed to deserialize AI response as {type.Name}");
    }
}
