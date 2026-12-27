using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Paperoni.Ai.UsageMetric;

internal sealed class UsageTrackingChatClient(
    IChatClient innerClient,
    Uri endpoint,
    string model,
    string? apiKey,
    string pipeline,
    string workingDirBasePath,
    Func<CancellationToken, Task<ModelPricing>>? pricingResolver = null) : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await base.GetResponseAsync(messages, options, cancellationToken);
            var input = response.Usage?.InputTokenCount ?? 0;
            var cached = response.Usage?.CachedInputTokenCount ?? 0;
            var output = response.Usage?.OutputTokenCount ?? 0;
            await RecordAsync("ok", input, cached, output);
            return response;
        }
        catch
        {
            LlmUsageLedger.Append(workingDirBasePath, pipeline, model, "error", 0, 0, 0, 0);
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        long input = 0;
        long cached = 0;
        long output = 0;
        var succeeded = false;

        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                foreach (var content in update.Contents)
                {
                    if (content is UsageContent uc)
                    {
                        input = uc.Details.InputTokenCount ?? input;
                        cached = uc.Details.CachedInputTokenCount ?? cached;
                        output = uc.Details.OutputTokenCount ?? output;
                    }
                }

                yield return update;
            }

            succeeded = true;
        }
        finally
        {
            await RecordAsync(succeeded ? "ok" : "error", input, cached, output);
        }
    }

    private async Task RecordAsync(string outcome, long input, long cached, long output)
    {
        var pricing = pricingResolver is not null
            ? await pricingResolver(CancellationToken.None)
            : await LlmModelPricing.GetPricingAsync(endpoint, model, apiKey, workingDirBasePath);
        var cost = pricing.CalculateCostUsd(input, cached, output);
        LlmUsageLedger.Append(workingDirBasePath, pipeline, model, outcome, input, cached, output, cost);
    }
}
