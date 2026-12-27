using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class SharedDaemonSteps(DaemonScenario state)
{
    private string _savedMarkdown = "";
    private byte[] _savedPdf = [];

    private string Title => state.Album.GetProperty("name").GetString()!;

    private string PublishedPath(string filename)
    {
        return Path.Combine(state.App.Published, filename);
    }

    private Task<byte[]> DownloadPdfAsync()
    {
        return state.App.Client.GetByteArrayAsync(state.Url + "/pdf");
    }

    private Task<string> DownloadMarkdownAsync()
    {
        return state.App.Client.GetStringAsync(state.Url + "/md?download=true");
    }

    [Given("the AI page limit is {int}")]
    public void SetAiPageLimit(int maxPages)
    {
        state.App.AiMaxPages = maxPages;
    }

    [Given("the AI extracts title {string} and text {string}")]
    public void ConfigureAiTitleAndText(string title, string text)
    {
        state.App.Ai.Reply(title, text);
    }

    [When("the AI recovers and titles the document {string}")]
    public void AiRecoversWithTitle(string title)
    {
        state.App.Ai.Reply(title);
    }

    [Given("I have a published document named {string}")]
    public Task PublishDocumentAsync(string title)
    {
        return state.PublishAsync(title);
    }

    [Given("I have a published document named {string} containing {string}")]
    public Task PublishDocumentWithTextAsync(string title, string text)
    {
        return state.PublishAsync(title, text);
    }

    [Given("I note its current PDF and Markdown downloads")]
    public async Task SaveDownloadsAsync()
    {
        _savedPdf = await DownloadPdfAsync();
        _savedMarkdown = await DownloadMarkdownAsync();
    }

    [When("I scan a photo")]
    public async Task ScanPhotoAsync()
    {
        state.Id = await state.App.UploadAsync("red.png");
    }

    [When("I retry the document")]
    public Task RetryDocumentAsync()
    {
        state.AiRequestsBeforeAction = state.App.Ai.Requests.Count;
        return state.App.RedoAsync(state.Id);
    }

    [When("Paperoni restarts")]
    public Task RestartPaperoniAsync()
    {
        return state.App.RestartAsync();
    }

    [Then("the document becomes ready as {string}")]
    public async Task DocumentReadyAsync(string title)
    {
        await state.WaitAsync("Ready");
        Assert.Equal(title, state.Album.GetProperty("name").GetString());
    }

    [Then("the published PDF has {int} page(s)")]
    public async Task PublishedPdfPageCountAsync(int pages)
    {
        var pdf = await File.ReadAllBytesAsync(PublishedPath(Title + ".pdf"));
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(pages, document.NumberOfPages);
    }

    [Then("the downloaded PDF matches the published PDF")]
    public async Task DownloadedPdfMatchesPublishedAsync()
    {
        var downloaded = await DownloadPdfAsync();
        var published = await File.ReadAllBytesAsync(PublishedPath(Title + ".pdf"));
        Assert.Equal(published, downloaded);
    }

    [Then("the published Markdown contains {string}")]
    public async Task PublishedMarkdownContainsAsync(string text)
    {
        var published = await File.ReadAllTextAsync(PublishedPath(Title + ".md"));
        Assert.Contains(text, published);
    }

    [Then("the downloaded Markdown matches the published Markdown")]
    public async Task DownloadedMarkdownMatchesPublishedAsync()
    {
        var downloaded = await DownloadMarkdownAsync();
        var published = await File.ReadAllTextAsync(PublishedPath(Title + ".md"));
        Assert.Equal(published, downloaded);
    }

    [Then("both downloads remain unchanged")]
    public async Task DownloadsUnchangedAsync()
    {
        Assert.Equal(_savedPdf, await DownloadPdfAsync());
        Assert.Equal(_savedMarkdown, await DownloadMarkdownAsync());
    }

    [Then("exactly one PDF is published")]
    public void SinglePdfPublished()
    {
        Assert.Single(Directory.GetFiles(state.App.Published, "*.pdf"));
    }
}
