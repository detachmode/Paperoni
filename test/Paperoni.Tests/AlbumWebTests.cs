using System.IO.Compression;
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
            ["Web:AllowedHosts"] = "192.168.0.50; paperoni.example.test",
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
    public async Task PublishedFilesSurviveWorkingDirectoryCleanupWithoutDuplicateCards()
    {
        Directory.CreateDirectory(Output);
        var directory = _services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData { MessageId = 42, ChatId = 123, AlbumMessageIds = [42] });
        await directory.WriteData(42, new PublishedAlbum("Letter", "# Contents"));
        var working = directory.RequireWorkingDirectory(42);
        await File.WriteAllTextAsync(Path.Combine(working, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(Output, "Letter.pdf"), "PDF");
        await File.WriteAllTextAsync(Path.Combine(Output, "Letter.md"), "# Contents");
        var retained = Assert.Single((await _client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.Equal(42, retained.GetProperty("id").GetInt32());
        Assert.False(retained.GetProperty("archived").GetBoolean());

        Directory.Delete(working, true);
        var archived = Assert.Single((await _client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.True(archived.GetProperty("archived").GetBoolean());
        Assert.False(archived.GetProperty("hasImages").GetBoolean());
        Assert.Equal(0, archived.GetProperty("pages").GetInt32());
        var url = "/albums/" + archived.GetProperty("id").GetString();
        Assert.Equal("PDF", await _client.GetStringAsync(url + "/pdf"));
        Assert.Equal("# Contents", await _client.GetStringAsync(url + "/md?download=true"));
        Assert.Contains("<h1>Contents</h1>", await _client.GetStringAsync(url + "/md"));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/logs")).StatusCode);
        Assert.False(Directory.Exists(working));
    }

    [Fact]
    public async Task LibraryDocumentsReportPdfPageCount()
    {
        Directory.CreateDirectory(Output);
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        await File.WriteAllBytesAsync(Path.Combine(Output, "2026-04-01 MultiPage.pdf"), builder.Build());
        await File.WriteAllTextAsync(Path.Combine(Output, "2026-04-01 MultiPage.md"), "# MultiPage");

        var doc = Assert.Single((await _client.GetFromJsonAsync<JsonElement[]>("/albums"))!);
        Assert.True(doc.GetProperty("archived").GetBoolean());
        Assert.Equal(3, doc.GetProperty("pages").GetInt32());
        Assert.Equal(0, doc.GetProperty("photoCount").GetInt32());
    }

    [Fact]
    public async Task ServesSelfHostedPdfJsAssets()
    {
        foreach (var path in new[] { "/pdf.min.mjs", "/pdf.worker.min.mjs" })
        {
            using var response = await _client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
            Assert.True((await response.Content.ReadAsByteArrayAsync()).Length > 10_000);
        }
    }

    [Fact]
    public async Task ServesPwaManifestAndSvgIcon()
    {
        using var manifest = await _client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        var manifestText = await manifest.Content.ReadAsStringAsync();
        Assert.Contains("/icon.svg", manifestText);

        using var icon = await _client.GetAsync("/icon.svg");
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal("image/svg+xml", icon.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SearchMatchesMarkdownBodyText()
    {
        Directory.CreateDirectory(Output);
        await File.WriteAllTextAsync(Path.Combine(Output, "2026-05-12 Invoice.md"),
            "---\ncounterparty: Acme GmbH\n---\nSEPA-Lastschrift reference PN7-0003-0845");
        await File.WriteAllTextAsync(Path.Combine(Output, "2026-05-13 Other.md"),
            "# Unrelated note");

        var matches = await _client.GetFromJsonAsync<JsonElement[]>("/albums/search?q=SEPA-Lastschrift+PN7-0003");
        Assert.NotNull(matches);
        var id = Assert.Single(matches).GetString();
        Assert.StartsWith("doc-", id);

        var none = await _client.GetFromJsonAsync<JsonElement[]>("/albums/search?q=nonexistent-token-xyz");
        Assert.NotNull(none);
        Assert.Empty(none);
    }

    [Fact]
    public async Task ConfigEndpointReportsConfiguredModels()
    {
        var config = await _client.GetFromJsonAsync<JsonElement>("/config");
        Assert.True(config.TryGetProperty("summaryModel", out _));
        Assert.True(config.TryGetProperty("chatModel", out _));
    }

    [Fact]
    public async Task LibraryMatchesRenamedNotesAndOnlyServesAvailableFormats()
    {
        Directory.CreateDirectory(Output);
        const string Name = "2024-06-07 Café & Tea";
        var note = Path.Combine(Output, Name + ".md");
        await File.WriteAllTextAsync(note, "---\npdf: \"[[Old.pdf]]\"\n---\n# Letter");
        await File.WriteAllTextAsync(Path.Combine(Output, "Old.pdf"), "Old");
        await File.WriteAllTextAsync(Path.Combine(Output, "Solo.pdf"), "Solo");
        await File.WriteAllTextAsync(Path.Combine(Output, "Notes.md"), "Notes");
        await File.WriteAllTextAsync(Path.Combine(Output, "Private.txt"), "Private");
        var rows = await _client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(rows);
        Assert.Equal(3, rows.Length);
        var pair = rows.Single(row => row.GetProperty("name").GetString()?.Normalize() == Name);
        Assert.Equal(new DateTime(2024, 6, 7), pair.GetProperty("date").GetDateTime());
        var url = "/albums/" + pair.GetProperty("id").GetString();
        Assert.Equal("Old", await _client.GetStringAsync(url + "/pdf"));
        var pdf = rows.Single(row => row.GetProperty("name").GetString() == "Solo");
        Assert.False(pdf.GetProperty("hasMarkdown").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/albums/" + pdf.GetProperty("id").GetString() + "/md")).StatusCode);
        var md = rows.Single(row => row.GetProperty("name").GetString() == "Notes");
        Assert.False(md.GetProperty("hasPdf").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/albums/doc-unknown/pdf")).StatusCode);
        await File.WriteAllTextAsync(note, "# New contents");
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/pdf")).StatusCode);
        Assert.Equal("# New contents", await _client.GetStringAsync(url + "/md?download=true"));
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
        // The example is already a full page. Its body text used to be
        // recommended as a crop, losing the heading.
        Assert.Equal(JsonValueKind.Null, result.GetProperty("corners").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("bestPreset").ValueKind);
        var presets = result.GetProperty("presets").EnumerateArray().ToArray();
        Assert.Equal("lines", Assert.Single(presets).GetProperty("id").GetString());
        Assert.All(presets, p => Assert.False(p.GetProperty("recommended").GetBoolean()));

        CropPoint[] corners = [new(0.18, 0.12), new(1, 0), new(1, 1), new(0, 1)];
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
        Assert.Equal(original, await _client.GetByteArrayAsync(url + "/thumbnail"));
        var adjusted = await _client.GetByteArrayAsync(url + "/pages/2");
        Assert.NotEqual(original, adjusted);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url + "/pages/3")).StatusCode);
        var automatic = Path.Combine(_root.FullName, id.ToString(), "1001.cropDecision.json");
        using var first = JsonDocument.Parse(await File.ReadAllTextAsync(automatic));
        Assert.Equal("NoCrop", first.RootElement.GetProperty("finalStrategy").GetString());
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
        Assert.Contains("/assets/index-", note);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/chat/document?name=..%2Finvoice")).StatusCode);
    }

    [Fact]
    public async Task ChatRendersBoldListLabelsAfterExtractingInlineCitations()
    {
        Directory.CreateDirectory(Output);
        await File.WriteAllTextAsync(Path.Combine(Output, "Statement.md"), "Example");
        _ai.Responses = ["""
            ## Documents

            1. **[[D1]] – 22.06.2026:** First statement
            2. ** – 22.07.2026:** Second statement
            3. **Summary: [[D1]]** See `**example**`.

            | Month | Count |
            | --- | --- |
            | June | 1 |

            ```
            ** literal **
            ```
            """];

        using var response = await _client.PostAsJsonAsync("/chat", new
        {
            messages = new[] { new { role = "user", content = "List statements" } }
        });
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        var html = result.GetProperty("html").GetString();
        Assert.Contains("<ol>", html);
        Assert.Contains("<strong>22.06.2026:</strong>", html);
        Assert.Contains("<strong>22.07.2026:</strong>", html);
        Assert.Contains("<strong>Summary:</strong>", html);
        Assert.Contains("<code>**example**</code>", html);
        Assert.Contains("** literal **", html);
        Assert.Contains("<table>", html);
        Assert.DoesNotContain("[[D1]]", html);
        Assert.Single(result.GetProperty("sources").EnumerateArray());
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
    public async Task ChatUsesToolCallingToSearchAndReadAnyDocument()
    {
        Directory.CreateDirectory(Output);
        var oldRecipe = Path.Combine(Output, "2026-08-08 Mohn-Kaesekuchen.md");
        await File.WriteAllTextAsync(oldRecipe, "# Mohn-Kaesekuchen\nZutaten: 250g Mohn, 500g Quark, Kirschen.");
        File.SetLastWriteTimeUtc(oldRecipe, new DateTime(2026, 8, 8, 0, 0, 0, DateTimeKind.Utc));

        for (var i = 1; i <= 25; i++)
        {
            var newer = Path.Combine(Output, $"2026-11-{i:00} Invoice {i}.md");
            await File.WriteAllTextAsync(newer, new string('x', 1000));
            File.SetLastWriteTimeUtc(newer, new DateTime(2026, 11, i, 0, 0, 0, DateTimeKind.Utc));
        }

        string? toolResultSeen = null;
        _ai.Handler = (messages, options) =>
        {
            Assert.NotNull(options?.Tools);
            Assert.Contains(options!.Tools!, t => t.Name == "search_documents");
            Assert.Contains(options.Tools!, t => t.Name == "read_document");

            var list = messages.ToList();
            var toolMsg = list.LastOrDefault(m => m.Role == ChatRole.Tool);
            if (toolMsg is null)
            {
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new FunctionCallContent("call-1", "read_document", new Dictionary<string, object?> { ["documentNumber"] = 26 })
                ]));
            }

            toolResultSeen = toolMsg.Contents.OfType<FunctionResultContent>().FirstOrDefault()?.Result?.ToString();
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Du brauchst 250g Mohn und 500g Quark. [[D26]]"));
        };

        using var response = await _client.PostAsJsonAsync("/chat", new
        {
            messages = new[] { new { role = "user", content = "Was brauche ich fuer den Mohnkuchen?" } }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(26, json.GetProperty("documentCount").GetInt32());
        Assert.Contains("250g Mohn", toolResultSeen);
        Assert.Contains("250g Mohn", json.GetProperty("reply").GetString());
        var source = Assert.Single(json.GetProperty("sources").EnumerateArray());
        Assert.Equal("2026-08-08 Mohn-Kaesekuchen", source.GetProperty("name").GetString());
    }

    [Fact]
    public async Task DashboardHostsMatchExactlyAndStillRequirePostHeader()
    {
        _client.DefaultRequestHeaders.Clear();
        _client.DefaultRequestHeaders.Host = "192.168.0.50:5081";
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/")).StatusCode);
        _client.DefaultRequestHeaders.Host = "Paperoni.example.test:5081";
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync("/albums", null)).StatusCode);
        _client.DefaultRequestHeaders.Host = "paperoni.example.test.invalid:5081";
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/")).StatusCode);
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

    [Theory]
    [InlineData("br", "br")]
    [InlineData("gzip, br;q=0", "gzip")]
    public async Task ServesVersionedReactAssets(string accepted, string encoding)
    {
        using var root = await _client.GetAsync("/");
        Assert.True(root.Headers.CacheControl?.NoStore);
        var html = await root.Content.ReadAsStringAsync();
        Assert.Contains("id=\"root\"", html);
        var assets = System.Text.RegularExpressions.Regex.Matches(html, @"/assets/[^""]+");
        Assert.Contains("/assets/index-", html);
        Assert.Contains(".css", html);
        Assert.Contains(".js", html);
        foreach (System.Text.RegularExpressions.Match asset in assets)
        {
            using var response = await _client.GetAsync(asset.Value);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
            Assert.Contains("Accept-Encoding", response.Headers.Vary);
            Assert.Equal(asset.Value.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : "text/css",
                response.Content.Headers.ContentType?.MediaType);
            var plain = await response.Content.ReadAsByteArrayAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.Value);
            request.Headers.AcceptEncoding.ParseAdd(accepted);
            using var compressed = await _client.SendAsync(request);
            Assert.Contains(encoding, compressed.Content.Headers.ContentEncoding);
            var body = await compressed.Content.ReadAsStreamAsync();
            await using Stream stream = encoding == "br"
                ? new BrotliStream(body, CompressionMode.Decompress)
                : new GZipStream(body, CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            await stream.CopyToAsync(decoded);
            Assert.Equal(plain, decoded.ToArray());
        }
        using var missing = await _client.GetAsync("/assets/missing-12345678.js");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DeleteAlbumRemovesWorkingDirectoryAndPublishedFiles()
    {
        Directory.CreateDirectory(Output);
        var directory = _services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(77, new MetaData { MessageId = 77, ChatId = 1, AlbumMessageIds = [77] });
        await directory.WriteData(77, new PublishedAlbum("Invoice", "# Invoice"));
        var working = directory.RequireWorkingDirectory(77);
        var mdPath = Path.Combine(Output, "Invoice.md");
        var pdfPath = Path.Combine(Output, "Invoice.pdf");
        await File.WriteAllTextAsync(Path.Combine(working, "Invoice.pdf"), "PDF");
        await File.WriteAllTextAsync(mdPath, "# Invoice");
        await File.WriteAllTextAsync(pdfPath, "PDF");

        using var noHeader = new HttpClient { BaseAddress = _client.BaseAddress };
        Assert.Equal(HttpStatusCode.Forbidden, (await noHeader.DeleteAsync("/albums/77")).StatusCode);

        using var deleted = await _client.DeleteAsync("/albums/77");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False(Directory.Exists(working));
        Assert.False(File.Exists(mdPath));
        Assert.False(File.Exists(pdfPath));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/albums/77")).StatusCode);
    }

    [Fact]
    public async Task DeleteAlbumReturnsForbiddenWhenWriteRightsAreMissing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(Output);
        var directory = _services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(88, new MetaData { MessageId = 88, ChatId = 1, AlbumMessageIds = [88] });
        await directory.WriteData(88, new PublishedAlbum("Protected", "# Protected"));
        var working = directory.RequireWorkingDirectory(88);
        var mdPath = Path.Combine(Output, "Protected.md");
        await File.WriteAllTextAsync(mdPath, "# Protected");

        File.SetUnixFileMode(Output, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            using var response = await _client.DeleteAsync("/albums/88");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("permission_denied", payload.GetProperty("code").GetString());
            Assert.True(Directory.Exists(working));
            Assert.True(File.Exists(mdPath));
        }
        finally
        {
            File.SetUnixFileMode(Output, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task UploadWithKeepOriginalPersistsFlagAndPreservesColor()
    {
        using var form = new MultipartFormDataContent();
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new StringContent("true"), "keepOriginal");

        using var response = await _client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var directory = _services.GetRequiredService<WorkingDirectory>();
        var metadata = await directory.GetData<MetaData>(id);
        Assert.NotNull(metadata);
        Assert.True(metadata.KeepOriginal);

        var albums = await _client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.True(albums.Single(a => a.GetProperty("id").GetInt32() == id).GetProperty("keepOriginal").GetBoolean());
    }

    [Fact]
    public async Task DraftSessionStagesPreviewsRotatesTogglesKeepOriginalAndSubmitsWithoutReupload()
    {
        using var createdResponse = await _client.PostAsync("/drafts", null);
        Assert.Equal(HttpStatusCode.OK, createdResponse.StatusCode);
        var draftId = (await createdResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("draftId").GetString()!;

        using var form = new MultipartFormDataContent();
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        form.Add(new ByteArrayContent(image), "files", "one.png");
        using var stagedResponse = await _client.PostAsync($"/drafts/{draftId}/pages", form);
        Assert.Equal(HttpStatusCode.OK, stagedResponse.StatusCode);
        var staged = await stagedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var page = Assert.Single(staged.GetProperty("pages").EnumerateArray());
        var pageId = page.GetProperty("id").GetString()!;
        var previewUrl = page.GetProperty("previewUrl").GetString()!;
        var sourceUrl = page.GetProperty("sourceUrl").GetString()!;

        using var preview = await _client.GetAsync(previewUrl);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("image/jpeg", preview.Content.Headers.ContentType?.MediaType);
        Assert.True((await preview.Content.ReadAsByteArrayAsync()).Length > 500);

        using var source = await _client.GetAsync(sourceUrl);
        Assert.Equal(HttpStatusCode.OK, source.StatusCode);

        using var rotatedResponse = await _client.PatchAsJsonAsync($"/drafts/{draftId}/pages/{pageId}", new { rotateBy = 90 });
        Assert.Equal(HttpStatusCode.OK, rotatedResponse.StatusCode);
        var rotated = await rotatedResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(90, rotated.GetProperty("rotation").GetInt32());

        using var toggledResponse = await _client.PatchAsJsonAsync($"/drafts/{draftId}", new { keepOriginal = true });
        Assert.Equal(HttpStatusCode.OK, toggledResponse.StatusCode);
        var toggled = await toggledResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(toggled.GetProperty("keepOriginal").GetBoolean());

        using var submitResponse = await _client.PostAsJsonAsync($"/drafts/{draftId}/submit", new { caption = "Draft note" });
        Assert.Equal(HttpStatusCode.Accepted, submitResponse.StatusCode);
        var albumId = (await submitResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.True(albumId < 0);

        var directory = _services.GetRequiredService<WorkingDirectory>();
        var metadata = await directory.GetData<MetaData>(albumId);
        Assert.NotNull(metadata);
        Assert.True(metadata.KeepOriginal);
        Assert.Equal("Draft note", metadata.Caption.Single());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(previewUrl)).StatusCode);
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
