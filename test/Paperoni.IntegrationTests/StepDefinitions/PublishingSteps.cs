using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class PublishingSteps(DaemonScenario state)
{
    private byte[] _pdf = [];
    private string _markdown = "";
    private string Published(string filename) => Path.Combine(state.App.Published, filename);
    private string Title => state.Album.GetProperty("name").GetString()!;
    private Task<byte[]> PdfAsync() => state.App.Client.GetByteArrayAsync(state.Url + "/pdf");
    private Task<string> MarkdownAsync() => state.App.Client.GetStringAsync(state.Url + "/md?download=true");

    [Given("I saved the current downloads")]
    public async Task SaveAsync()
    {
        _pdf = await PdfAsync();
        _markdown = await MarkdownAsync();
    }

    [Then("both downloads remain unchanged")]
    public async Task UnchangedAsync()
    {
        Assert.Equal(_pdf, await PdfAsync());
        Assert.Equal(_markdown, await MarkdownAsync());
    }

    [Then("the published PDF has {int} page(s) and matches the download")]
    public async Task PdfMatchesAsync(int pages)
    {
        var pdf = await PdfAsync();
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(pages, document.NumberOfPages);
        Assert.Equal(await File.ReadAllBytesAsync(Published(Title + ".pdf")), pdf);
    }

    [Then("the published Markdown contains {string} and matches the download")]
    public async Task MarkdownMatchesAsync(string reference)
    {
        var markdown = await MarkdownAsync();
        Assert.Contains(reference, markdown);
        Assert.Equal(await File.ReadAllTextAsync(Published(Title + ".md")), markdown);
    }

    [Then("the published files for {string} are gone")]
    public void Removed(string title)
    {
        Assert.False(File.Exists(Published(title + ".pdf")));
        Assert.False(File.Exists(Published(title + ".md")));
    }

    [Given("a directory blocks publication of {string}")]
    public void Block(string file) => Directory.CreateDirectory(Published(file));

    [Given("I remove the obstruction at {string}")]
    public void Unblock(string file) => Directory.Delete(Published(file));

    [Then("{string} has already been published")]
    public void PublishedFile(string file) => Assert.True(File.Exists(Published(file)));

    [Then("exactly one PDF is published")]
    public void SinglePdf() => Assert.Single(Directory.GetFiles(state.App.Published, "*.pdf"));

    [Then("exactly one Markdown file is published")]
    public void SingleMarkdown() => Assert.Single(Directory.GetFiles(state.App.Published, "*.md"));
}
