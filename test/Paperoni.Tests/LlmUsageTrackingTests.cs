using Paperoni.Ai.UsageMetric;

namespace Paperoni.Tests;

public class LlmUsageTrackingTests
{
    [Fact]
    public void ParsesNeuralWattAndOpenRouterModelsPricing()
    {
        const string json = """
                            {
                              "data": [
                                {
                                  "id": "deepseek-v4.1-flash",
                                  "metadata": {
                                    "pricing": {
                                      "input_per_million": 0.15,
                                      "output_per_million": 0.6,
                                      "cached_input_per_million": 0.015
                                    }
                                  }
                                },
                                {
                                  "id": "openai/gpt-4o-mini",
                                  "pricing": {
                                    "prompt": "0.00000015",
                                    "completion": "0.0000006",
                                    "input_cache_read": "0.000000075"
                                  }
                                }
                              ]
                            }
                            """;

        var prices = LlmModelPricing.ParseModelsPricing(json);

        Assert.Equal(new ModelPricing(0.15, 0.6, 0.015), prices["deepseek-v4.1-flash"]);
        Assert.Equal(0.15, prices["openai/gpt-4o-mini"].InputPerMillion, 6);
        Assert.Equal(0.6, prices["openai/gpt-4o-mini"].OutputPerMillion, 6);
        Assert.Equal(0.075, prices["openai/gpt-4o-mini"].CachedInputPerMillion!.Value, 6);
    }

    [Fact]
    public void CalculatesRealCostWithCachedInputTokens()
    {
        var pricing = new ModelPricing(0.15, 0.6, 0.015);

        // 1_000_000 input (400_000 cached, 600_000 uncached) + 500_000 output
        // = 0.6 * 0.15 + 0.4 * 0.015 + 0.5 * 0.6 = 0.09 + 0.006 + 0.30 = 0.396
        var cost = pricing.CalculateCostUsd(1_000_000, 400_000, 500_000);

        Assert.Equal(0.396, cost, 6);
    }

    [Fact]
    public void FormatsPrometheusMetricsFromLedger()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"paperoni-metrics-{Guid.NewGuid():N}");
        try
        {
            LlmUsageLedger.Append(tempDir, "album", "deepseek-v4.1-flash", "ok", 1000, 200, 300, 0.000303);
            LlmUsageLedger.Append(tempDir, "album", "deepseek-v4.1-flash", "ok", 500, 0, 100, 0.000135);
            LlmUsageLedger.Append(tempDir, "chat", "deepseek-v4.1-flash", "error", 0, 0, 0, 0);

            var metrics = LlmUsageLedger.FormatPrometheus(tempDir);

            Assert.Contains(
                "homelab_llm_requests_total{app=\"paperoni\",pipeline=\"album\",model=\"deepseek-v4.1-flash\",outcome=\"ok\"} 2",
                metrics);
            Assert.Contains(
                "homelab_llm_requests_total{app=\"paperoni\",pipeline=\"chat\",model=\"deepseek-v4.1-flash\",outcome=\"error\"} 1",
                metrics);
            Assert.Contains(
                "homelab_llm_tokens_total{app=\"paperoni\",pipeline=\"album\",model=\"deepseek-v4.1-flash\",direction=\"input\"} 1500",
                metrics);
            Assert.Contains(
                "homelab_llm_tokens_total{app=\"paperoni\",pipeline=\"album\",model=\"deepseek-v4.1-flash\",direction=\"output\"} 400",
                metrics);
            Assert.Contains(
                "homelab_llm_cost_usd_total{app=\"paperoni\",pipeline=\"album\",model=\"deepseek-v4.1-flash\"} 0.000438",
                metrics);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
