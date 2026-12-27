using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;
using Paperoni.Pdf;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "web")]
public sealed class SecurityAndAccessTests : IAsyncLifetime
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
    public async Task OnlyExactAllowedHostsCanLoadDashboard()
    {
        _web.Client.DefaultRequestHeaders.Clear();

        _web.Client.DefaultRequestHeaders.Host = "192.168.0.50:5081";
        Assert.Equal(HttpStatusCode.OK, (await _web.Client.GetAsync("/")).StatusCode);

        _web.Client.DefaultRequestHeaders.Host = "Paperoni.example.test:5081";
        Assert.Equal(HttpStatusCode.OK, (await _web.Client.GetAsync("/")).StatusCode);

        _web.Client.DefaultRequestHeaders.Host = "paperoni.example.test.invalid:5081";
        Assert.Equal(HttpStatusCode.Forbidden, (await _web.Client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task MutatingRequestsRequirePaperoniHeaderAndBlockCrossSiteAccess()
    {
        Directory.CreateDirectory(_web.Output);
        var directory = _web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(77, new MetaData
        {
            AlbumId = 77,
            PageIds = [77],
            Telegram = new TelegramMetadata { ChatId = 1, MessageId = 77 }
        });
        await directory.WriteData(77, new PublishedAlbum("Invoice", "# Invoice"));

        using var noHeader = new HttpClient { BaseAddress = _web.Client.BaseAddress };
        noHeader.DefaultRequestHeaders.Host = "Paperoni.example.test:5081";
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.PostAsync("/albums", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.DeleteAsync("/albums/77")).StatusCode);

        noHeader.DefaultRequestHeaders.Host = "example.org";
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.GetAsync("/albums")).StatusCode);
    }

    [Fact]
    public async Task MissingAlbumsAndInvalidPathsReturnNotFound()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _web.Client.GetAsync("/albums/999/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _web.Client.DeleteAsync("/albums/999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _web.Client.GetAsync("/chat/document?name=..%2Finvoice")).StatusCode);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        Assert.Equal(HttpStatusCode.NotFound, (await _web.Client.PutAsync("/albums/999", form)).StatusCode);
    }

    [Fact]
    public async Task EmptyChatRequestIsRejected()
    {
        using var response = await _web.Client.PostAsJsonAsync("/chat", new { messages = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MarkdownPreviewSanitizesScriptsExternalImagesAndLinks()
    {
        var directory = _web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData
        {
            AlbumId = 42,
            PageIds = [42],
            Telegram = new TelegramMetadata { ChatId = 123, MessageId = 42 }
        });
        await directory.WriteData(42, new PipelineResult("Letter", []));
        var path = directory.RequireWorkingDirectory(42);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"), Path.Combine(path, "42.png"));
        await _web.Services.GetRequiredService<IPdfCreator>().CreatePdf(42);
        Directory.CreateDirectory(_web.Output);
        await File.WriteAllTextAsync(Path.Combine(_web.Output, "Letter.md"),
            "# Letter\n<script>alert(1)</script>\n![photo](https://example.org/pixel)\n[link](javascript:alert(1))");

        var preview = await _web.Client.GetFromJsonAsync<JsonElement>("/albums/42/md");
        var html = preview.GetProperty("html").GetString();

        Assert.Contains("<h1>Letter</h1>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("href=", html);
    }

    [Fact]
    public async Task ReadOnlyPublishingDirectoryPreservesAlbumOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(_web.Output);
        var directory = _web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(88, new MetaData
        {
            AlbumId = 88,
            PageIds = [88],
            Telegram = new TelegramMetadata { ChatId = 1, MessageId = 88 }
        });
        await directory.WriteData(88, new PublishedAlbum("Protected", "# Protected"));
        var working = directory.RequireWorkingDirectory(88);
        var mdPath = Path.Combine(_web.Output, "Protected.md");
        await File.WriteAllTextAsync(mdPath, "# Protected");

        File.SetUnixFileMode(_web.Output, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var response = await _web.Client.DeleteAsync("/albums/88");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("permission_denied", payload.GetProperty("code").GetString());
        }
        finally
        {
            File.SetUnixFileMode(_web.Output,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.True(Directory.Exists(working));
        Assert.True(File.Exists(mdPath));
    }
}
