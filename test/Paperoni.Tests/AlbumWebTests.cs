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
        var albums = await _client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.Equal(pdf.Length, albums[0].GetProperty("pdfSize").GetInt64());
        Assert.Equal(2, albums[0].GetProperty("photoCount").GetInt32());
        Assert.Equal("Done", albums[0].GetProperty("report").GetProperty("stage").GetString());
        Assert.Equal(4, albums[0].GetProperty("report").GetProperty("steps").GetArrayLength());
        Assert.Equal(image, await _client.GetByteArrayAsync(url + "/photos/1"));
        var thumb = await _client.GetByteArrayAsync(url + "/photos/1?thumb=true");
        Assert.True(thumb.Length > 0);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/photos/3")).StatusCode);
        var logs = await _client.GetFromJsonAsync<JsonElement>(url + "/logs");
        Assert.Equal(id, logs.GetProperty("albumId").GetInt32());
        Assert.Equal("Ready", logs.GetProperty("status").GetString());
        Assert.True(logs.GetProperty("cropDecisions").GetArrayLength() >= 2);
        var markdown = await File.ReadAllTextAsync(Path.Combine(Output, "Lorem Ipsum.md"));
        Assert.Equal(markdown, await _client.GetStringAsync(url + "/md?download=true"));
        var preview = await _client.GetFromJsonAsync<JsonElement>(url + "/md");
        Assert.Contains("<h1>Fake summary for testing</h1>", preview.GetProperty("html").GetString());
        Assert.Equal(markdown, preview.GetProperty("markdown").GetString());
        Assert.Contains("paperoni-theme", await _client.GetStringAsync("/theme.js"));
        Assert.Contains("setupCamera", await _client.GetStringAsync("/camera.js"));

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
    public async Task AutomaticAiRequiresNeuralWattConfiguration()
    {
        var capability = await _client.GetFromJsonAsync<JsonElement>("/corners/decision");
        Assert.False(capability.GetProperty("enabled").GetBoolean());
        using var response = await _client.PostAsJsonAsync("/corners/decision", new { image = "unused" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
        Assert.False(result.GetProperty("decisionEnabled").GetBoolean());
        var presets = result.GetProperty("presets");
        Assert.Equal(4, presets.GetArrayLength());
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("bestPreset").GetString()));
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

    [Fact]
    public async Task RotateUploadRotatesSavedPhotoAndRejectsInvalidAngle()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));

        using var badForm = new MultipartFormDataContent();
        badForm.Add(new ByteArrayContent(image), "files", "bad.png");
        badForm.Add(new StringContent("45"), "rotate0");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/albums", badForm)).StatusCode);

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(image), "files", "rotated.png");
        form.Add(new StringContent("90"), "rotate0");
        using var response = await _client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var saved = await _client.GetByteArrayAsync($"/albums/{id}/photos/1");
        Assert.NotEqual(image, saved);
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
    public async Task MultipartRedoReplacesAlbumPhotosAndAppliesRotationAndCaption()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        using var initial = new MultipartFormDataContent();
        initial.Add(new ByteArrayContent(image), "files", "one.png");
        initial.Add(new StringContent("Original caption"), "caption");
        using var created = await _client.PostAsync("/albums", initial);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        foreach (var service in _services.GetServices<IHostedService>())
        {
            await service.StartAsync(default);
        }

        await WaitForStatus("Ready");

        using var redoForm = new MultipartFormDataContent();
        redoForm.Add(new ByteArrayContent(image), "files", "page1.png");
        redoForm.Add(new ByteArrayContent(image), "files", "page2.png");
        redoForm.Add(new StringContent("90"), "rotate0");
        redoForm.Add(new StringContent("Updated redo caption"), "caption");
        using var redoResponse = await _client.PostAsync($"/albums/{id}/redo", redoForm);
        Assert.Equal(HttpStatusCode.Accepted, redoResponse.StatusCode);
        await WaitForStatus("Ready");

        var albums = await _client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        var updated = albums.Single(a => a.GetProperty("id").GetInt32() == id);
        Assert.Equal("Updated redo caption", updated.GetProperty("caption").GetString());
        Assert.Equal(2, updated.GetProperty("photoCount").GetInt32());
    }

    [Fact]
    public async Task ChatEndpointAnswersUsingScannedDocumentsAndRejectsEmptyRequests()
    {
        Directory.CreateDirectory(Output);
        await File.WriteAllTextAsync(Path.Combine(Output, "2026-12-25 Invoice.md"), "# Invoice\nTotal due: 72.31 EUR");

        _ai.Responses = ["72.31 EUR [[D1]][[D1]][[D999]]"];
        var empty = await _client.PostAsJsonAsync("/chat", new { messages = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var ok = await _client.PostAsJsonAsync("/chat", new
        {
            messages = new[] { new { role = "user", content = "What is the total?" } }
        });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var json = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("reply").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("html").GetString()));
        Assert.Equal(1, json.GetProperty("documentCount").GetInt32());
        Assert.Equal("72.31 EUR", json.GetProperty("reply").GetString());
        var source = Assert.Single(json.GetProperty("sources").EnumerateArray());
        Assert.Equal("2026-12-25 Invoice", source.GetProperty("name").GetString());
        var note = await _client.GetStringAsync("/chat/document?name=2026-12-25%20Invoice");
        Assert.Contains("72.31 EUR", note);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/chat/document?name=..%2Finvoice")).StatusCode);
    }

    [Fact]
    public async Task ChatLinksOnlyCitedAlbumsAndOmitsLinksForGeneralReplies()
    {
        var directory = _services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new PublishedAlbum("Letter", "The appointment is on Monday."));
        Directory.CreateDirectory(Output);
        await File.WriteAllTextAsync(Path.Combine(Output, "Letter.md"), "The appointment is on Monday.");
        await File.WriteAllTextAsync(Path.Combine(Output, "Other.md"), "Unrelated");
        _ai.Responses = ["Monday, according to Letter.", "Hello!"];
        var request = new { messages = new[] { new { role = "user", content = "When?" } } };
        using var first = await _client.PostAsJsonAsync("/chat", request);
        var answer = await first.Content.ReadFromJsonAsync<JsonElement>();
        var source = Assert.Single(answer.GetProperty("sources").EnumerateArray());
        Assert.Equal(42, source.GetProperty("albumId").GetInt32());
        using var second = await _client.PostAsJsonAsync("/chat", request);
        Assert.Empty((await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sources").EnumerateArray());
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
