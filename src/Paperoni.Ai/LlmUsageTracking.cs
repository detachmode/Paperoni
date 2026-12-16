using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Paperoni.Ai;

public sealed record LlmUsageRecord(
    DateTimeOffset TimestampUtc,
    string Pipeline,
    string Model,
    string Outcome,
    long InputTokens,
    long OutputTokens,
    double CostUsd);

public static class LlmUsageLedger
{
    public const string FileName = "llm-usage.jsonl";

    public static string GetLedgerPath(string workingDirBasePath) =>
        Path.Combine(workingDirBasePath, FileName);

    public static void Append(string workingDirBasePath, string pipeline, string model, string outcome, long inputTokens, long outputTokens)
    {
        try
        {
            Directory.CreateDirectory(workingDirBasePath);
            var safePipeline = NormalizeLabel(pipeline);
            var safeModel = NormalizeLabel(model);
            var safeOutcome = NormalizeLabel(outcome);
            var safeIn = Math.Max(0, inputTokens);
            var safeOut = Math.Max(0, outputTokens);
            var cost = EstimateCostUsd(safeModel, safeIn, safeOut);

            var record = new LlmUsageRecord(DateTimeOffset.UtcNow, safePipeline, safeModel, safeOutcome, safeIn, safeOut, cost);
            var line = JsonSerializer.Serialize(record) + Environment.NewLine;
            File.AppendAllText(GetLedgerPath(workingDirBasePath), line, Encoding.UTF8);
        }
        catch
        {
            // Never fail document processing due to metrics logging
        }
    }

    public static double EstimateCostUsd(string model, long inputTokens, long outputTokens)
    {
        var m = model.ToLowerInvariant();
        var (inPerMillion, outPerMillion) = m switch
        {
            var s when s.Contains("nw-decision") || s.Contains("systemone") => (0.05, 0.00),
            var s when s.Contains("glm-5.3-flash") || s.Contains("glm-4") => (0.15, 0.50),
            var s when s.Contains("deepseek") => (0.20, 0.60),
            var s when s.Contains("qwen") => (0.20, 0.60),
            var s when s.Contains("gemini") && s.Contains("flash") => (0.15, 0.60),
            var s when s.Contains("gpt-4o-mini") => (0.15, 0.60),
            _ => (0.20, 0.60)
        };

        return (inputTokens / 1_000_000.0) * inPerMillion + (outputTokens / 1_000_000.0) * outPerMillion;
    }

    public static string FormatPrometheus(string workingDirBasePath)
    {
        const string appName = "paperoni";
        var requests = new Dictionary<(string Pipeline, string Model, string Outcome), long>();
        var usage = new Dictionary<(string Pipeline, string Model), (long InputTokens, long OutputTokens, double CostUsd)>();

        var path = GetLedgerPath(workingDirBasePath);
        if (File.Exists(path))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }
                    LlmUsageRecord? rec;
                    try { rec = JsonSerializer.Deserialize<LlmUsageRecord>(line); }
                    catch { continue; }
                    if (rec is null)
                    {
                        continue;
                    }

                    var reqKey = (rec.Pipeline, rec.Model, rec.Outcome);
                    requests[reqKey] = requests.GetValueOrDefault(reqKey) + 1;

