using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Paperoni.Ai;
using Paperoni.AlbumProcessing;
using Paperoni.AlbumProcessing.Processing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;
using Paperoni.Pdf;
using Paperoni.Shared;
using Paperoni.Telegram;
using Paperoni.Web;
using Serilog;

namespace Paperoni.IntegrationTests.Infrastructure;

public sealed class WebFixture
{
    private WebApplication _app = null!;
    private AlbumProcessor? _processor;
    internal DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("paperoni-web-");
    internal FakeChatClient Ai { get; } = new();
    internal MutableTimeProvider Clock { get; } = new();
    internal HttpClient Client { get; } = new();
    internal ServiceProvider Services { get; private set; } = null!;
    internal string Output => Path.Combine(Root.FullName, "published");

    internal int AlbumId { get; set; }
    internal string AlbumUrl => $"/albums/{AlbumId}";

    internal static Task<byte[]> ImageAsync(string file = "example-doc.png")
    {
        return File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", file));
    }

    internal async Task UploadAsync(MultipartFormDataContent form)
    {
        using var response = await Client.PostAsync("/albums", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        AlbumId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Assert.True(AlbumId > 0);
    }

    internal async Task InitializeAsync()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PaperoniWorkingDirectory"] = Root.FullName,
            ["AlbumProcessing:MarkdownOutputPath"] = Output,
            ["AlbumProcessing:PdfOutputPath"] = Output,
            ["AlbumProcessing:WorkingDirectoryRetentionDays"] = "7",
            ["AlbumProcessing:ScriptFilePath"] = Path.Combine(AppContext.BaseDirectory, "TestPipeline.csx"),
            ["Ai:Endpoint"] = "http://localhost",
            ["Ai:Model"] = "fake",
            ["Ai:MaxPages"] = "2",
            ["Web:AllowedHosts"] = "192.168.0.50; paperoni.example.test",
            ["Cropping:Mode"] = "OpenCvOnly"
        }).Build();

        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.Sink(new AlbumLogSink(new WorkingDirectory { PaperoniWorkingDirectory = Root.FullName }))
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddSerilog(serilogLogger, true));
        services.AddSingleton<IConfiguration>(config);
        services.AddDiagnostics(config);
        services.AddPaperoniWorkingDirectory(config);
        services.AddAiService(config);
        services.AddSingleton<IChatClient>(Ai);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<IAlbumNotifications, NoOpTelegramReplier>();
        services.AddImageProcessing(config);
        services.AddPdf();
        services.AddAlbumProcessor(config);
        services.AddPaperoniWeb(config);
        Services = services.BuildServiceProvider();
        _app = Services.GetRequiredService<AlbumWebServer>().Build(0);
        await _app.StartAsync();
        Client.BaseAddress = new Uri(_app.Urls.Single());
        Client.DefaultRequestHeaders.Add("X-Paperoni", "1");
    }

    internal async Task StopAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (_processor is not null)
        {
            await _processor.StopAsync(default);
        }

        await Services.DisposeAsync();
        Root.Delete(true);
    }

    internal async Task StartProcessorAsync()
    {
        // The test already owns the listener started on port zero. Only start the queue consumer.
        _processor = Services.GetServices<IHostedService>().OfType<AlbumProcessor>().Single();
        await _processor.StartAsync(default);
    }

    internal Task RunCleanupAsync()
    {
        return Services.GetServices<IHostedService>().OfType<WorkingDirectoryCleanup>().Single().RunCleanup();
    }

    internal async Task WaitForStatusAsync(int id, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var albums = await Client.GetFromJsonAsync<JsonElement[]>("/albums", timeout.Token);
            if (albums?.Any(album => album.GetProperty("id").ToString() == id.ToString() &&
                                     album.GetProperty("status").GetString() == expected) == true)
            {
                return;
            }

            await Task.Delay(50, timeout.Token);
        }
    }
}
