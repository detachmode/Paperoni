namespace Paperoni.Ai.UsageMetric;

public sealed record LlmUsageRecord(
    DateTimeOffset TimestampUtc,
    string Pipeline,
    string Model,
    string Outcome,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    double CostUsd);
