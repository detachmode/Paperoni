using System.Net;
using Paperoni.Ai.UsageMetric;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class MetricsSteps(WebFixture web)
{
    private HttpStatusCode _statusCode;
    private string? _contentType;
    private string _body = string.Empty;

    [Given("recorded LLM usage for pipeline {string} and model {string} with {long} input tokens, {long} cached tokens, {long} output tokens, and {double} USD")]
    public void RecordedLlmUsage(string pipeline, string model, long input, long cached, long output, double costUsd)
    {
        LlmUsageLedger.Append(web.Root.FullName, pipeline, model, "ok", input, cached, output, costUsd);
    }

    [When("Prometheus scrapes {string} with host {string}")]
    public async Task PrometheusScrapesAsync(string path, string host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        using var response = await web.Client.SendAsync(request);
        _statusCode = response.StatusCode;
        _contentType = response.Content.Headers.ContentType?.ToString();
        _body = await response.Content.ReadAsStringAsync();
    }

    [Then("the metrics response succeeds with Prometheus content type")]
    public void MetricsResponseSucceeds()
    {
        Assert.Equal(HttpStatusCode.OK, _statusCode);
        Assert.Equal("text/plain; version=0.0.4; charset=utf-8", _contentType);
    }

    [Then("the metrics include:")]
    public void MetricsInclude(string expectedLine)
    {
        Assert.Contains(expectedLine.Trim(), _body);
    }
}
