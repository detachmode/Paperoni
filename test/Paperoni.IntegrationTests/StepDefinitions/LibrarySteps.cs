using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class LibrarySteps(DaemonScenario daemon, WebFixture web)
{
    private const string RenamedNoteName = "2024-06-07 Café & Tea";
    private JsonElement _archived;
    private string _archivedUrl = "";
    private string _invoiceContent = "";
    private JsonElement[] _matches = [];
    private string _noteUrl = "";
    private JsonElement[] _rows = [];
    private string _working = "";

    [Then("searching the library for {string} finds only this document")]
    public async Task DaemonSearchFindsOnlyThisDocumentAsync(string query)
    {
        var ids = await daemon.App.Client.GetFromJsonAsync<int[]>("/albums/search?q=" + Uri.EscapeDataString(query));
        Assert.Equal(new[] { daemon.Id }, ids);
    }

    [Given("working directory retention is {int} days")]
    public void WorkingDirectoryRetentionIs(int days)
    {
        var configured =
            web.Services.GetRequiredService<IConfiguration>()["AlbumProcessing:WorkingDirectoryRetentionDays"];
        Assert.Equal(days.ToString(), configured);
    }

    [Given("a retained letter with its published Markdown and PDF")]
    public async Task RetainedLetterAsync()
    {
        Directory.CreateDirectory(web.Output);
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData
        {
            AlbumId = 42,
            PageIds = [42],
            Telegram = new TelegramMetadata { ChatId = 123, MessageId = 42 }
        });
        await directory.WriteData(42, new PublishedAlbum("Letter", "# Contents"));
        _working = directory.RequireWorkingDirectory(42);
        await File.WriteAllTextAsync(Path.Combine(_working, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.md"), "# Contents");
    }

    [Then("the library lists the letter once as a retained document")]
    public async Task ListedOnceAsRetainedAsync()
    {
        var retained = Assert.Single((await web.Client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.Equal(42, retained.GetProperty("id").GetInt32());
        Assert.False(retained.GetProperty("archived").GetBoolean());
    }

    [When("{int} days pass")]
    public void DaysPass(int days)
    {
        web.Clock.Advance(TimeSpan.FromDays(days));
    }

    [When("automatic cleanup runs")]
    public Task AutomaticCleanupRunsAsync()
    {
        return web.RunCleanupAsync();
    }

    [Then("the library lists the letter as archived")]
    public async Task ListedAsArchivedAsync()
    {
        _archived = Assert.Single((await web.Client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.True(_archived.GetProperty("archived").GetBoolean());
        Assert.False(Directory.Exists(_working));
        _archivedUrl = "/albums/" + _archived.GetProperty("id").GetString();
    }

    [Then("the archived letter can still be downloaded as PDF")]
    public async Task ArchivedPdfDownloadableAsync()
    {
        Assert.Equal("PDF", await web.Client.GetStringAsync(_archivedUrl + "/pdf"));
    }

    [Then("the archived letter can still be downloaded as Markdown")]
    public async Task ArchivedMarkdownDownloadableAsync()
    {
        Assert.Equal("# Contents", await web.Client.GetStringAsync(_archivedUrl + "/md?download=true"));
    }

    [Then("the archived letter can still be previewed as HTML")]
    public async Task ArchivedHtmlPreviewableAsync()
    {
        Assert.Contains("<h1>Contents</h1>", await web.Client.GetStringAsync(_archivedUrl + "/md"));
    }

    [Then("the archived letter has no source photos")]
    public void ArchivedLetterHasNoPhotos()
    {
        Assert.False(_archived.GetProperty("hasImages").GetBoolean());
        Assert.Equal(0, _archived.GetProperty("pages").GetInt32());
    }

    [Then("logs are no longer available for the archived letter")]
    public async Task ArchivedLetterHasNoLogsAsync()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(_archivedUrl + "/logs")).StatusCode);
    }

    [Given("an archived document with a 3-page PDF")]
    public async Task ArchivedThreePagePdfAsync()
    {
        Directory.CreateDirectory(web.Output);
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A4);
        builder.AddPage(PageSize.A4);
        builder.AddPage(PageSize.A4);
        await File.WriteAllBytesAsync(Path.Combine(web.Output, "2026-04-01 MultiPage.pdf"), builder.Build());
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-04-01 MultiPage.md"), "# MultiPage");
    }

    [When("I open the document library")]
    public async Task OpenLibraryAsync()
    {
        _rows = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums") ?? throw new InvalidDataException();
    }

    [Then("the archived document reports {int} pages")]
    public void ArchivedDocumentReportsPages(int pages)
    {
        var doc = Assert.Single(_rows);
        Assert.True(doc.GetProperty("archived").GetBoolean());
        Assert.Equal(pages, doc.GetProperty("pages").GetInt32());
    }

    [Then("the archived document has no source photos")]
    public void ArchivedDocumentHasNoPhotos()
    {
        var doc = Assert.Single(_rows);
        Assert.Equal(0, doc.GetProperty("photoCount").GetInt32());
    }

    [Given("an archived invoice containing {string} and an unrelated note")]
    public async Task ArchivedInvoiceAndUnrelatedNoteAsync(string content)
    {
        _invoiceContent = content;
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-05-12 Invoice.md"),
            $"---\ncounterparty: Acme GmbH\n---\n{content}");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-05-13 Other.md"),
            "# Unrelated note");
    }

    [When("I search the library for {string}")]
    public async Task SearchLibraryAsync(string query)
    {
        _matches = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums/search?q=" + Uri.EscapeDataString(query))
                   ?? throw new InvalidDataException();
    }

    [Then("only the archived invoice is returned")]
    public async Task OnlyArchivedInvoiceReturnedAsync()
    {
        var id = Assert.Single(_matches).GetString();
        Assert.StartsWith("doc-", id);
        Assert.Contains(_invoiceContent, await web.Client.GetStringAsync($"/albums/{id}/md?download=true"));
    }

    [Then("no documents match the search")]
    public void NoSearchMatches()
    {
        Assert.Empty(_matches);
    }

    [Given("a renamed dated note linking to an old PDF alongside unpaired files")]
    public async Task RenamedNoteAndUnpairedFilesAsync()
    {
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, RenamedNoteName + ".md"),
            "---\npdf: \"[[Old.pdf]]\"\n---\n# Letter");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Old.pdf"), "Old");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Solo.pdf"), "Solo");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Notes.md"), "Notes");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Private.txt"), "Private");
    }

    [Then("the dated note opens the linked old PDF")]
    public async Task DatedNoteOpensLinkedPdfAsync()
    {
        Assert.Equal(3, _rows.Length);
        var pair = _rows.Single(row => row.GetProperty("name").GetString()?.Normalize() == RenamedNoteName);
        Assert.Equal(new DateTime(2024, 6, 7), pair.GetProperty("date").GetDateTime());
        _noteUrl = "/albums/" + pair.GetProperty("id").GetString();
        Assert.Equal("Old", await web.Client.GetStringAsync(_noteUrl + "/pdf"));
    }

    [Then("the unpaired PDF has no Markdown")]
    public async Task UnpairedPdfHasNoMarkdownAsync()
    {
        var pdf = _rows.Single(row => row.GetProperty("name").GetString() == "Solo");
        Assert.False(pdf.GetProperty("hasMarkdown").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,
            (await web.Client.GetAsync("/albums/" + pdf.GetProperty("id").GetString() + "/md")).StatusCode);
    }

    [Then("the unpaired Markdown note has no PDF")]
    public async Task UnpairedMarkdownHasNoPdfAsync()
    {
        var md = _rows.Single(row => row.GetProperty("name").GetString() == "Notes");
        Assert.False(md.GetProperty("hasPdf").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync("/albums/doc-unknown/pdf")).StatusCode);
    }

    [When("I remove the PDF link from the note")]
    public Task RemovePdfLinkAsync()
    {
        return File.WriteAllTextAsync(Path.Combine(web.Output, RenamedNoteName + ".md"), "# New contents");
    }

    [Then("the note no longer serves a PDF")]
    public async Task NoteNoLongerServesPdfAsync()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(_noteUrl + "/pdf")).StatusCode);
    }

    [Then("the note serves the updated Markdown")]
    public async Task NoteServesUpdatedMarkdownAsync()
    {
        Assert.Equal("# New contents", await web.Client.GetStringAsync(_noteUrl + "/md?download=true"));
    }
}
