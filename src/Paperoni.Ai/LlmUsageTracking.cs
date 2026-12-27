using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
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
    long CachedInputTokens,
    long OutputTokens,
    double CostUsd);

public readonly record struct ModelPricing(
    double InputPerMillion,
    double OutputPerMillion,
    double? CachedInputPerMillion = null)
{
    public double CalculateCostUsd(long inputTokens, long cachedInputTokens, long outputTokens)
    {
        var safeIn = Math.Max(0, inputTokens);
        var cached = Math.Clamp(cachedInputTokens, 0, safeIn);
        var uncached = safeIn - cached;
        var cachedRate = CachedInputPerMillion ?? InputPerMillion;
        return (uncached * InputPerMillion
                + cached * cachedRate
                + Math.Max(0, outputTokens) * OutputPerMillion) / 1_000_000.0;
    }
}

public static class LlmModelPricing
{
    private const string CacheFileName = "llm-pricing-cache.json";
    private static readonly TimeSpan s_cacheTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient s_http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static readonly
        ConcurrentDictionary<string, (DateTimeOffset FetchedUtc, Dictionary<string, ModelPricing> Prices)>
        s_memoryCache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<ModelPricing> GetPricingAsync(
        Uri endpoint,
        string model,
        string? apiKey,
        string workingDirBasePath,
        CancellationToken cancellationToken = default)
    {
        if (AiSettings.IsLocalEndpoint(endpoint) || string.IsNullOrWhiteSpace(model))
        {
            return default;
        }

        var cacheKey = endpoint.ToString().TrimEnd('/');
        var prices = await GetEndpointPricesAsync(cacheKey, apiKey, workingDirBasePath, cancellationToken);
        return prices.TryGetValue(model.Trim(), out var pricing) ? pricing : default;
    }

    public static Dictionary<string, ModelPricing> ParseModelsPricing(string json)
    {
        var result = new Dictionary<string, ModelPricing>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        var list = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data
                : default;

        if (list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in list.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } id)
            {
                continue;
            }

            if (TryReadNeuralWattPricing(item, out var pricing) || TryReadOpenRouterPricing(item, out pricing))
            {
                result[id] = pricing;
            }
        }

        return result;
    }

    private static bool TryReadNeuralWattPricing(JsonElement item, out ModelPricing pricing)
    {
        pricing = default;
        if (!item.TryGetProperty("metadata", out var meta) ||
            meta.ValueKind != JsonValueKind.Object ||
            !meta.TryGetProperty("pricing", out var p) ||
            p.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryReadDouble(p, "input_per_million", out var input) ||
            !TryReadDouble(p, "output_per_million", out var output))
        {
            return false;
        }

        double? cached = TryReadDouble(p, "cached_input_per_million", out var c) ? c : null;
        pricing = new ModelPricing(input, output, cached);
        return true;
    }

    private static bool TryReadOpenRouterPricing(JsonElement item, out ModelPricing pricing)
    {
        pricing = default;
        if (!item.TryGetProperty("pricing", out var p) || p.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryReadDouble(p, "prompt", out var promptPerToken) ||
            !TryReadDouble(p, "completion", out var completionPerToken))
        {
            return false;
        }

        double? cached = TryReadDouble(p, "input_cache_read", out var c) ? c * 1_000_000.0 : null;
        pricing = new ModelPricing(promptPerToken * 1_000_000.0, completionPerToken * 1_000_000.0, cached);
        return true;
    }

    private static bool TryReadDouble(JsonElement obj, string property, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(property, out var el))
        {
            return false;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number => el.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture,
                out value),
            _ => false
        };
    }

    private static async Task<Dictionary<string, ModelPricing>> GetEndpointPricesAsync(
        string baseUrl,
        string? apiKey,
        string workingDirBasePath,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (s_memoryCache.TryGetValue(baseUrl, out var mem) && now - mem.FetchedUtc < s_cacheTtl)
        {
            return mem.Prices;
        }

        var cachePath = Path.Combine(workingDirBasePath, CacheFileName);
        var diskCache = ReadDiskCache(cachePath);
        if (diskCache.TryGetValue(baseUrl, out var entry) && now - entry.FetchedUtc < s_cacheTtl)
        {
            s_memoryCache[baseUrl] = (entry.FetchedUtc, entry.Prices);
            return entry.Prices;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            using var resp = await s_http.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return entry?.Prices ?? [];
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            var prices = ParseModelsPricing(json);
            s_memoryCache[baseUrl] = (now, prices);
            diskCache[baseUrl] = new PricingCacheEntry(now, prices);
            WriteDiskCache(cachePath, diskCache);
            return prices;
        }
        catch
        {
            return entry?.Prices ?? [];
        }
    }

    private static Dictionary<string, PricingCacheEntry> ReadDiskCache(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, PricingCacheEntry>(StringComparer.OrdinalIgnoreCase);
            }

            var data = JsonSerializer.Deserialize<Dictionary<string, PricingCacheEntry>>(File.ReadAllText(path));
            return data is null
                ? new Dictionary<string, PricingCacheEntry>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, PricingCacheEntry>(data, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, PricingCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteDiskCache(string path, Dictionary<string, PricingCacheEntry> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(cache));
        }
        catch
        {
            // Never fail document processing due to pricing cache writes
        }
    }

    private sealed record PricingCacheEntry(DateTimeOffset FetchedUtc, Dictionary<string, ModelPricing> Prices);
}

