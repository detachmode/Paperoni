using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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
    IConfiguration configuration,
    AlbumsEndpoints albums,
    PreviewEndpoints preview,
    UploadEndpoints upload,
    LogsEndpoints logs,
    ConfigurationEndpoints configEndpoints,
    ChatEndpoints chat) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var address = configuration["Web:Address"] is { } configured
            ? IPAddress.Parse(configured)
            : configuration.GetValue("Web:Container", false) ? IPAddress.Any : IPAddress.Loopback;
        await using var app = Build(configuration.GetValue("Web:Port", 5080), address);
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
            server.Limits.MaxRequestBodySize = 30_000_000;
        });
        var app = builder.Build();
        app.UseRequestSecurity(address, configuration);
        app.MapEmbeddedAssets();
        ScannerEndpoints.Map(app);
        albums.Map(app);
        preview.Map(app);
        upload.Map(app);
        logs.Map(app);
        configEndpoints.Map(app);
        chat.Map(app);
        return app;
    }
}
