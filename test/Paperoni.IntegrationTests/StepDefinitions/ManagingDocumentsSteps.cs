using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;
using Paperoni.Pdf;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class ManagingDocumentsSteps(DaemonScenario daemon, WebFixture web)
{
    private HttpStatusCode[] _concurrentRetryResults = [];
    private HttpStatusCode _deleteStatus;
    private JsonElement _fetchedAlbum;
    private string _previousMarkdown = "";
    private byte[] _previousPdf = [];
    private TaskCompletionSource? _releaseAi;
    private string _retainedMdPath = "";
    private string _retainedPdfPath = "";
    private string _retainedWorkingDir = "";

    [Given("the AI will take a moment before titling the revision {string}")]
    public void HoldAiReply(string title)
    {
        _releaseAi = daemon.App.Ai.HoldReply(title);
    }

    [When("I trigger two retries at the same time")]
    public async Task TriggerConcurrentRetriesAsync()
    {
        daemon.AiRequestsBeforeAction = daemon.App.Ai.Requests.Count;
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));

        async Task<HttpStatusCode> RetryAsync()
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(image), "files", "example-doc.png");
            using var response = await daemon.App.Client.PutAsync(daemon.Url, form);
            return response.StatusCode;
        }

        _concurrentRetryResults = await Task.WhenAll(RetryAsync(), RetryAsync());
    }

    [Then("one retry is accepted")]
    public void OneRetryAccepted()
    {
        Assert.Contains(HttpStatusCode.Accepted, _concurrentRetryResults);
    }

    [Then("the second retry is rejected as a conflict")]
    public void SecondRetryConflicts()
    {
        Assert.Contains(HttpStatusCode.Conflict, _concurrentRetryResults);
    }

    [Then("deleting the document is refused while reprocessing is in progress")]
    public async Task DeletionRefusedWhileProcessingAsync()
    {
        await daemon.WaitAsync("Processing");
        using var response = await daemon.App.Client.DeleteAsync(daemon.Url);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [When("the AI finishes responding")]
    public void ReleaseAiReply()
    {
        _releaseAi!.SetResult();
    }

    [Then("only one retry was sent to the AI")]
    public void OnlyOneRetrySentToAi()
    {
        Assert.Equal(1, daemon.App.Ai.Requests.Count - daemon.AiRequestsBeforeAction);
    }

    [Then("the old published files for {string} are removed")]
    public void OldPublishedFilesRemoved(string title)
    {
        Assert.False(File.Exists(Path.Combine(daemon.App.Published, title + ".pdf")));
        Assert.False(File.Exists(Path.Combine(daemon.App.Published, title + ".md")));
    }

    [Given("I have a processed 2-page document")]
    public async Task ProcessedTwoPageDocumentAsync()
    {
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new ByteArrayContent(image), "files", "two.png");
        form.Add(new StringContent("""{"userInstruction":"Two pages"}"""), "metadata");
        await web.UploadAsync(form);
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
        _previousMarkdown = await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true");
        _previousPdf = await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf");
    }

    [Given("the AI will fail on the next request")]
    public void AiWillFail()
    {
        web.Ai.ShouldThrow = true;
    }

    [When("I retry the processed document")]
    public async Task RetryProcessedDocumentAsync()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        Assert.Equal(HttpStatusCode.Accepted, (await web.Client.PutAsync(web.AlbumUrl, form)).StatusCode);
    }

    [Then("the processed document is marked as failed")]
    public Task ProcessedDocumentFailedAsync()
    {
        return web.WaitForStatusAsync(web.AlbumId, "Failed");
    }

    [Then("the previously published PDF remains downloadable")]
    public async Task PreviousPdfPreservedAsync()
    {
        Assert.Equal(_previousPdf, await web.Client.GetByteArrayAsync(web.AlbumUrl + "/pdf"));
        Assert.Equal(_previousPdf, await File.ReadAllBytesAsync(Path.Combine(web.Output, "Lorem Ipsum.pdf")));
    }

    [Then("the previously published Markdown remains downloadable")]
    public async Task PreviousMarkdownPreservedAsync()
    {
        Assert.Equal(_previousMarkdown, await web.Client.GetStringAsync(web.AlbumUrl + "/md?download=true"));
    }

    [Given("the web AI page limit is {int}")]
    public void WebAiPageLimitIs(int maxPages)
    {
        var configured = web.Services.GetRequiredService<IConfiguration>()["Ai:MaxPages"];
        Assert.Equal(maxPages.ToString(), configured);
    }

    [Given("I have a processed single-page document")]
    public async Task ProcessedSinglePageDocumentAsync()
    {
        using var initial = new MultipartFormDataContent();
        initial.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        initial.Add(new StringContent("""{"userInstruction":"Original caption"}"""), "metadata");
        await web.UploadAsync(initial);
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [When("I replace the document with {int} new pages and caption {string}")]
    public async Task ReplacePhotosAndCaptionAsync(int pageCount, string caption)
    {
        var replacement = await WebFixture.ImageAsync("red.png");
        var extra = await WebFixture.ImageAsync("blue.png");
        using var redoForm = new MultipartFormDataContent();
        redoForm.Add(new ByteArrayContent(replacement), "files", "page1.png");
        for (var page = 2; page <= pageCount; page++)
        {
            redoForm.Add(new ByteArrayContent(extra), "files", $"page{page}.png");
        }

        redoForm.Add(new StringContent(JsonSerializer.Serialize(new { userInstruction = caption })), "metadata");
        using var response = await web.Client.PutAsync($"/albums/{web.AlbumId}", redoForm);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [Then("the document has the caption {string}")]
    public async Task DocumentHasCaptionAsync(string caption)
    {
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        var updated = albums.Single(a => a.GetProperty("id").GetInt32() == web.AlbumId);
        Assert.Equal(caption, updated.GetProperty("userInstruction").GetString());
    }

    [Then("the document has {int} pages")]
    public async Task DocumentHasPageCountAsync(int pages)
    {
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        var updated = albums.Single(a => a.GetProperty("id").GetInt32() == web.AlbumId);
        Assert.Equal(pages, updated.GetProperty("photoCount").GetInt32());
    }

    [Then("only the first 2 replacement pages were sent to the AI")]
    public async Task FirstTwoReplacementPagesSentAsync()
    {
        Assert.Equal(2, web.Ai.LastImages.Length);
        Assert.Equal(await WebFixture.ImageAsync("red.png"), web.Ai.LastImages[0].Data.ToArray());
    }

    [Given("I have a processed 2-page document with full-page on page 1 and manual corners on page 2:")]
    public async Task ProcessedTwoPageDocumentWithCropSettingsAsync(Table cornersTable)
    {
        var corners = ParseCorners(cornersTable);
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new ByteArrayContent(image), "files", "two.png");
        form.Add(
            new StringContent(JsonSerializer.Serialize(
                new { pages = new object[] { new { full = true }, new { corners } } },
                JsonSerializerOptions.Web)),
            "metadata");
        await web.UploadAsync(form);
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [When("I fetch the document library for redo")]
    public async Task FetchDocumentLibraryForRedoAsync()
    {
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        _fetchedAlbum = albums.Single(a => a.GetProperty("id").GetInt32() == web.AlbumId);
    }

    [Then("the document exposes page 1 as full-page")]
    public void DocumentExposesPage1AsFullPage()
    {
        var pageOptions = _fetchedAlbum.GetProperty("pageOptions");
        Assert.Equal(2, pageOptions.GetArrayLength());
        Assert.True(pageOptions[0].GetProperty("full").GetBoolean());
        Assert.Equal(JsonValueKind.Null, pageOptions[0].GetProperty("corners").ValueKind);
    }

    [Then("page 2 has the corners:")]
    public void Page2HasTheCorners(Table cornersTable)
    {
        var page2 = _fetchedAlbum.GetProperty("pageOptions")[1];
        Assert.False(page2.GetProperty("full").GetBoolean());
        var corners = page2.GetProperty("corners").Deserialize<CropPoint[]>(JsonSerializerOptions.Web);
        Assert.Equal(ParseCorners(cornersTable), corners);
    }

    private static CropPoint[] ParseCorners(Table table)
    {
        return table.Rows
            .Select(r => new CropPoint(
                double.Parse(r["x"], CultureInfo.InvariantCulture),
                double.Parse(r["y"], CultureInfo.InvariantCulture)))
            .ToArray();
    }

    [Given("a retained Telegram document named {string}")]
    public async Task RetainedTelegramDocumentAsync(string name)
    {
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData
        {
            AlbumId = 42,
            PageIds = [42],
            Telegram = new TelegramMetadata { ChatId = 123, MessageId = 42 }
        });
        await directory.WriteData(42, new PipelineResult(name, []));
        var path = directory.RequireWorkingDirectory(42);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"), Path.Combine(path, "42.png"));
        await web.Services.GetRequiredService<IPdfCreator>().CreatePdf(42);
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, name + ".md"), $"# {name}");
        await web.WaitForStatusAsync(42, "Ready");
    }

    [When("I request a full-page retry from the dashboard")]
    public async Task RequestTelegramRetryAsync()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "42.png");
        Assert.Equal(HttpStatusCode.Accepted, (await web.Client.PutAsync("/albums/42", form)).StatusCode);
    }

    [Then("the original Telegram album is queued for reprocessing")]
    public async Task TelegramAlbumQueuedAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var item = await web.Services.GetRequiredService<AlbumQueue>().Dequeue(timeout.Token);
        Assert.Equal(new WorkItem(42, true), item);
    }

    [When("I delete the document")]
    public async Task DeleteDaemonDocumentAsync()
    {
        using var response = await daemon.App.Client.DeleteAsync(daemon.Url);
        _deleteStatus = response.StatusCode;
        Assert.Equal(HttpStatusCode.NoContent, _deleteStatus);
    }

    [Then("the working directory is removed")]
    public void DaemonWorkingDirectoryRemoved()
    {
        Assert.False(Directory.Exists(Path.Combine(daemon.App.Work, daemon.Id.ToString())));
    }

    [Then("no published files remain")]
    public void DaemonPublishedFilesRemoved()
    {
        Assert.Empty(Directory.GetFiles(daemon.App.Published));
    }

    [Then("the library is empty")]
    public async Task DaemonLibraryIsEmptyAsync()
    {
        Assert.Empty((await daemon.App.Client.GetFromJsonAsync<object[]>("/albums"))!);
    }

    [Given("a retained document {string} with published Markdown and PDF")]
    public async Task RetainedDocumentWithFormatsAsync(string name)
    {
        Directory.CreateDirectory(web.Output);
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(77, new MetaData
        {
            AlbumId = 77,
            PageIds = [77],
            Telegram = new TelegramMetadata { ChatId = 1, MessageId = 77 }
        });
        await directory.WriteData(77, new PublishedAlbum(name, $"# {name}"));
        _retainedWorkingDir = directory.RequireWorkingDirectory(77);
        _retainedMdPath = Path.Combine(web.Output, name + ".md");
        _retainedPdfPath = Path.Combine(web.Output, name + ".pdf");
        await File.WriteAllTextAsync(Path.Combine(_retainedWorkingDir, name + ".pdf"), "PDF");
        await File.WriteAllTextAsync(_retainedMdPath, $"# {name}");
        await File.WriteAllTextAsync(_retainedPdfPath, "PDF");
    }

    [When("I delete the retained document")]
    public async Task DeleteRetainedDocumentAsync()
    {
        using var response = await web.Client.DeleteAsync("/albums/77");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Then("the published Markdown is removed")]
    public void RetainedMarkdownRemoved()
    {
        Assert.False(File.Exists(_retainedMdPath));
    }

    [Then("the published PDF is removed")]
    public void RetainedPdfRemoved()
    {
        Assert.False(File.Exists(_retainedPdfPath));
    }

    [Then("the working copy is removed")]
    public async Task RetainedWorkingCopyRemovedAsync()
    {
        Assert.False(Directory.Exists(_retainedWorkingDir));
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.DeleteAsync("/albums/77")).StatusCode);
    }
}
