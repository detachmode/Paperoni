using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Paperoni.Web.Infrastructure;

internal static class EmbeddedAssets
{
    public static void MapEmbeddedAssets(this WebApplication app)
    {
        app.MapGet("/", () => Asset("Web.index.html", "text/html"));
        app.MapGet("/flash-test.html", () => Asset("Web.flash-test.html", "text/html"));
        app.MapGet("/flash-test.css", () => Asset("Web.flash-test.css", "text/css"));
        app.MapGet("/flash-test.js", () => Asset("Web.flash-test.js", "text/javascript"));
        app.MapGet("/theme.js", () => Asset("Web.theme.js", "text/javascript"));
        app.MapGet("/assets/{file}", Bundle);
        app.MapGet("/pdf.min.mjs", () => Asset("Web.pdf.min.mjs", "text/javascript"));
        app.MapGet("/pdf.worker.min.mjs", () => Asset("Web.pdf.worker.min.mjs", "text/javascript"));
        app.MapGet("/manifest.webmanifest", () => Asset("Web.manifest.webmanifest", "application/manifest+json"));
        app.MapGet("/icon.svg", () => Asset("icon.svg", "image/svg+xml"));
    }

    private static IResult Bundle(string file, HttpContext context)
    {
        var type = Path.GetExtension(file) switch
        {
            ".js" => "text/javascript",
            ".css" => "text/css",
            _ => null
        };
        if (type is null)
        {
            return Results.NotFound();
        }

        var encoding = context.Request.GetTypedHeaders().AcceptEncoding?
            .Where(e => e.Quality != 0)
            .OrderByDescending(e => e.Quality ?? 1)
            .Select(e => e.Value.ToString().ToLowerInvariant())
            .FirstOrDefault(e => e is "br" or "gzip");
        var extension = encoding switch { "br" => ".br", "gzip" => ".gz", _ => "" };
        var name = "Paperoni.Assets." + file + extension;
        var stream = typeof(AlbumWebServer).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return Results.NotFound();
        }

        var headers = context.Response.Headers;
        headers.CacheControl = "public, max-age=31536000, immutable";
        headers.Vary = "Accept-Encoding";
        if (encoding is not null)
        {
            headers.ContentEncoding = encoding;
        }
        return Results.Stream(stream, type);
    }

    private static IResult Asset(string name, string contentType) =>
        Results.Stream(typeof(AlbumWebServer).Assembly.GetManifestResourceStream("Paperoni." + name)!, contentType);
}
