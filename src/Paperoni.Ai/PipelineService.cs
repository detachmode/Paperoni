using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;
using Paperoni.Diagnostics;

namespace Paperoni.Ai;

internal sealed class PipelineService(
    WorkingDirectory workingDirectory,
    ILogger<PipelineService> logger,
    AiSettings aiSettings,
    IScriptLoader scriptLoader,
    IChatClient chatClient)
    : IPipelineService
{
    private readonly int _timeoutSeconds = aiSettings.TimeoutSeconds;
    private readonly int _maxRetries = aiSettings.MaxRetries;

    public async Task<PipelineRunResult> RunAsync(
        int albumId,
        Func<DebugOutputType, string, Task>? statusCallback = null,
        CancellationToken stoppingToken = default)
    {
        return await ActivityExtensions.Tracer.TraceAsync<PipelineService, PipelineRunResult>(async scope =>
        {
            PipelineScript script;
            var metaData = await workingDirectory.GetData<MetaData>(albumId, stoppingToken);
            try
            {
                var globals = new ScriptGlobals(
                    metaData?.Caption.Where(c => c is not null).Cast<string>().ToList() ?? [],
                    DateTime.Now);

                script = await scriptLoader.LoadAsync(aiSettings.ScriptFilePath!, globals);
            }
            catch (InvalidPipelineScriptException ex)
            {
                logger.AlbumProcessingError(ex, albumId);
                throw;
            }
            var workingDir = workingDirectory.RequireWorkingDirectory(albumId);
            var files = FileHelpers.AlbumPages(workingDir, metaData)
                .Take(aiSettings.MaxPages)
                .ToList();

            scope.SetTag("fileCount", files.Count);
            var fileContents = new List<DataContent>(files.Count);
            foreach (var f in files)
            {
                fileContents.Add(new DataContent(
                    await File.ReadAllBytesAsync(f, stoppingToken),
                    FileHelpers.GetMediaType(f)));
            }

            var chatOptions = new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema(
                    script.Schema,
                    schemaName: script.Schema.Name,
                    schemaDescription: "Follow the script-defined property rules explicitly."
                )
            };

            var conversation = BuildInitialConversation(script.Prompt, fileContents);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Exception? lastError = null;

            for (var attempt = 0; attempt <= _maxRetries; attempt++)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

                DebugOutputType? lastDebugType = null;
                var isRetry = attempt > 0;

                string? aiResponse;
                try
                {
                    aiResponse = await AskWithFilesAsync(conversation, chatOptions,
                        async (t, _) =>
                        {
                            if (lastDebugType == t)
                            {
                                return;
                            }

                            lastDebugType = t;
                            var statusMessage = t switch
                            {
                                DebugOutputType.Reasoning => isRetry
                                    ? $"🤖 AI retry {attempt}/{_maxRetries} — thinking .."
                                    : "🤖 AI is thinking ..",
                                DebugOutputType.PartialOutput => isRetry
                                    ? $"🤖 AI retry {attempt}/{_maxRetries} — formulating .."
                                    : "🤖 AI is formulating the final output ..",
                                _ => null
                            };

                            if (statusMessage is not null && statusCallback is not null)
                            {
                                await statusCallback(t, statusMessage);
                            }
                        }, timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"AI summary timed out after {_timeoutSeconds} seconds.");
                }

                var responseFileName = attempt == 0 ? "aiResponse.json" : $"aiResponse_attempt{attempt + 1}.json";
                await File.WriteAllTextAsync(
                    Path.Combine(workingDir, responseFileName), aiResponse, stoppingToken);

                try
                {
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

                    var pipelineResult = new PipelineResult(filename,
                        JsonSerializer.Deserialize<Dictionary<string, object>>(aiResponse,
                            JsonSerializerOptions.Web) ?? []);

                    await workingDirectory.WriteData(albumId, pipelineResult, stoppingToken);

                    sw.Stop();
                    scope.SetTag("title", filename);
                    scope.SetTag("length", aiResponse.Length);
                    scope.SetTag("latencySec", sw.Elapsed.TotalSeconds);
                    scope.SetTag("attempts", attempt + 1);

                    logger.AiSummaryCompleted(aiResponse.Length, sw.Elapsed.TotalSeconds, filename);

                    return new PipelineRunResult(filename, formatted);
                }
                catch (Exception ex) when (
                    ex is JsonException or InvalidPipelineScriptException or InvalidOperationException or ValidationException)
                {
                    lastError = ex;
                    logger.AiRetryDeserialization(attempt + 1, _maxRetries + 1, ex.Message);

                    if (attempt < _maxRetries)
                    {
                        logger.AiRetryAttempt(attempt + 1, _maxRetries);
                        if (statusCallback is not null)
                        {
                            await statusCallback(DebugOutputType.PartialOutput,
                                $"🤖 AI retry {attempt + 1}/{_maxRetries} — fixing response ..");
                        }

                        conversation.Add(new ChatMessage(ChatRole.Assistant, aiResponse));

                        var retryPrompt = ex is ValidationException validationEx
                            ? BuildValidationRetryPrompt(validationEx.Failures, aiResponse)
                            : BuildRetryPrompt(ex.Message, aiResponse);

                        conversation.Add(new ChatMessage(ChatRole.User, retryPrompt));
                    }
                }
            }

            throw lastError!;
        });
    }

    private static List<ChatMessage> BuildInitialConversation(string prompt, IEnumerable<DataContent> files)
    {
        var message = new ChatMessage(ChatRole.User, prompt);
        foreach (var file in files)
        {
            message.Contents.Add(file);
        }

        return [message];
    }

    private static string BuildRetryPrompt(string error, string badResponse)
    {
        return $"""
            Your previous response could not be deserialized. Fix the JSON to match the schema.

            Error: {error}

            Your previous response:
            {badResponse}

            Respond with corrected JSON only. Do not include any explanation.
            """;
    }

    private static string BuildValidationRetryPrompt(IReadOnlyList<string> failures, string badResponse)
    {
        var failureList = string.Join(Environment.NewLine, failures.Select(f => $"- {f}"));
        return $"""
            Your previous response was parsed but failed validation. Fix these issues:

            {failureList}

            Your previous response:
            {badResponse}

            Respond with corrected JSON only. Do not include any explanation.
            """;
    }

    private async Task<string> AskWithFilesAsync(
        List<ChatMessage> conversation,
        ChatOptions chatOptions,
        Func<DebugOutputType, string, Task>? debugOutput = null,
        CancellationToken cancellationToken = default)
    {
        var sawFirstChunk = false;
        var st = System.Diagnostics.Stopwatch.StartNew();
        var fullResponse = new StringBuilder();
        var sentPartialOutput = false;
        var chunkCount = 0;

        await foreach (var update in chatClient.GetStreamingResponseAsync(conversation,
                           chatOptions, cancellationToken))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                fullResponse.Append(update.Text);
                chunkCount++;
            }

            if (!sentPartialOutput && !string.IsNullOrWhiteSpace(update.Text))
            {
                if (debugOutput is not null)
                {
                    await debugOutput(DebugOutputType.PartialOutput, update.Text);
                }

                sentPartialOutput = true;
            }

            var reasoning = update.Contents.OfType<TextReasoningContent>().FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(reasoning?.Text) && debugOutput is not null)
            {
                await debugOutput(DebugOutputType.Reasoning, reasoning.Text);
            }

            if (!sawFirstChunk)
            {
                sawFirstChunk = true;
                logger.TimeToFirstChunk(st.ElapsedMilliseconds);
            }
        }

        logger.AiStreamingDone(chunkCount, st.Elapsed.TotalSeconds);
        return fullResponse.ToString();
    }

    private static object DeserializeToType(string json, Type type)
    {
        return JsonSerializer.Deserialize(json, type, JsonSerializerOptions.Web)
               ?? throw new InvalidOperationException($"Failed to deserialize AI response as {type.Name}");
    }
}
