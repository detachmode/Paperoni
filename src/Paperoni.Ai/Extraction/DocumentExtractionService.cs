using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;

namespace Paperoni.Ai.Extraction;

internal sealed class DocumentExtractionService(
    AiSettings aiSettings,
    IChatClient chatClient,
    ILogger<DocumentExtractionService> logger) : IDocumentExtractionService
{
    private readonly int _maxPages = aiSettings.MaxPages;
    private readonly int _maxRetries = aiSettings.MaxRetries;
    private readonly int _timeoutSeconds = aiSettings.TimeoutSeconds;

    public async Task<ExtractionOutcome<T>> ExtractAsync<T>(
        ExtractionRequest request,
        Func<string, int, Task<T>> parseAndValidate,
        Func<ExtractionProgress, Task>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var images = await LoadImagesAsync(request.ImagePaths, cancellationToken);
        var chatOptions = CreateChatOptions(request.Schema);
        var conversation = BuildInitialConversation(request.Prompt, images);

        for (var attempt = 0; attempt <= _maxRetries; attempt++)
        {
            var aiResponse = await StreamResponseAsync(
                conversation, chatOptions, attempt, onProgress, cancellationToken);

            try
            {
                var value = await parseAndValidate(aiResponse, attempt);
                return new ExtractionOutcome<T>(value, aiResponse, images.Count, attempt + 1);
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                logger.AiRetryDeserialization(attempt + 1, _maxRetries + 1, ex.Message);
                if (attempt == _maxRetries)
                {
                    throw;
                }

                await PrepareRetryAsync(conversation, aiResponse, ex, attempt + 1, onProgress);
            }
        }

        throw new UnreachableException();
    }

    private async Task<List<DataContent>> LoadImagesAsync(
        IReadOnlyList<string> imagePaths,
        CancellationToken cancellationToken)
    {
        var selectedPaths = imagePaths.Take(_maxPages).ToList();
        if (selectedPaths.Count == 0)
        {
            throw new InvalidOperationException("No images provided for extraction.");
        }

        var contents = new List<DataContent>(selectedPaths.Count);
        foreach (var path in selectedPaths)
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            contents.Add(new DataContent(bytes, FileHelpers.GetMediaType(path)));
        }

        return contents;
    }

    private static ChatOptions CreateChatOptions(Type schema)
    {
        return new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                schema,
                schemaName: schema.Name,
                schemaDescription: "Follow the script-defined property rules explicitly.")
        };
    }

    private static List<ChatMessage> BuildInitialConversation(string prompt, IEnumerable<DataContent> images)
    {
        var message = new ChatMessage(ChatRole.User, prompt);
        foreach (var image in images)
        {
            message.Contents.Add(image);
        }

        return [message];
    }

    private static bool IsRetryable(Exception ex)
    {
        return ex is JsonException or InvalidPipelineScriptException or InvalidOperationException
            or ValidationException;
    }

    private async Task PrepareRetryAsync(
        List<ChatMessage> conversation,
        string badResponse,
        Exception error,
        int nextAttempt,
        Func<ExtractionProgress, Task>? onProgress)
    {
        logger.AiRetryAttempt(nextAttempt, _maxRetries);
        if (onProgress is not null)
        {
            await onProgress(new ExtractionProgress(ExtractionPhase.Retrying, nextAttempt, _maxRetries));
        }

        conversation.Add(new ChatMessage(ChatRole.Assistant, badResponse));

        var retryPrompt = error is ValidationException validationEx
            ? BuildValidationRetryPrompt(validationEx.Failures, badResponse)
            : BuildRetryPrompt(error.Message, badResponse);

        conversation.Add(new ChatMessage(ChatRole.User, retryPrompt));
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

    private async Task<string> StreamResponseAsync(
        List<ChatMessage> conversation,
        ChatOptions chatOptions,
        int attempt,
        Func<ExtractionProgress, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

        var sawFirstChunk = false;
        var st = Stopwatch.StartNew();
        var fullResponse = new StringBuilder();
        var chunkCount = 0;
        ExtractionPhase? lastPhase = null;

        try
        {
            await foreach (var update in chatClient.GetStreamingResponseAsync(
                               conversation, chatOptions, timeoutCts.Token))
            {
                if (!string.IsNullOrEmpty(update.Text))
                {
                    fullResponse.Append(update.Text);
                    chunkCount++;
                }

                if (!string.IsNullOrWhiteSpace(update.Text))
                {
                    await ReportPhaseAsync(ExtractionPhase.Formulating);
                }
                else if (update.Contents.OfType<TextReasoningContent>()
                         .Any(r => !string.IsNullOrWhiteSpace(r.Text)))
                {
                    await ReportPhaseAsync(ExtractionPhase.Thinking);
                }

                if (!sawFirstChunk)
                {
                    sawFirstChunk = true;
                    logger.TimeToFirstChunk(st.ElapsedMilliseconds);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"AI summary timed out after {_timeoutSeconds} seconds.");
        }

        logger.AiStreamingDone(chunkCount, st.Elapsed.TotalSeconds);
        return fullResponse.ToString();

        async Task ReportPhaseAsync(ExtractionPhase phase)
        {
            if (lastPhase == phase || onProgress is null)
            {
                return;
            }

            lastPhase = phase;
            await onProgress(new ExtractionProgress(phase, attempt, _maxRetries));
        }
    }
}
