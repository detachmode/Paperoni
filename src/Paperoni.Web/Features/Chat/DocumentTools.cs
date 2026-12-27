using System.Text;
using System.Text.Json;
using Paperoni.AlbumProcessing;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.Web.Features.Chat;

internal sealed record ChatDocument(int Number, string Name, int? AlbumId, DateTime Updated, string Content);

internal sealed class DocumentTools(
    WorkingDirectory directory,
    AlbumProcessingSettings settings,
    PublishedLibrary library,
    ILogger<DocumentTools> logger)
{
    public async Task<List<ChatDocument>> LoadAsync(CancellationToken ct)
    {
        var albumIds = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var docs = new Dictionary<string, (DateTime Updated, string Content)>(StringComparer.OrdinalIgnoreCase);
        var mdDir = settings.TestMode ? settings.TestModeOutputPath : settings.MarkdownOutputPath;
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

        if (Directory.Exists(directory.BasePath))
        {
            foreach (var dir in Directory.EnumerateDirectories(directory.BasePath))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var id))
                {
                    continue;
                }

                try
                {
                    var published = await directory.GetData<PublishedAlbum>(id, ct);
                    if (published is null || string.IsNullOrWhiteSpace(published.Filename) ||
                        Path.GetFileName(published.Filename) != published.Filename)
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
        }

        return docs
            .OrderByDescending(pair => pair.Value.Updated)
            .Select((pair, index) => new ChatDocument(
                index + 1,
                pair.Key,
                albumIds.GetValueOrDefault(pair.Key),
                pair.Value.Updated,
                pair.Value.Content))
            .ToList();
    }

    public static string BuildDocumentCatalog(List<ChatDocument> documents)
    {
        const int maxListed = 250;
        var sb = new StringBuilder();
        sb.AppendLine("Available documents (call read_document with the number to read full contents):");
        foreach (var doc in documents.Take(maxListed))
        {
            sb.Append("[[D").Append(doc.Number).Append("]] ").AppendLine(doc.Name);
        }

        if (documents.Count > maxListed)
        {
            sb.Append("... and ").Append(documents.Count - maxListed)
                .AppendLine(" older documents (use search_documents to find them).");
        }

        return sb.ToString();
    }

    public static string SearchChatDocuments(List<ChatDocument> documents, string query)
    {
        var terms = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return "Please provide a search query.";
        }

        var scored = new List<(ChatDocument Doc, int MatchedTerms, int Score, string Snippet)>();
        foreach (var doc in documents)
        {
            var matched = 0;
            var score = 0;
            var firstHit = -1;
            foreach (var term in terms)
            {
                var inTitle = doc.Name.Contains(term, StringComparison.OrdinalIgnoreCase);
                var bodyIdx = doc.Content.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (inTitle || bodyIdx >= 0)
                {
                    matched++;
                    if (inTitle)
                    {
                        score += 3;
                    }
                    if (bodyIdx >= 0)
                    {
                        score += 1;
                        if (firstHit < 0 || bodyIdx < firstHit)
                        {
                            firstHit = bodyIdx;
                        }
                    }
                }
            }

            if (matched == 0)
            {
                continue;
            }

            var snippet = "";
            if (firstHit >= 0)
            {
                var start = Math.Max(0, firstHit - 60);
                var len = Math.Min(180, doc.Content.Length - start);
                snippet = doc.Content.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ').Trim();
            }

            scored.Add((doc, matched, score, snippet));
        }

        if (scored.Count == 0)
        {
            return "No documents matched that query.";
        }

        var allMatched = scored.Where(s => s.MatchedTerms == terms.Length).ToList();
        var top = (allMatched.Count > 0 ? allMatched : scored)
            .OrderByDescending(s => s.MatchedTerms)
            .ThenByDescending(s => s.Score)
            .Take(10);

        var sb = new StringBuilder();
        foreach (var item in top)
        {
            sb.Append("[[D").Append(item.Doc.Number).Append("]] ").AppendLine(item.Doc.Name);
            if (!string.IsNullOrEmpty(item.Snippet))
            {
                sb.Append("  ...").Append(item.Snippet).AppendLine("...");
            }
        }
        return sb.ToString();
    }
}