public static class LlmUsageLedger
{
    public const string FileName = "llm-usage.jsonl";

    public static string GetLedgerPath(string workingDirBasePath)
    {
        return Path.Combine(workingDirBasePath, FileName);
    }

    public static void Append(
        string workingDirBasePath,
        string pipeline,
        string model,
        string outcome,
        long inputTokens,
        long cachedInputTokens,
        long outputTokens,
        double costUsd)
    {
        try
        {
            Directory.CreateDirectory(workingDirBasePath);
            var record = new LlmUsageRecord(
                DateTimeOffset.UtcNow,
                NormalizeLabel(pipeline),
                NormalizeLabel(model),
                NormalizeLabel(outcome),
                Math.Max(0, inputTokens),
                Math.Max(0, cachedInputTokens),
                Math.Max(0, outputTokens),
                Math.Max(0, costUsd));
            File.AppendAllText(GetLedgerPath(workingDirBasePath),
                JsonSerializer.Serialize(record) + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // Never fail document processing due to metrics logging
        }
    }

    public static string FormatPrometheus(string workingDirBasePath)
    {
        const string appName = "paperoni";
        var requests = new Dictionary<(string Pipeline, string Model, string Outcome), long>();
        var usage =
            new Dictionary<(string Pipeline, string Model), (long InputTokens, long OutputTokens, double CostUsd)>();

        var path = GetLedgerPath(workingDirBasePath);
        if (File.Exists(path))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    LlmUsageRecord? rec;
                    try
                    {
                        rec = JsonSerializer.Deserialize<LlmUsageRecord>(line);
                    }
                    catch
                    {
                        continue;
                    }

                    if (rec is null)
                    {
                        continue;
                    }

                    var reqKey = (rec.Pipeline, rec.Model, rec.Outcome);
                    requests[reqKey] = requests.GetValueOrDefault(reqKey) + 1;

                    var uKey = (rec.Pipeline, rec.Model);
                    var cur = usage.GetValueOrDefault(uKey);
                    usage[uKey] = (cur.InputTokens + rec.InputTokens, cur.OutputTokens + rec.OutputTokens,
                        cur.CostUsd + rec.CostUsd);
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
                .Append("\",direction=\"input\"} ")
                .AppendLine(totals.InputTokens.ToString(CultureInfo.InvariantCulture));
            sb.Append("homelab_llm_tokens_total{app=\"").Append(appName)
                .Append("\",pipeline=\"").Append(p)
                .Append("\",model=\"").Append(m)
                .Append("\",direction=\"output\"} ")
                .AppendLine(totals.OutputTokens.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("# HELP homelab_llm_cost_usd_total Cumulative LLM API cost in USD.");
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

    private static string NormalizeLabel(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
    }

    private static string EscapeLabel(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
    }
}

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
