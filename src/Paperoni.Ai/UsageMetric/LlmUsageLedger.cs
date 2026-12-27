using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Paperoni.Ai.UsageMetric;

public static class LlmUsageLedger
{
    private const string FileName = "llm-usage.jsonl";

    private static string GetLedgerPath(string workingDirBasePath)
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
