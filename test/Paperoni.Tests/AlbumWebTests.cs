using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Paperoni.Ai;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;
using Paperoni.Telegram;
using UglyToad.PdfPig;

namespace Paperoni.Tests;

[CollectionDefinition(nameof(AlbumWebTests), DisableParallelization = true)]
public sealed class AlbumWebCollection;

[Collection(nameof(AlbumWebTests))]
public sealed class AlbumWebTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("paperoni-web-");
    private readonly FakeChatClient _ai = new();
    private readonly HttpClient _client = new();
    private ServiceProvider _services = null!;
    private WebApplication _app = null!;
    private string Output => Path.Combine(_root.FullName, "published");

    public async Task InitializeAsync()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PaperoniWorkingDirectory"] = _root.FullName,
            ["AlbumProcessing:MarkdownOutputPath"] = Output,
            ["AlbumProcessing:PdfOutputPath"] = Output,
            ["Ai:ScriptFilePath"] = Path.Combine(AppContext.BaseDirectory, "TestPipeline.csx"),
            ["Ai:Endpoint"] = "http://localhost",
            ["Ai:Model"] = "fake",
            ["Cropping:Mode"] = "OpenCvOnly"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddDiagnostics(config);
        services.AddPaperoniWorkingDirectory(config);
        services.AddAiService(config);
        services.AddSingleton<IChatClient>(_ai);
        services.AddSingleton<ITelegramReplier, NoOpTelegramReplier>();
        services.AddImageProcessing(config);
        services.AddAlbumProcessor(config);
        services.AddSingleton<AlbumWebServer>();
        _services = services.BuildServiceProvider();
        _app = _services.GetRequiredService<AlbumWebServer>().Build(0);
        await _app.StartAsync();
        _client.BaseAddress = new Uri(_app.Urls.Single());
        _client.DefaultRequestHeaders.Add("X-Paperoni", "1");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        foreach (var service in _services.GetServices<IHostedService>())
        {
            await service.StopAsync(default);
        }

        await _services.DisposeAsync();
        _root.Delete(true);
    }

    [Fact]
    public async Task UploadPublishesBothFilesAndRedoDisablesCroppingForOneRun()
    {
        using var form = new MultipartFormDataContent();
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new ByteArrayContent(image), "files", "two.png");
        form.Add(new StringContent("Two pages"), "caption");
        using var response = await _client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.True(id < 0);
        var url = $"/albums/{id}";
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync(url + "/redo?skipCrop=true", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/pdf")).StatusCode);

        foreach (var service in _services.GetServices<IHostedService>())
        {
            await service.StartAsync(default);
        }

        await WaitForStatus("Ready");
        var pdf = await _client.GetByteArrayAsync(url + "/pdf");
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(Output, "Lorem Ipsum.pdf")), pdf);
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(2, document.NumberOfPages);
        var markdown = await File.ReadAllTextAsync(Path.Combine(Output, "Lorem Ipsum.md"));
        Assert.Equal(markdown, await _client.GetStringAsync(url + "/md?download=true"));
        var preview = await _client.GetFromJsonAsync<JsonElement>(url + "/md");
        Assert.Contains("<h1>Fake summary for testing</h1>", preview.GetProperty("html").GetString());

        foreach (var skip in new[] { true, false })
        {
            var redo = await _client.PostAsync(url + "/redo?skipCrop=" + skip, null);
            Assert.Equal(HttpStatusCode.Accepted, redo.StatusCode);
            await WaitForStatus("Ready");
            var decision = await File.ReadAllTextAsync(Path.Combine(_root.FullName, id.ToString(), "1001.cropDecision.json"));
            using var json = JsonDocument.Parse(decision);
            Assert.Equal(skip ? "Off" : "OpenCvOnly", json.RootElement.GetProperty("mode").GetString());
        }

        _ai.ShouldThrow = true;
        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsync(url + "/redo?skipCrop=false", null)).StatusCode);
        await WaitForStatus("Failed");
        Assert.Equal(markdown, await _client.GetStringAsync(url + "/md?download=true"));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(Output, "Lorem Ipsum.pdf")),
            await _client.GetByteArrayAsync(url + "/pdf"));
    }

    [Fact]
    public async Task AdjustedCornersFollowTheirPageAndFullPageRedoBypassesThem()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        using var detection = await _client.PostAsync("/corners", new ByteArrayContent(image));
        detection.EnsureSuccessStatusCode();
        var result = await detection.Content.ReadFromJsonAsync<JsonElement>();
        var corners = result.GetProperty("corners").Deserialize<CropPoint[]>(JsonSerializerOptions.Web);
        Assert.NotNull(corners);
        Assert.Equal(4, corners.Length);
        Assert.All(corners, point =>
        {
            Assert.InRange(point.X, 0, 1);
            Assert.InRange(point.Y, 0, 1);
        });

        corners[0] = new CropPoint(0.18, 0.12);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(image), "files", "first.png");
        form.Add(new ByteArrayContent(image), "files", "second.png");
        form.Add(new StringContent(JsonSerializer.Serialize(corners, JsonSerializerOptions.Web)), "corners1");
        using var response = await _client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        foreach (var service in _services.GetServices<IHostedService>())
        {
            await service.StartAsync(default);
        }

        await WaitForStatus("Ready");
        var url = $"/albums/{id}";
        var original = await _client.GetByteArrayAsync(url + "/pages/1");
        var adjusted = await _client.GetByteArrayAsync(url + "/pages/2");
        Assert.NotEqual(original, adjusted);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/pages/3")).StatusCode);
        var decision = Path.Combine(_root.FullName, id.ToString(), "1002.cropDecision.json");
        using var artifact = JsonDocument.Parse(await File.ReadAllTextAsync(decision));
        Assert.Equal("Manual", artifact.RootElement.GetProperty("finalStrategy").GetString());

        using var redo = await _client.PostAsync(url + "/redo?skipCrop=true", null);
        Assert.Equal(HttpStatusCode.Accepted, redo.StatusCode);
        await WaitForStatus("Ready");
        Assert.Equal(await _client.GetByteArrayAsync(url + "/pages/1"), await _client.GetByteArrayAsync(url + "/pages/2"));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("[]")]
    [InlineData("""[{"x":0,"y":0},{"x":1,"y":1},{"x":0,"y":1},{"x":1,"y":0}]""")]
    [InlineData("""[{"x":-1,"y":0},{"x":1,"y":0},{"x":1,"y":1},{"x":0,"y":1}]""")]
    public async Task InvalidCornerSelectionDoesNotQueueOrRetainPhotos(string corners)
    {
        using var form = new MultipartFormDataContent();
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new StringContent(corners), "corners0");
        using var response = await _client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _services.GetRequiredService<AlbumQueue>().PendingCount);
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public async Task RetainedTelegramAlbumSupportsSafePreviewAndRetry()
    {
        var directory = _services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData { MessageId = 42, ChatId = 123, AlbumMessageIds = [42] });
        await directory.WriteData(42, new PipelineResult("Letter", []));
        var path = directory.RequireWorkingDirectory(42);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"), Path.Combine(path, "42.png"));
        await _services.GetRequiredService<IPdfCreator>().CreatePdf(42);
        Directory.CreateDirectory(Output);
        await File.WriteAllTextAsync(Path.Combine(Output, "Letter.md"),
            "# Letter\n<script>alert(1)</script>\n![photo](https://example.org/pixel)\n[link](javascript:alert(1))");
        await WaitForStatus("Ready");
        var preview = await _client.GetFromJsonAsync<JsonElement>("/albums/42/md");
        var html = preview.GetProperty("html").GetString();
        Assert.Contains("<h1>Letter</h1>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("href=", html);
        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsync("/albums/42/redo?skipCrop=true", null)).StatusCode);
        var item = await _services.GetRequiredService<AlbumQueue>().Dequeue();
        Assert.Equal(new WorkItem(42, true, SkipCrop: true), item);
    }

    [Fact]
    public async Task RejectsInvalidUploadsUnknownAlbumsAndCrossSitePostsWithoutCreatingFiles()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("not an image"), "files", "photo.png");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/albums", form)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/albums/999/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/albums/999/redo?skipCrop=false", null)).StatusCode);
        _client.DefaultRequestHeaders.Clear();
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync("/albums", form)).StatusCode);
        _client.DefaultRequestHeaders.Host = "example.org";
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/albums")).StatusCode);
        Assert.Empty(_root.GetFileSystemInfos());
    }

    private async Task WaitForStatus(string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var albums = await _client.GetFromJsonAsync<JsonElement[]>("/albums", timeout.Token);
            if (albums is { Length: 1 } &&
                albums[0].GetProperty("status").GetString() == expected)
            {
                return;
            }

            await Task.Delay(50, timeout.Token);
        }
    }
}
