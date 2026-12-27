using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Paperoni.Ai.UsageMetric;

public static class LlmModelPricing
{
    private const string CacheFileName = "llm-pricing-cache.json";
    private static readonly TimeSpan s_cacheTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient s_http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private static readonly ConcurrentDictionary<string, (DateTimeOffset FetchedUtc, Dictionary<string, ModelPricing> Prices)>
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
        return prices.GetValueOrDefault(model.Trim());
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
