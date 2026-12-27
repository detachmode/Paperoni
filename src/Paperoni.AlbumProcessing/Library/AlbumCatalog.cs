using System.Text.Json;
using Paperoni.Ai.Chat;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;

namespace Paperoni.AlbumProcessing.Library;

public sealed class AlbumCatalog(
    WorkingDirectory directory,
    AlbumStore store,
    PublishedLibrary library,
    AlbumProcessingSettings settings,
    ILogger<AlbumCatalog> logger)
{
    public async Task<List<AlbumSummary>> ListAsync(CancellationToken ct)
    {
        var albums = new List<AlbumSummary>();
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in EnumerateAlbumIds())
        {
            try
            {
                var album = await store.ReadAsync(id, ct);
                if (album is null)
                {
                    continue;
                }

                albums.Add(album);
                if (album.Name is not null && album.Version is not null)
                {
                    retained.Add(album.Name.Normalize());
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                logger.LogDebug(ex, "Unable to read album {Id}", id);
            }
        }

        foreach (var doc in library.Scan())
        {
            if (IsRetained(doc, retained))
            {
                continue;
            }

            albums.Add(new AlbumSummary(doc.Id, doc.Date, doc.Name, "", library.ReadPageCount(doc.Pdf),
                AlbumStatus.Ready, false,
                doc.Version, false, doc.Pdf?.Length, 0, null, true,
                doc.Pdf is not null, doc.Markdown is not null));
        }

        return albums
            .OrderByDescending(a => a.Date)
            .ThenBy(a => a.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<List<object>> SearchAsync(string? query, CancellationToken ct)
    {
        var terms = (query ?? "").Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return [];
        }

        var matches = new List<object>();
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in EnumerateAlbumIds())
        {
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
                if (markdown is null && album.Name is not null && store.MarkdownPath(album.Name) is { } mdPath)
                {
                    markdown = library.ReadMarkdown(new FileInfo(mdPath));
                }

                var combined = string.Join('\n', album.Name ?? "", album.UserInstruction, markdown ?? "");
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

        foreach (var doc in library.Scan())
        {
            if (IsRetained(doc, retained))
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

        return matches;
    }

    public async Task<List<ChatDocument>> LoadChatDocumentsAsync(CancellationToken ct)
    {
        var albumIds = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var docs = new Dictionary<string, (DateTime Updated, string Content)>(StringComparer.OrdinalIgnoreCase);
        var mdDir = settings.EffectiveMarkdownOutputPath;
        if (!string.IsNullOrWhiteSpace(mdDir) && Directory.Exists(mdDir))
        {
            foreach (var file in Directory.EnumerateFiles(mdDir, "*.md"))
            {
                var info = new FileInfo(file);
                var name = Path.GetFileNameWithoutExtension(file);
                var content = library.ReadMarkdown(info);
                if (!string.IsNullOrWhiteSpace(content))
                {
                    docs[name] = (info.LastWriteTimeUtc, content);
                }
            }
        }

        foreach (var id in EnumerateAlbumIds())
        {
            try
            {
                var published = await directory.GetData<PublishedAlbum>(id, ct);
                if (published is null || !FileHelpers.IsSafeFileName(published.Filename))
                {
                    continue;
                }

                albumIds[published.Filename] = id;

                if (!string.IsNullOrWhiteSpace(published.Markdown) && !docs.ContainsKey(published.Filename))
                {
                    var meta = await directory.GetData<MetaData>(id, ct);
                    docs[published.Filename] = (meta?.Date ?? DateTime.MinValue, published.Markdown);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                logger.LogDebug(ex, "Skipping published album {Id} for chat context", id);
            }
        }

        return docs
            .OrderByDescending(pair => pair.Value.Updated)
            .Select((pair, index) => new ChatDocument(
                index + 1,
                pair.Key,
                albumIds.GetValueOrDefault(pair.Key),
                pair.Value.Content))
            .ToList();
    }

    public LibraryDocument? FindLibraryDocument(string key)
    {
        return library.Scan().FirstOrDefault(d => d.Id == AlbumFiles.LibraryDocumentIdPrefix + key);
    }

    private IEnumerable<int> EnumerateAlbumIds()
    {
        if (!Directory.Exists(directory.BasePath))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateDirectories(directory.BasePath))
        {
            if (int.TryParse(Path.GetFileName(path), out var id))
            {
                yield return id;
            }
        }
    }

    private static bool IsRetained(LibraryDocument doc, HashSet<string> retained)
    {
        return retained.Contains(doc.Name.Normalize()) ||
               (doc.Pdf is not null && retained.Contains(Path.GetFileNameWithoutExtension(doc.Pdf.Name).Normalize()));
    }

    private static bool MatchesAll(string text, string[] terms)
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
}
