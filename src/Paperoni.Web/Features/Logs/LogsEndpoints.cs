using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Diagnostics;

namespace Paperoni.Web.Features.Logs;

internal sealed class LogsEndpoints(
    WorkingDirectory directory,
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

        var albumDir = Path.Combine(directory.BasePath, id.ToString());
        var rawLog = logRetriever.GetLogContent(id);
        var logText = string.IsNullOrEmpty(rawLog)
            ? string.Empty
            : rawLog.Replace(" — ", " · ", StringComparison.Ordinal);

        var cropDecisions = new List<JsonElement>();
        if (Directory.Exists(albumDir))
        {
            foreach (var file in Directory.EnumerateFiles(albumDir, "*.cropDecision.json")
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var text = await File.ReadAllTextAsync(file, ct);
                    using var doc = JsonDocument.Parse(text);
                    cropDecisions.Add(doc.RootElement.Clone());
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                }
            }
        }

        return Results.Ok(new
        {
            albumId = album.Id,
            name = album.Name,
            status = album.Status,
            report = album.Report,
            logText,
            cropDecisions
        });
    }
}
