using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Contract;

namespace Paperoni.Web.Infrastructure;

internal static class EmbeddedAssets
{
    public static void MapEmbeddedAssets(this WebApplication app)
    {
        app.MapGet("/", () => Asset("Web.index.html", MediaTypes.Html));
        app.MapGet("/theme.js", () => Asset("Web.theme.js", MediaTypes.JavaScript));
        app.MapGet("/assets/{file}", Bundle);
        app.MapGet("/pdf.min.mjs", (HttpContext ctx) => CachedAsset("Web.pdf.min.mjs", MediaTypes.JavaScript, ctx));
        app.MapGet("/pdf.worker.min.mjs",
            (HttpContext ctx) => CachedAsset("Web.pdf.worker.min.mjs", MediaTypes.JavaScript, ctx));
        app.MapGet("/manifest.webmanifest", () => Asset("Web.manifest.webmanifest", MediaTypes.WebManifest));
        app.MapGet("/icon.svg", () => Asset("icon.svg", MediaTypes.Svg));
        app.MapGet("/icon-192.png", () => Asset("Web.icon-192.png", MediaTypes.Png));
        app.MapGet("/icon-512.png", () => Asset("Web.icon-512.png", MediaTypes.Png));
        app.MapGet("/icon-maskable-512.png", () => Asset("Web.icon-maskable-512.png", MediaTypes.Png));
        app.MapGet("/apple-touch-icon.png", () => Asset("Web.apple-touch-icon.png", MediaTypes.Png));
    }

    private static IResult Bundle(string file, HttpContext context)
    {
        var type = Path.GetExtension(file) switch
        {
            FileExtensions.JavaScript => MediaTypes.JavaScript,
            FileExtensions.Css => MediaTypes.Css,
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
            .FirstOrDefault(e => e is ContentEncodings.Brotli or ContentEncodings.Gzip);
        var extension = encoding switch
        {
            ContentEncodings.Brotli => FileExtensions.Brotli,
            ContentEncodings.Gzip => FileExtensions.Gzip,
            _ => ""
        };
        var assembly = typeof(AlbumWebServer).Assembly;
        var baseName = AssetPaths.AssetsPrefix + file;
        var stream = encoding is not null ? assembly.GetManifestResourceStream(baseName + extension) : null;
        if (stream is null)
        {
            encoding = null;
            stream = assembly.GetManifestResourceStream(baseName);
        }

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

    private static IResult CachedAsset(string name, string contentType, HttpContext context)
    {
        var stream = typeof(AlbumWebServer).Assembly.GetManifestResourceStream(AssetPaths.ResourcePrefix + name);
        if (stream is null)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=604800";
        return Results.Stream(stream, contentType);
    }

    private static IResult Asset(string name, string contentType)
    {
        var stream = typeof(AlbumWebServer).Assembly.GetManifestResourceStream(AssetPaths.ResourcePrefix + name);
        return stream is null ? Results.NotFound() : Results.Stream(stream, contentType);
    }
}
