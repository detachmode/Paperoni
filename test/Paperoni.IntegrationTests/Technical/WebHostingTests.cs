using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "web")]
public sealed class WebHostingTests : IAsyncLifetime
{
    private readonly WebFixture _web = new();

    public Task InitializeAsync()
    {
        return _web.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return _web.StopAsync();
    }

    [Fact]
    public async Task DashboardHtmlIsUncachedAndReferencesVersionedAssets()
    {
        using var root = await _web.Client.GetAsync("/");
        root.EnsureSuccessStatusCode();

        Assert.True(root.Headers.CacheControl?.NoStore);
        var html = await root.Content.ReadAsStringAsync();
        Assert.Contains("id=\"root\"", html);
        Assert.Contains("/assets/index-", html);
        Assert.Contains(".css", html);
        Assert.Contains(".js", html);
    }

    [Theory]
    [InlineData("br", "br")]
    [InlineData("gzip, br;q=0", "gzip")]
    public async Task VersionedAssetsSupportCompressionAndImmutableCaching(string accepted, string encoding)
    {
        var html = await _web.Client.GetStringAsync("/");
        var assets = Regex.Matches(html, @"/assets/[^""]+");
        Assert.NotEmpty(assets);

        foreach (Match asset in assets)
        {
            using var response = await _web.Client.GetAsync(asset.Value);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
            Assert.Contains("Accept-Encoding", response.Headers.Vary);
            Assert.Equal(
                asset.Value.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/css",
                response.Content.Headers.ContentType?.MediaType);

            var plain = await response.Content.ReadAsByteArrayAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Value);
            request.Headers.AcceptEncoding.ParseAdd(accepted);
            using var compressed = await _web.Client.SendAsync(request);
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

    [Fact]
    public async Task UnknownAssetReturnsNotFound()
    {
        using var missing = await _web.Client.GetAsync("/assets/missing-12345678.js");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task PdfViewerAndWorkerAreServedLocallyAsJavaScript()
    {
        foreach (var path in new[] { "/pdf.min.mjs", "/pdf.worker.min.mjs" })
        {
            using var response = await _web.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
            Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 10_000);
        }
    }

    [Fact]
    public async Task WebAppManifestReferencesLocallyServedIcons()
    {
        using var manifest = await _web.Client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        var manifestBody = await manifest.Content.ReadAsStringAsync();
        Assert.Contains("/icon.svg", manifestBody);
        Assert.Contains("/icon-192.png", manifestBody);
        Assert.Contains("/icon-512.png", manifestBody);
        Assert.Contains("/icon-maskable-512.png", manifestBody);

        using var icon = await _web.Client.GetAsync("/icon.svg");
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal("image/svg+xml", icon.Content.Headers.ContentType?.MediaType);

        foreach (var path in new[] { "/icon-192.png", "/icon-512.png", "/icon-maskable-512.png", "/apple-touch-icon.png" })
        {
            using var png = await _web.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, png.StatusCode);
            Assert.Equal("image/png", png.Content.Headers.ContentType?.MediaType);
            Assert.True((await png.Content.ReadAsByteArrayAsync()).Length > 1_000);
        }
    }

    [Fact]
    public async Task ConfigReportsModelsAndPageLimit()
    {
        var config = await _web.Client.GetFromJsonAsync<JsonElement>("/config");
        Assert.Equal(2, config.GetProperty("aiMaxPages").GetInt32());
        Assert.Equal("fake", config.GetProperty("summaryModel").GetString());
        Assert.Equal("fake", config.GetProperty("chatModel").GetString());
    }

    [Fact]
    public async Task ThemeScriptIsServed()
    {
        var theme = await _web.Client.GetStringAsync("/theme.js");
        Assert.Contains("paperoni-theme", theme);
    }
}
