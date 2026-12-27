using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai.UsageMetric;
using Paperoni.Contract;
using Paperoni.Web.Features.Albums;
using Paperoni.Web.Features.Chat;
using Paperoni.Web.Features.Configuration;
using Paperoni.Web.Features.Logs;
using Paperoni.Web.Features.Preview;
using Paperoni.Web.Features.Scanner;
using Paperoni.Web.Features.Upload;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web;

internal sealed class AlbumWebServer(
    WebSettings settings,
    WorkingDirectory workingDirectory,
    ScannerEndpoints scanner,
    AlbumsEndpoints albums,
    PreviewEndpoints preview,
    UploadEndpoints upload,
    LogsEndpoints logs,
    ConfigurationEndpoints configEndpoints,
    ChatEndpoints chat) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var address = !string.IsNullOrWhiteSpace(settings.Address)
            ? IPAddress.Parse(settings.Address)
            : settings.Container
                ? IPAddress.Any
                : IPAddress.Loopback;
        await using var app = Build(settings.Port, address);
        await app.RunAsync(stoppingToken);
    }

    internal WebApplication Build(int port, IPAddress? address = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(address ?? IPAddress.Loopback, port);
            server.Limits.MaxRequestBodySize = UploadLimits.MaxImageBytes;
        });
        var app = builder.Build();
        app.UseRequestSecurity(address, settings);
        app.MapEmbeddedAssets();
        scanner.Map(app);
        albums.Map(app);
        preview.Map(app);
        upload.Map(app);
        logs.Map(app);
        configEndpoints.Map(app);
        chat.Map(app);
        app.MapGet("/metrics", () => Results.Text(
            LlmUsageLedger.FormatPrometheus(workingDirectory.BasePath),
            "text/plain; version=0.0.4; charset=utf-8"));
        return app;
    }
}
