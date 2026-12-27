using System.Net;
using System.Text.Json;
using Paperoni.Contract;
using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class ScanningSteps(DaemonScenario daemon, WebFixture web)
{
    [When("I upload a 2-page document")]
    public async Task UploadTwoPagesDaemonAsync()
    {
        daemon.Id = await daemon.App.UploadAsync("red.png", "blue.png");
    }

    [Then("only 1 page was sent to the AI")]
    public void SinglePageSentToAi()
    {
        var request = Assert.Single(daemon.App.Ai.Requests);
        Assert.Equal("local-test", request.GetProperty("model").GetString());
        var parts = request.GetProperty("messages")[0].GetProperty("content").EnumerateArray();
        Assert.Single(parts, part => part.GetProperty("type").GetString() == "image_url");
    }

    [When("Paperoni processes the uploaded document")]
    public async Task ProcessUploadedDocumentAsync()
    {
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [Given("a full-page document with no automatic crop recommended")]
    public async Task FullPageHasNoRecommendedCropAsync()
    {
        var image = await WebFixture.ImageAsync();
        using var detection = await web.Client.PostAsync("/corners", new ByteArrayContent(image));
        detection.EnsureSuccessStatusCode();
        var result = await detection.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, result.GetProperty("corners").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("bestPreset").ValueKind);
        var presets = result.GetProperty("presets").EnumerateArray().ToArray();
        Assert.Equal("lines", Assert.Single(presets).GetProperty("id").GetString());
        Assert.All(presets, p => Assert.False(p.GetProperty("recommended").GetBoolean()));
    }

    [When("I upload 2 copies with manual corners on page 2")]
    public async Task UploadWithManualCornersOnPage2Async()
    {
        var image = await WebFixture.ImageAsync();
        CropPoint[] corners = [new(0.18, 0.12), new(1, 0), new(1, 1), new(0, 1)];
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(image), "files", "first.png");
        form.Add(new ByteArrayContent(image), "files", "second.png");
        form.Add(
            new StringContent(JsonSerializer.Serialize(
                new { pages = new object[] { new { }, new { corners } } },
                JsonSerializerOptions.Web)),
            "metadata");
        await web.UploadAsync(form);
    }

    [Then("the thumbnail matches the uncropped first page")]
    public async Task ThumbnailMatchesFirstPageAsync()
    {
        var page1 = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/1");
        var thumbnail = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/thumbnail");
        Assert.Equal(page1, thumbnail);
    }

    [Then("page 1 is not cropped")]
    public async Task Page1NotCroppedAsync()
    {
        var decisionPath = Path.Combine(web.Root.FullName, web.AlbumId.ToString(), "1001.cropDecision.json");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(decisionPath));
        Assert.Equal("NoCrop", doc.RootElement.GetProperty("finalStrategy").GetString());
    }

    [Then("page 2 is cropped")]
    public async Task Page2CroppedAsync()
    {
        var page1 = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/1");
        var page2 = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pages/2");
        Assert.NotEqual(page1, page2);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/pages/3")).StatusCode);

        var decisionPath = Path.Combine(web.Root.FullName, web.AlbumId.ToString(), "1002.cropDecision.json");
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(decisionPath));
        Assert.Equal("Manual", doc.RootElement.GetProperty("finalStrategy").GetString());
    }

    [Given("I have uploaded a 2-page document that is waiting in the queue")]
    public async Task UploadQueuedTwoPageDocumentAsync()
    {
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new ByteArrayContent(image), "files", "two.png");
        form.Add(new StringContent("""{"userInstruction":"Two pages"}"""), "metadata");
        await web.UploadAsync(form);
    }

    [Then("the queued document cannot be retried yet")]
    public async Task QueuedDocumentCannotBeRetriedAsync()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        Assert.Equal(HttpStatusCode.Conflict, (await web.Client.PutAsync(web.AlbumUrl, form)).StatusCode);
    }

    [Then("the queued document cannot be downloaded yet")]
    public async Task QueuedDocumentCannotBeDownloadedAsync()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/pdf")).StatusCode);
    }

    [Then("the uploaded document produces a 2-page PDF matching the published file")]
    public async Task UploadedDocumentProducesTwoPagePdfAsync()
    {
        var pdf = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf");
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(web.Output, "Lorem Ipsum.pdf")), pdf);
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(2, document.NumberOfPages);

        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.Equal(pdf.Length, albums[0].GetProperty("pdfSize").GetInt64());
        Assert.Equal("Done", albums[0].GetProperty("report").GetProperty("stage").GetString());
        Assert.Equal(4, albums[0].GetProperty("report").GetProperty("steps").GetArrayLength());
    }

    [Then("the 2 source photos are available")]
    public async Task SourcePhotosAvailableAsync()
    {
        var image = await WebFixture.ImageAsync();
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.Equal(2, albums[0].GetProperty("photoCount").GetInt32());
        Assert.Equal(image, await web.Client.GetByteArrayAsync(web.AlbumUrl + "/photos/1"));
        var thumb = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/photos/1?thumb=true");
        Assert.True(thumb.Length > 0);
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(web.AlbumUrl + "/photos/3")).StatusCode);
    }

    [Then("the processing logs report the document as ready")]
    public async Task ProcessingLogsReportReadyAsync()
    {
        var albumLogPath = Path.Combine(web.Root.FullName, web.AlbumId.ToString(), AlbumFiles.AlbumLog);
        Assert.True(File.Exists(albumLogPath), $"Expected per-album log file at {albumLogPath}");

        var logs = await web.Client.GetFromJsonAsync<JsonElement>(web.AlbumUrl + "/logs");
        Assert.Equal(web.AlbumId, logs.GetProperty("albumId").GetInt32());
        Assert.Equal("Ready", logs.GetProperty("status").GetString());
        var logText = logs.GetProperty("logText").GetString();
        Assert.NotNull(logText);
        Assert.Contains("Processing started", logText);
    }

    [Then("the Markdown preview matches the downloaded note")]
    public async Task MarkdownPreviewMatchesDownloadAsync()
    {
        var markdown = await File.ReadAllTextAsync(Path.Combine(web.Output, "Lorem Ipsum.md"));
        Assert.Equal(markdown, await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true"));
        var preview = await web.Client.GetFromJsonAsync<JsonElement>(web.AlbumUrl + "/md");
        Assert.Contains("<h1>Fake summary for testing</h1>", preview.GetProperty("html").GetString());
        Assert.Equal(markdown, preview.GetProperty("markdown").GetString());
    }
}
