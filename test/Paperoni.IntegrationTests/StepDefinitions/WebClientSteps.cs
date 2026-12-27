using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class WebClientSteps(WebFixture web)
{
    private string _html = null!;
    private bool? _noStore;
    private string _manifest = null!;
    private JsonElement _config;

    [When("I open the dashboard")]
    public async Task DashboardAsync()
    {
        using var root = await web.Client.GetAsync("/");
        root.EnsureSuccessStatusCode();
        _noStore = root.Headers.CacheControl?.NoStore;
        _html = await root.Content.ReadAsStringAsync();
    }

    [Then("the PDF viewer and its worker are served locally as JavaScript")]
    public async Task PdfViewerAsync()
    {
        foreach (var path in new[] { "/pdf.min.mjs", "/pdf.worker.min.mjs" })
        {
            using var response = await web.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
            Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 10_000);
        }
    }

    [When("I request the web app manifest")]
    public async Task ManifestAsync()
    {
        using var manifest = await web.Client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        _manifest = await manifest.Content.ReadAsStringAsync();
    }

    [Then("it references a locally served SVG icon")]
    public async Task IconAsync()
    {
        Assert.Contains("/icon.svg", _manifest);

        using var icon = await web.Client.GetAsync("/icon.svg");
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal("image/svg+xml", icon.Content.Headers.ContentType?.MediaType);
    }

    [When("I request the dashboard configuration")]
    public async Task ConfigAsync()
    {
        _config = await web.Client.GetFromJsonAsync<JsonElement>("/config");
    }

    [Then("it reports both models, the two-page AI limit and automatic levels")]
    public void Configuration()
    {
        Assert.Equal(2, _config.GetProperty("aiMaxPages").GetInt32());
        Assert.Equal("fake", _config.GetProperty("summaryModel").GetString());
        Assert.Equal("fake", _config.GetProperty("chatModel").GetString());
        Assert.Equal("AutoLevels", _config.GetProperty("correctionMode").GetString());
    }

    [Then("the page is uncached and references versioned scripts and styles")]
    public void Versioned()
    {
        Assert.True(_noStore);
        Assert.Contains("id=\"root\"", _html);
        Assert.Contains("/assets/index-", _html);
        Assert.Contains(".css", _html);
        Assert.Contains(".js", _html);
    }

    [Then("browsers accepting {string} receive identical immutable assets using {string}")]
    public async Task EncodingAsync(string accepted, string encoding)
    {
        var assets = System.Text.RegularExpressions.Regex.Matches(_html, @"/assets/[^""]+");
        foreach (System.Text.RegularExpressions.Match asset in assets)
        {
            using var response = await web.Client.GetAsync(asset.Value);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
            Assert.Contains("Accept-Encoding", response.Headers.Vary);
            Assert.Equal(asset.Value.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/css",
                response.Content.Headers.ContentType?.MediaType);
            var plain = await response.Content.ReadAsByteArrayAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Value);
            request.Headers.AcceptEncoding.ParseAdd(accepted);
            using var compressed = await web.Client.SendAsync(request);
            Assert.Contains(encoding, compressed.Content.Headers.ContentEncoding);
            var body = await compressed.Content.ReadAsStreamAsync();
            await using Stream stream = encoding == "br"
                ? new BrotliStream(body, CompressionMode.Decompress)
                : new GZipStream(body, CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            await stream.CopyToAsync(decoded);
            Assert.Equal(plain, decoded.ToArray());
        }
    }

    [Then("an unknown asset is not found")]
    public async Task MissingAsync()
    {
        using var missing = await web.Client.GetAsync("/assets/missing-12345678.js");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
