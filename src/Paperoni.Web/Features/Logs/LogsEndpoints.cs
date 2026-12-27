using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Diagnostics;

namespace Paperoni.Web.Features.Logs;

internal sealed class LogsEndpoints(
    AlbumStore store,
    ILogRetriever logRetriever)
{
    public void Map(WebApplication app)
    {
        app.MapGet("/albums/{id:int}/logs", LogsAsync);
    }

    private async Task<IResult> LogsAsync(int id, CancellationToken ct)
    {
        var album = await store.ReadAsync(id, ct);
        if (album is null)
        {
            return Results.NotFound();
        }

        var rawLog = logRetriever.GetLogContent(id);
        var logText = string.IsNullOrEmpty(rawLog)
            ? string.Empty
            : rawLog.Replace(" — ", " · ", StringComparison.Ordinal);

        return Results.Ok(new
        {
            albumId = album.Id,
            name = album.Name,
            status = album.Status,
            report = album.Report,
            logText
        });
    }
}
