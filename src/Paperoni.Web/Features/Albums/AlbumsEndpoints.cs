using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;

namespace Paperoni.Web.Features.Albums;

internal sealed class AlbumsEndpoints(
    WorkingDirectory directory,
    AlbumStore store,
    PublishedLibrary library,
    ILogger<AlbumsEndpoints> logger)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums", ListAsync);
        app.MapGet("/albums/search", SearchAsync);
        app.MapDelete("/albums/{id:int}", DeleteAsync);
    }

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
                    var album = await store.ReadAsync(id, ct);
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

        var retained = albums.Where(a => a.Name is not null && a.Version is not null)
            .Select(a => a.Name!.Normalize()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in library.Scan())
        {
            if (retained.Contains(doc.Name.Normalize()) ||
                (doc.Pdf is not null && retained.Contains(Path.GetFileNameWithoutExtension(doc.Pdf.Name).Normalize())))
            {
                continue;
            }

            albums.Add(new AlbumSummary(doc.Id, doc.Date, doc.Name, "", library.ReadPageCount(doc.Pdf), "Ready", false,
                doc.Version, false, doc.Pdf?.Length, 0, null, Archived: true,
                HasPdf: doc.Pdf is not null, HasMarkdown: doc.Markdown is not null));
        }

        return Results.Ok(albums.OrderByDescending(a => a.Date).ThenBy(a => a.Name, StringComparer.Ordinal));
    }

    private async Task<IResult> SearchAsync(string? q, CancellationToken ct)
    {
        var terms = (q ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return Results.Ok(Array.Empty<object>());
        }

        static bool MatchesAll(string text, string[] terms)
        {
            foreach (var term in terms)
            {
                if (!text.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        var matches = new List<object>();
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                    var album = await store.ReadAsync(id, ct);
                    if (album is null)
                    {
                        continue;
                    }

                    if (album.Name is not null && album.Version is not null)
                    {
                        retained.Add(album.Name.Normalize());
                    }

                    var published = await directory.GetData<PublishedAlbum>(id, ct);
                    var markdown = published?.Markdown;
                    if (markdown is null && album.Name is not null)
                    {
                        var mdFile = new FileInfo(store.MarkdownPath(album.Name));
                        markdown = library.ReadMarkdown(mdFile);
                    }

                    var combined = string.Join('\n', album.Name ?? "", album.Caption, markdown ?? "");
                    if (MatchesAll(combined, terms))
                    {
                        matches.Add(id);
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    logger.LogDebug(ex, "Unable to search album {Id}", id);
                }
            }
        }

        foreach (var doc in library.Scan())
        {
            if (retained.Contains(doc.Name.Normalize()) ||
                (doc.Pdf is not null && retained.Contains(Path.GetFileNameWithoutExtension(doc.Pdf.Name).Normalize())))
            {
                continue;
            }

            var markdown = library.ReadMarkdown(doc.Markdown);
            var combined = string.Concat(doc.Name, "\n", markdown);
            if (MatchesAll(combined, terms))
            {
                matches.Add(doc.Id);
            }
        }

        return Results.Ok(matches);
    }

    private async Task<IResult> DeleteAsync(int id, CancellationToken ct)
    {
        try
        {
            return await store.DeleteAsync(id, ct) switch
            {
                DeleteAlbumResult.Busy => Results.Conflict(new { code = "busy", error = "Album is currently processing." }),
                DeleteAlbumResult.NotFound => Results.NotFound(),
                _ => Results.NoContent()
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogWarning(ex, "Permission denied while deleting album {Id}", id);
            return Results.Json(
                new { code = "permission_denied", error = ex.Message },
                statusCode: StatusCodes.Status403Forbidden);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "I/O error while deleting album {Id}", id);
            return Results.Json(
                new { code = "io_error", error = ex.Message },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
