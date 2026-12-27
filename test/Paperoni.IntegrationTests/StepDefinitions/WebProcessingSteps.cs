using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Paperoni.ImageProcessing;
using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class WebProcessingSteps(WebFixture web)
{
    private string _markdown = null!;
    private byte[] _pdf = [];

    [Given("a processed two-page upload")]
    public async Task ProcessedAsync()
    {
        await TwoPagesAsync();
        await ProcessAsync();
    }

    [Given("a full-page document with no recommended crop")]
    public async Task FullPageAsync()
    {
        var image = await WebFixture.ImageAsync();
        using var detection = await web.Client.PostAsync("/corners", new ByteArrayContent(image));
        detection.EnsureSuccessStatusCode();
        var result = await detection.Content.ReadFromJsonAsync<JsonElement>();
        // The example is already a full page. Its body text used to be
        // recommended as a crop, losing the heading.
        Assert.Equal(JsonValueKind.Null, result.GetProperty("corners").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("bestPreset").ValueKind);
        var presets = result.GetProperty("presets").EnumerateArray().ToArray();
        Assert.Equal("lines", Assert.Single(presets).GetProperty("id").GetString());
        Assert.All(presets, p => Assert.False(p.GetProperty("recommended").GetBoolean()));
    }

    [When("I upload two copies and adjust the corners on the second page")]
    public async Task ManualCropAsync()
    {
        var image = await WebFixture.ImageAsync();
        CropPoint[] corners = [new(0.18, 0.12), new(1, 0), new(1, 1), new(0, 1)];
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(image), "files", "first.png");
        form.Add(new ByteArrayContent(image), "files", "second.png");
        form.Add(new StringContent(JsonSerializer.Serialize(corners, JsonSerializerOptions.Web)), "corners1");
        await web.UploadAsync(form);
    }

    [When("the queued album is processed")]
    public async Task ProcessAsync()
    {
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [Then("the thumbnail matches the first page and only the second page is cropped")]
    public async Task AdjustedAsync()
    {
        var original = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/1");
        Assert.Equal(original, await web.Client.GetByteArrayAsync(web.AlbumUrl + "/thumbnail"));
        var adjusted = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/2");
        Assert.NotEqual(original, adjusted);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/pages/3")).StatusCode);
        var automatic = Path.Combine(web.Root.FullName, web.AlbumId.ToString(), "1001.cropDecision.json");
        using var first = JsonDocument.Parse(await File.ReadAllTextAsync(automatic));
        Assert.Equal("NoCrop", first.RootElement.GetProperty("finalStrategy").GetString());
        var decision = Path.Combine(web.Root.FullName, web.AlbumId.ToString(), "1002.cropDecision.json");
        using var artifact = JsonDocument.Parse(await File.ReadAllTextAsync(decision));
        Assert.Equal("Manual", artifact.RootElement.GetProperty("finalStrategy").GetString());
    }

    [Then("the page previews are identical")]
    public async Task IdenticalAsync()
    {
        Assert.Equal(await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/1"),
            await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/2"));
    }

    [Given("a queued two-page upload")]
    public async Task TwoPagesAsync()
    {
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new ByteArrayContent(image), "files", "two.png");
        form.Add(new StringContent("Two pages"), "caption");
        await web.UploadAsync(form);
    }

    [Then("the queued album cannot be retried or downloaded yet")]
    public async Task QueuedAsync()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await web.Client.PostAsync(web.AlbumUrl + "/redo?skipCrop=true", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/pdf")).StatusCode);
    }

    [Then("the dashboard reports the published PDF, photos, processing steps and logs")]
    public async Task DetailsAsync()
    {
        var image = await WebFixture.ImageAsync();
        var pdf = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf");
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(web.Output, "Lorem Ipsum.pdf")), pdf);
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(2, document.NumberOfPages);
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.Equal(pdf.Length, albums[0].GetProperty("pdfSize").GetInt64());
        Assert.Equal(2, albums[0].GetProperty("photoCount").GetInt32());
        Assert.Equal("Done", albums[0].GetProperty("report").GetProperty("stage").GetString());
        Assert.Equal(4, albums[0].GetProperty("report").GetProperty("steps").GetArrayLength());
        Assert.Equal(image, await web.Client.GetByteArrayAsync(web.AlbumUrl + "/photos/1"));
        var thumb = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/photos/1?thumb=true");
        Assert.True(thumb.Length > 0);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/photos/3")).StatusCode);
        var logs = await web.Client.GetFromJsonAsync<JsonElement>(web.AlbumUrl + "/logs");
        Assert.Equal(web.AlbumId, logs.GetProperty("albumId").GetInt32());
        Assert.Equal("Ready", logs.GetProperty("status").GetString());
    }

    [Then("the Markdown preview matches the download")]
    public async Task MarkdownAsync()
    {
        var markdown = await File.ReadAllTextAsync(Path.Combine(web.Output, "Lorem Ipsum.md"));
        Assert.Equal(markdown, await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true"));
        var preview = await web.Client.GetFromJsonAsync<JsonElement>(web.AlbumUrl + "/md");
        Assert.Contains("<h1>Fake summary for testing</h1>", preview.GetProperty("html").GetString());
        Assert.Equal(markdown, preview.GetProperty("markdown").GetString());
        Assert.Contains("paperoni-theme", await web.Client.GetStringAsync("/theme.js"));
    }

    [When("I retry with cropping disabled")]
    public Task WithoutCropAsync() => RetryAsync(true);

    [When("I retry with the configured crop mode")]
    public Task WithCropAsync() => RetryAsync(false);

    private async Task RetryAsync(bool skip)
    {
        using var redo = await web.Client.PostAsync(web.AlbumUrl + "/redo?skipCrop=" + skip, null);
        Assert.Equal(HttpStatusCode.Accepted, redo.StatusCode);
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [Then("the crop mode is {string}")]
    public async Task CheckCropAsync(string expected)
    {
        var decision = await File.ReadAllTextAsync(Path.Combine(web.Root.FullName, web.AlbumId.ToString(), "1001.cropDecision.json"));
        using var json = JsonDocument.Parse(decision);
        Assert.Equal(expected, json.RootElement.GetProperty("mode").GetString());
    }

    [When("a subsequent retry fails")]
    public async Task FailureAsync()
    {
        _markdown = await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true");
        _pdf = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf");
        web.Ai.ShouldThrow = true;
        Assert.Equal(HttpStatusCode.Accepted, (await web.Client.PostAsync(web.AlbumUrl + "/redo?skipCrop=false", null)).StatusCode);
        await web.WaitForStatusAsync(web.AlbumId, "Failed");
    }

    [Then("the previous Markdown and PDF remain available")]
    public async Task PreviousAsync()
    {
        Assert.Equal(_markdown, await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true"));
        Assert.Equal(_pdf, await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf"));
        Assert.Equal(_pdf, await File.ReadAllBytesAsync(Path.Combine(web.Output, "Lorem Ipsum.pdf")));
    }
}