                    var uKey = (rec.Pipeline, rec.Model);
                    var cur = usage.GetValueOrDefault(uKey);
                    usage[uKey] = (cur.InputTokens + rec.InputTokens, cur.OutputTokens + rec.OutputTokens, cur.CostUsd + rec.CostUsd);
                }
            }
            catch
            {
                // Return whatever we could read
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("# HELP homelab_llm_requests_total Total LLM API requests made by homelab apps.");
        sb.AppendLine("# TYPE homelab_llm_requests_total counter");
        foreach (var ((pipeline, model, outcome), count) in requests.OrderBy(k => k.Key))
        {
            sb.Append("homelab_llm_requests_total{app=\"").Append(appName)
                .Append("\",pipeline=\"").Append(EscapeLabel(pipeline))
                .Append("\",model=\"").Append(EscapeLabel(model))
                .Append("\",outcome=\"").Append(EscapeLabel(outcome))
                .Append("\"} ").AppendLine(count.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("# HELP homelab_llm_tokens_total Total LLM input/output tokens consumed by homelab apps.");
        sb.AppendLine("# TYPE homelab_llm_tokens_total counter");
        foreach (var ((pipeline, model), totals) in usage.OrderBy(k => k.Key))
        {
            var p = EscapeLabel(pipeline);
            var m = EscapeLabel(model);
            sb.Append("homelab_llm_tokens_total{app=\"").Append(appName)
                .Append("\",pipeline=\"").Append(p)
                .Append("\",model=\"").Append(m)
                .Append("\",direction=\"input\"} ").AppendLine(totals.InputTokens.ToString(CultureInfo.InvariantCulture));
            sb.Append("homelab_llm_tokens_total{app=\"").Append(appName)
                .Append("\",pipeline=\"").Append(p)
                .Append("\",model=\"").Append(m)
                .Append("\",direction=\"output\"} ").AppendLine(totals.OutputTokens.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("# HELP homelab_llm_cost_usd_total Estimated cumulative LLM API cost in USD.");
        sb.AppendLine("# TYPE homelab_llm_cost_usd_total counter");
        foreach (var ((pipeline, model), totals) in usage.OrderBy(k => k.Key))
        {
            sb.Append("homelab_llm_cost_usd_total{app=\"").Append(appName)
                .Append("\",pipeline=\"").Append(EscapeLabel(pipeline))
                .Append("\",model=\"").Append(EscapeLabel(model))
                .Append("\"} ").AppendLine(totals.CostUsd.ToString("0.########", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static string NormalizeLabel(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();

    private static string EscapeLabel(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
}

internal sealed class UsageTrackingChatClient(
    IChatClient innerClient,
    string model,
    string workingDirBasePath) : DelegatingChatClient(innerClient)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var msgList = messages as IList<ChatMessage> ?? messages.ToList();
        var pipeline = InferPipeline(msgList);
        try
        {
            var response = await base.GetResponseAsync(msgList, options, cancellationToken);
            var inTok = response.Usage?.InputTokenCount ?? EstimateInputTokens(msgList);
            var outTok = response.Usage?.OutputTokenCount ?? Math.Max(0, (response.Text?.Length ?? 0) / 4);
            LlmUsageLedger.Append(workingDirBasePath, pipeline, model, "ok", inTok, outTok);
            return response;
        }
        catch
        {
            LlmUsageLedger.Append(workingDirBasePath, pipeline, model, "error", EstimateInputTokens(msgList), 0);
            throw;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var msgList = messages as IList<ChatMessage> ?? messages.ToList();
        var pipeline = InferPipeline(msgList);
        long? reportedIn = null;
        long? reportedOut = null;
        long streamedChars = 0;
        var succeeded = false;

        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(msgList, options, cancellationToken))
            {
                if (!string.IsNullOrEmpty(update.Text))
                {
                    streamedChars += update.Text.Length;
                }

                foreach (var content in update.Contents)
                {
                    if (content is UsageContent uc)
                    {
                        if (uc.Details.InputTokenCount.HasValue)
                        {
                            reportedIn = uc.Details.InputTokenCount.Value;
                        }
                        if (uc.Details.OutputTokenCount.HasValue)
                        {
                            reportedOut = uc.Details.OutputTokenCount.Value;
                        }
                    }
                }

                yield return update;
            }
            succeeded = true;
        }
        finally
        {
            var inTok = reportedIn ?? EstimateInputTokens(msgList);
            var outTok = reportedOut ?? (succeeded ? Math.Max(0, streamedChars / 4) : 0);
            LlmUsageLedger.Append(workingDirBasePath, pipeline, model, succeeded ? "ok" : "error", inTok, outTok);
        }
    }

    private static string InferPipeline(IList<ChatMessage> messages)
    {
        var hasImage = messages.Any(m => m.Contents.OfType<DataContent>().Any());
        var text = string.Join(" ", messages.Select(m => m.Text ?? string.Empty));
        if (text.Contains("image cropping assistant", StringComparison.OrdinalIgnoreCase))
        {
            return "crop";
        }
        return hasImage ? "document_vision" : "document_text";
    }

    private static long EstimateInputTokens(IList<ChatMessage> messages)
    {
        long chars = 0;
        long imageTokens = 0;
        foreach (var m in messages)
        {
            chars += m.Text?.Length ?? 0;
            imageTokens += m.Contents.OfType<DataContent>().Count() * 1000L;
        }
        return (chars / 4) + imageTokens;
    }
}
