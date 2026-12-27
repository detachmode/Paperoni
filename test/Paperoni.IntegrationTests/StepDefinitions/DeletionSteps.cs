using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class DeletionSteps(WebFixture web)
{
    private string _working = null!;
    private string _mdPath = null!;
    private string _pdfPath = null!;

    [Given("a retained invoice with published Markdown and PDF")]
    public async Task InvoiceAsync()
    {
        Directory.CreateDirectory(web.Output);
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(77, new MetaData { MessageId = 77, ChatId = 1, AlbumMessageIds = [77] });
        await directory.WriteData(77, new PublishedAlbum("Invoice", "# Invoice"));
        _working = directory.RequireWorkingDirectory(77);
        _mdPath = Path.Combine(web.Output, "Invoice.md");
        _pdfPath = Path.Combine(web.Output, "Invoice.pdf");
        await File.WriteAllTextAsync(Path.Combine(_working, "Invoice.pdf"), "PDF");
        await File.WriteAllTextAsync(_mdPath, "# Invoice");
        await File.WriteAllTextAsync(_pdfPath, "PDF");
    }

    [Then("deletion without the dashboard header is forbidden")]
    public async Task ForbiddenAsync()
    {
        using var noHeader = new HttpClient { BaseAddress = web.Client.BaseAddress };
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.DeleteAsync("/albums/77")).StatusCode);
    }

    [When("I delete the invoice with the dashboard header")]
    public async Task DeleteAsync()
    {
        using var deleted = await web.Client.DeleteAsync("/albums/77");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Then("both formats and the working copy are gone and further deletion returns not found")]
    public async Task DeletedAsync()
    {
        Assert.False(Directory.Exists(_working));
        Assert.False(File.Exists(_mdPath));
        Assert.False(File.Exists(_pdfPath));
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.DeleteAsync("/albums/77")).StatusCode);
    }

    [Given("a protected note with a working copy")]
    public async Task ProtectedAsync()
    {
        Directory.CreateDirectory(web.Output);
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(88, new MetaData { MessageId = 88, ChatId = 1, AlbumMessageIds = [88] });
        await directory.WriteData(88, new PublishedAlbum("Protected", "# Protected"));
        _working = directory.RequireWorkingDirectory(88);
        _mdPath = Path.Combine(web.Output, "Protected.md");
        await File.WriteAllTextAsync(_mdPath, "# Protected");
    }

    [When("deletion is attempted in a read-only publishing directory on Unix")]
    public async Task DenyWriteAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(web.Output, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var response = await web.Client.DeleteAsync("/albums/88");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("permission_denied", payload.GetProperty("code").GetString());
        }
        finally
        {
            File.SetUnixFileMode(web.Output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Then("the note and working copy are preserved")]
    public void Preserved()
    {
        Assert.True(Directory.Exists(_working));
        Assert.True(File.Exists(_mdPath));
    }
}
