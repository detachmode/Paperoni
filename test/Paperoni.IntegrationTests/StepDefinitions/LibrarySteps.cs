using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class LibrarySteps(WebFixture web)
{
    private const string Name = "2024-06-07 Café & Tea";
    private string _working = null!;
    private string _url = null!;
    private JsonElement[] _rows = [];
    private JsonElement[] _matches = [];

    [Given("a retained letter and its published files")]
    public async Task RetainedAsync()
    {
        Directory.CreateDirectory(web.Output);
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData { MessageId = 42, ChatId = 123, AlbumMessageIds = [42] });
        await directory.WriteData(42, new PublishedAlbum("Letter", "# Contents"));
        _working = directory.RequireWorkingDirectory(42);
        await File.WriteAllTextAsync(Path.Combine(_working, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.md"), "# Contents");
    }

    [Then("the library lists the retained letter only once")]
    public async Task SingleAsync()
    {
        var retained = Assert.Single((await web.Client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.Equal(42, retained.GetProperty("id").GetInt32());
        Assert.False(retained.GetProperty("archived").GetBoolean());
    }

    [When("the working copy is removed")]
    public void RemoveWorkingCopy()
    {
        Directory.Delete(_working, true);
    }

    [Then("the archived letter still offers both downloads and a preview but no photos or logs")]
    public async Task ArchivedAsync()
    {
        var archived = Assert.Single((await web.Client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.True(archived.GetProperty("archived").GetBoolean());
        Assert.False(archived.GetProperty("hasImages").GetBoolean());
        Assert.Equal(0, archived.GetProperty("pages").GetInt32());
        var url = "/albums/" + archived.GetProperty("id").GetString();
        Assert.Equal("PDF", await web.Client.GetStringAsync(url + "/pdf"));
        Assert.Equal("# Contents", await web.Client.GetStringAsync(url + "/md?download=true"));
        Assert.Contains("<h1>Contents</h1>", await web.Client.GetStringAsync(url + "/md"));
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(url + "/logs")).StatusCode);
        Assert.False(Directory.Exists(_working));
    }

    [Given("a published document with a three-page PDF")]
    public async Task ThreePagesAsync()
    {
        Directory.CreateDirectory(web.Output);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        await File.WriteAllBytesAsync(Path.Combine(web.Output, "2026-04-01 MultiPage.pdf"), builder.Build());
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-04-01 MultiPage.md"), "# MultiPage");
    }

    [When("I list the library")]
    public async Task ListAsync()
    {
        _rows = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums") ?? throw new InvalidDataException();
    }

    [Then("the archived document has three pages and no source photos")]
    public void CheckPages()
    {
        var doc = Assert.Single(_rows);
        Assert.True(doc.GetProperty("archived").GetBoolean());
        Assert.Equal(3, doc.GetProperty("pages").GetInt32());
        Assert.Equal(0, doc.GetProperty("photoCount").GetInt32());
    }

    [Given("an invoice with a payment reference and an unrelated note")]
    public async Task InvoiceAsync()
    {
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-05-12 Invoice.md"),
            "---\ncounterparty: Acme GmbH\n---\nSEPA-Lastschrift reference PN7-0003-0845");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-05-13 Other.md"),
            "# Unrelated note");
    }

    [When("I search the library for {string}")]
    public async Task SearchAsync(string query)
    {
        _matches = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums/search?q=" + Uri.EscapeDataString(query))
                   ?? throw new InvalidDataException();
    }

    [Then("only the archived invoice matches")]
    public async Task InvoiceMatchesAsync()
    {
        var id = Assert.Single(_matches).GetString();
        Assert.StartsWith("doc-", id);
        Assert.Contains("PN7-0003-0845", await web.Client.GetStringAsync($"/albums/{id}/md?download=true"));
    }

    [Then("there are no search results")]
    public void NoResults()
    {
        Assert.Empty(_matches);
    }

    [Given("a renamed note linking to an old PDF alongside unpaired files")]
    public async Task RenamedAsync()
    {
        Directory.CreateDirectory(web.Output);
        var note = Path.Combine(web.Output, Name + ".md");
        await File.WriteAllTextAsync(note, "---\npdf: \"[[Old.pdf]]\"\n---\n# Letter");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Old.pdf"), "Old");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Solo.pdf"), "Solo");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Notes.md"), "Notes");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Private.txt"), "Private");
    }

    [Then("the dated note links to the old PDF and unpaired documents offer only available formats")]
    public async Task FormatsAsync()
    {
        Assert.Equal(3, _rows.Length);
        var pair = _rows.Single(row => row.GetProperty("name").GetString()?.Normalize() == Name);
        Assert.Equal(new DateTime(2024, 6, 7), pair.GetProperty("date").GetDateTime());
        _url = "/albums/" + pair.GetProperty("id").GetString();
        Assert.Equal("Old", await web.Client.GetStringAsync(_url + "/pdf"));
        var pdf = _rows.Single(row => row.GetProperty("name").GetString() == "Solo");
        Assert.False(pdf.GetProperty("hasMarkdown").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync("/albums/" + pdf.GetProperty("id").GetString() + "/md")).StatusCode);
        var md = _rows.Single(row => row.GetProperty("name").GetString() == "Notes");
        Assert.False(md.GetProperty("hasPdf").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync("/albums/doc-unknown/pdf")).StatusCode);
    }

    [When("I remove the PDF link from the note")]
    public async Task UnlinkAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(web.Output, Name + ".md"), "# New contents");
    }

    [Then("the note offers only the updated Markdown")]
    public async Task UpdatedAsync()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync(_url + "/pdf")).StatusCode);
        Assert.Equal("# New contents", await web.Client.GetStringAsync(_url + "/md?download=true"));
    }
}
