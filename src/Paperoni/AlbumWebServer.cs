using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni;

internal sealed class AlbumWebServer(
    WorkingDirectory directory,
    AlbumQueue queue,
    AlbumProcessingSettings settings,
    IConfiguration configuration,
    ILogger<AlbumWebServer> logger) : BackgroundService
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
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' blob:; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            var localHost = request.Host.Host is "localhost" or "127.0.0.1";
            var configuredHost = address is not null && !address.Equals(IPAddress.Any) &&
                                 request.Host.Host == address.ToString();
            if ((!localHost && !configuredHost) ||
                (HttpMethods.IsPost(request.Method) && request.Headers["X-Paperoni"] != "1"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        });

        app.MapGet("/", () => Asset("Web.index.html", "text/html"));
        app.MapGet("/app.css", () => Asset("Web.app.css", "text/css"));
        app.MapGet("/app.js", () => Asset("Web.app.js", "text/javascript"));
        app.MapGet("/upload.js", () => Asset("Web.upload.js", "text/javascript"));
        app.MapGet("/corners.js", () => Asset("Web.corners.js", "text/javascript"));
        app.MapGet("/icon.svg", () => Asset("icon.svg", "image/svg+xml"));
        app.MapGet("/albums", ListAsync);
        app.MapGet("/albums/{id:int}/{format}", PreviewAsync);
        app.MapGet("/albums/{id:int}/pages/{page:int:min(1)}", PageAsync);
        app.MapPost("/albums", UploadAsync);
        app.MapPost("/corners", DetectAsync);
        app.MapPost("/albums/{id:int}/redo", RedoAsync);
        return app;
    }

    private static IResult Asset(string name, string contentType) =>
        Results.Stream(typeof(AlbumWebServer).Assembly.GetManifestResourceStream("Paperoni." + name)!, contentType);

    private async Task<IResult> ListAsync(CancellationToken ct)
    {
        var albums = new List<AlbumSummary>();
        if (Directory.Exists(directory.BasePath))
        {
            foreach (var path in Directory.EnumerateDirectories(directory.BasePath))
            {
                if (!int.TryParse(Path.GetFileName(path), out var id))
                {
                    continue;
                }

                try
                {
                    var album = await ReadAsync(id, ct);
                    if (album is not null)
                    {
                        albums.Add(album);
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    logger.LogDebug(ex, "Unable to read album {Id}", id);
                }
            }
        }

        return Results.Ok(albums.OrderByDescending(a => a.Date));
    }

    private async Task<AlbumSummary?> ReadAsync(int id, CancellationToken ct)
    {
        var metadata = await directory.GetData<MetaData>(id, ct);
        if (metadata is null)
        {
            return null;
        }

        var path = Path.Combine(directory.BasePath, id.ToString());
        var published = await directory.GetData<PublishedAlbum>(id, ct);
        var name = published?.Filename ?? (await directory.GetData<PipelineResult>(id, ct))?.Filename;
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name)
        {
            name = null;
        }

        var pdf = new FileInfo(Path.Combine(path, name + ".pdf"));
        var ready = name is not null && pdf.Exists && (published is not null || File.Exists(MarkdownPath(name)));
        var status = queue.Status(id) ?? (File.Exists(Path.Combine(path, "failed")) ? "Failed" :
            ready ? "Ready" : "Incomplete");
        var hasPreview = File.Exists(Path.Combine(path, "preview", "1.jpg"));
        var caption = string.Join("\n", metadata.Caption.Where(line => !string.IsNullOrWhiteSpace(line)));
        return new AlbumSummary(id, metadata.Date, name, caption, metadata.AlbumMessageIds.Count, status, hasPreview,
            ready ? pdf.LastWriteTimeUtc.Ticks.ToString() : null, Directory.EnumerateFiles(path).Any(FileHelpers.IsImageFile));
    }

    private string MarkdownPath(string name) =>
        Path.Combine((settings.TestMode ? settings.TestModeOutputPath : settings.MarkdownOutputPath)!, name + ".md");

    private async Task<IResult> PageAsync(int id, int page, CancellationToken ct)
    {
        var album = await ReadAsync(id, ct);
        var path = Path.Combine(directory.BasePath, id.ToString(), "preview", $"{page}.jpg");
        return album?.Version is not null && page <= album.Pages && File.Exists(path)
            ? Results.File(Path.GetFullPath(path), "image/jpeg")
            : Results.NotFound();
    }

    private async Task<IResult> PreviewAsync(int id, string format, bool? download, CancellationToken ct)
    {
        var album = await ReadAsync(id, ct);
        if (album?.Version is null || album.Name is null)
        {
            return Results.NotFound();
        }

        var name = album.Name;
        if (format == "pdf")
        {
            return Results.File(Path.GetFullPath(Path.Combine(directory.BasePath, id.ToString(), name + ".pdf")),
                "application/pdf", download == true ? name + ".pdf" : null, enableRangeProcessing: true);
        }

        if (format != "md")
        {
            return Results.NotFound();
        }

        var markdown = (await directory.GetData<PublishedAlbum>(id, ct))?.Markdown ??
                       await File.ReadAllTextAsync(MarkdownPath(name), ct);
        return download == true
            ? Results.File(System.Text.Encoding.UTF8.GetBytes(markdown), "text/markdown", name + ".md")
            : Results.Ok(new { html = MarkdownPreview.Render(markdown) });
    }

    private async Task<IResult> RedoAsync(int id, bool skipCrop, CancellationToken ct)
    {
        var album = await ReadAsync(id, ct);
        if (album is null)
        {
            return Results.NotFound();
        }

        if (!album.HasImages || queue.Enqueue(new WorkItem(id, true, SkipCrop: skipCrop)) < 0)
        {
            return Results.Conflict();
        }

        return Results.Accepted();
    }

    private static async Task<IResult> DetectAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength is null or < 8 or > 30_000_000)
        {
            return Results.BadRequest();
        }

        var bytes = new byte[request.ContentLength.Value];
        await request.Body.ReadExactlyAsync(bytes, ct);
        var corners = PageCorners.Detect(bytes);
        return Results.Ok(new { corners });
    }

    private async Task<IResult> UploadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType)
        {
            return Results.BadRequest();
        }

        var form = await request.ReadFormAsync(ct);
        if (form.Files.Count is < 1 or > 20 || form["caption"].ToString().Length > 2000)
        {
            return Results.BadRequest();
        }

        var id = Random.Shared.Next(int.MinValue, 0);
        var path = Path.Combine(directory.BasePath, id.ToString());
        var staging = Directory.CreateDirectory(Path.Combine(directory.BasePath, Guid.NewGuid().ToString("N")));
        try
        {
            var metadata = new MetaData
            {
                MessageId = id,
                Date = DateTime.UtcNow,
                Caption = [form["caption"].ToString()]
            };
            foreach (var file in form.Files)
            {
                var page = 1001 + metadata.AlbumMessageIds.Count;
                if (form[$"full{metadata.AlbumMessageIds.Count}"] == "true")
                {
                    await File.WriteAllTextAsync(Path.Combine(staging.FullName, $"{page}.full"), "", ct);
                }
                var corners = form[$"corners{metadata.AlbumMessageIds.Count}"].ToString();
                if (corners.Length > 0)
                {
                    if (!PageCorners.IsValid(corners))
                    {
                        return Results.BadRequest();
                    }

                    await File.WriteAllTextAsync(Path.Combine(staging.FullName, $"{page}.corners.json"), corners, ct);
                }
                await using var stream = file.OpenReadStream();
                var header = new byte[8];
                if (await stream.ReadAtLeastAsync(header, header.Length, false, ct) != header.Length)
                {
                    return Results.BadRequest();
                }

                var extension = header switch
                {
                    [137, 80, 78, 71, 13, 10, 26, 10] => ".png",
                    [255, 216, 255, ..] => ".jpg",
                    _ => null
                };
                if (extension is null)
                {
                    return Results.BadRequest();
                }

                stream.Position = 0;
                await using var output = File.Create(Path.Combine(staging.FullName, page + extension));
                await stream.CopyToAsync(output, ct);
                metadata.AlbumMessageIds.Add(page);
            }

            await File.WriteAllTextAsync(Path.Combine(staging.FullName, "MetaData.json"),
                JsonSerializer.Serialize(metadata), ct);
            Directory.Move(staging.FullName, path);
            queue.Enqueue(new WorkItem(id, false, SkipCrop: form["skipCrop"] == "on"));
            return Results.Accepted(value: new { id });
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(true);
            }
        }
    }

    private sealed record AlbumSummary(int Id, DateTime Date, string? Name, string Caption, int Pages, string Status, bool HasPreview,
        string? Version, bool HasImages);
}
