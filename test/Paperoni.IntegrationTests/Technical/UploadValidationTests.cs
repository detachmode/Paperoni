using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Contract;
using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "web")]
public sealed class UploadValidationTests : IAsyncLifetime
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

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"pages":[{"corners":[]}]}""")]
    [InlineData("""{"pages":[{"corners":[{"x":0,"y":0},{"x":1,"y":1},{"x":0,"y":1},{"x":1,"y":0}]}]}""")]
    [InlineData("""{"pages":[{"corners":[{"x":-1,"y":0},{"x":1,"y":0},{"x":1,"y":1},{"x":0,"y":1}]}]}""")]
    [InlineData("""{"pages":[{},{}]}""")]
    public async Task InvalidCropCornersAreRejectedWithoutLeavingFiles(string metadata)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        form.Add(new StringContent(metadata), "metadata");

        using var response = await _web.Client.PostAsync("/albums", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _web.Services.GetRequiredService<AlbumQueue>().PendingCount);
        Assert.Empty(_web.Root.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("no-photos")]
    [InlineData("oversize-caption")]
    [InlineData("invalid-image")]
    [InlineData("text-as-image")]
    public async Task InvalidUploadPayloadsAreRejectedWithoutLeavingFiles(string reason)
    {
        using var form = new MultipartFormDataContent();
        switch (reason)
        {
            case "no-photos":
                form.Add(new StringContent("""{"userInstruction":"Instruction without files"}"""), "metadata");
                break;
            case "oversize-caption":
                form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
                form.Add(new StringContent(JsonSerializer.Serialize(new { userInstruction = new string('a', 2001) })),
                    "metadata");
                break;
            case "invalid-image":
                form.Add(new ByteArrayContent([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), "files", "fake.png");
                break;
            case "text-as-image":
                form.Add(new StringContent("not an image"), "files", "photo.png");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(reason));
        }

        using var response = await _web.Client.PostAsync("/albums", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _web.Services.GetRequiredService<AlbumQueue>().PendingCount);
        Assert.Empty(_web.Root.GetFileSystemInfos());
    }

    [Fact]
    public async Task KeepOriginalFlagIsPersistedInMetadataAndDashboard()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        form.Add(new StringContent("""{"keepOriginal":true}"""), "metadata");

        await _web.UploadAsync(form);

        var directory = _web.Services.GetRequiredService<WorkingDirectory>();
        var metadata = await directory.GetData<MetaData>(_web.AlbumId);
        Assert.NotNull(metadata);
        Assert.True(metadata.KeepOriginal);

        var albums = await _web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.True(albums.Single(a => a.GetProperty("id").GetInt32() == _web.AlbumId).GetProperty("keepOriginal")
            .GetBoolean());
    }

    /// <summary>
    ///     ASP.NET Core defaults to a 30 MB multipart body limit; Paperoni raises it so large
    ///     multi-page scans succeed. Pages must be sent to the AI in upload order (not filename
    ///     order, hence z.png before a.png), capped at Ai:MaxPages (2), while the PDF keeps all pages.
    /// </summary>
    [Fact]
    public async Task LargeUploadOverAspNetDefaultLimitPreservesPageOrderAndLimitsAiPages()
    {
        var first = await WebFixture.ImageAsync("red.png");
        var second = await WebFixture.ImageAsync("blue.png");
        var extra = new byte[1_600_000];
        first.CopyTo(extra, 0);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(first), "files", "z.png");
        form.Add(new ByteArrayContent(second), "files", "a.png");
        for (var i = 2; i < 21; i++)
        {
            form.Add(new ByteArrayContent(extra), "files", "page.png");
        }

        await _web.UploadAsync(form);
        await _web.StartProcessorAsync();
        await _web.WaitForStatusAsync(_web.AlbumId, "Ready");

        Assert.Collection(_web.Ai.LastImages,
            page => Assert.Equal(first, page.Data.ToArray()),
            page => Assert.Equal(second, page.Data.ToArray()));

        using var pdf = PdfDocument.Open(await _web.Client.GetByteArrayAsync($"/albums/{_web.AlbumId}/pdf"));
        Assert.Equal(21, pdf.NumberOfPages);
    }
}
