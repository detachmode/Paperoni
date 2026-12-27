namespace Paperoni.Ai.UsageMetric;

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
