using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Contract;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "web")]
public sealed class PreviewEndpointTests : IAsyncLifetime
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
    public async Task LibraryThumbnail_ReturnsJpegForArchivedPdf()
    {
        Directory.CreateDirectory(_web.Output);
        var pdfPath = Path.Combine(_web.Output, "2026-04-01 Letter.pdf");
        await File.WriteAllTextAsync(pdfPath, "PDF");

        var pdf = new FileInfo(pdfPath);
        var workingDir = _web.Services.GetRequiredService<WorkingDirectory>();
        var cacheDir = Path.Combine(Path.GetFullPath(workingDir.BasePath), ".pdf-thumbnails");
        Directory.CreateDirectory(cacheDir);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pdf.FullName)));
        var cachedThumbPath = Path.Combine(cacheDir, key + ".jpg");
        var expectedBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        await File.WriteAllBytesAsync(cachedThumbPath, expectedBytes);
        File.SetLastWriteTimeUtc(cachedThumbPath, pdf.LastWriteTimeUtc);

        var albums = await _web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        var docId = Assert.Single(albums!).GetProperty("id").GetString();
        Assert.StartsWith("doc-", docId);

        using var response = await _web.Client.GetAsync($"/albums/{docId}/thumbnail");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(MediaTypes.Jpeg, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expectedBytes, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task LibraryThumbnail_ReturnsNotFoundWhenPdfIsMissing()
    {
        Directory.CreateDirectory(_web.Output);
        await File.WriteAllTextAsync(Path.Combine(_web.Output, "Notes.md"), "# Notes");

        var albums = await _web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        var docId = Assert.Single(albums!).GetProperty("id").GetString();
        Assert.StartsWith("doc-", docId);

        Assert.Equal(HttpStatusCode.NotFound, (await _web.Client.GetAsync($"/albums/{docId}/thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _web.Client.GetAsync("/albums/doc-unknown/thumbnail")).StatusCode);
    }
}
