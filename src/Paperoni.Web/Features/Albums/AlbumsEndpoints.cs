using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Albums;

internal sealed class AlbumsEndpoints(
    AlbumCatalog catalog,
    AlbumWriter writer,
    ILogger<AlbumsEndpoints> logger)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums", async (CancellationToken ct) => Results.Ok(await catalog.ListAsync(ct)));
        app.MapGet("/albums/search",
            async (string? q, CancellationToken ct) => Results.Ok(await catalog.SearchAsync(q, ct)));
        app.MapDelete("/albums/{id:int}", DeleteAsync);
    }

    private async Task<IResult> DeleteAsync(int id, CancellationToken ct)
    {
        try
        {
            return await writer.DeleteAsync(id, ct) switch
            {
                DeleteAlbumResult.Busy => Results.Conflict(new
                {
                    code = ApiErrorCodes.Busy,
                    error = "Album is currently processing."
                }),
                DeleteAlbumResult.NotFound => Results.NotFound(),
                _ => Results.NoContent()
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogWarning(ex, "Permission denied while deleting album {Id}", id);
            return Results.Json(
                new { code = ApiErrorCodes.PermissionDenied, error = ex.Message },
                statusCode: StatusCodes.Status403Forbidden);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "I/O error while deleting album {Id}", id);
            return Results.Json(
                new { code = ApiErrorCodes.IoError, error = ex.Message },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
