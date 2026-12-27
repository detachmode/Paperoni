using System.Text.Json;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.AlbumProcessing.Storage;

public sealed record AlbumSummary(object Id, DateTime Date, string? Name, string Caption, int Pages, string Status, bool HasPreview,
    string? Version, bool HasImages, long? PdfSize, int PhotoCount, AlbumStatusReport? Report,
    bool Archived = false, bool HasPdf = true, bool HasMarkdown = true, bool KeepOriginal = false);

public enum DeleteAlbumResult { Deleted, Busy, NotFound }

public sealed class AlbumStore(WorkingDirectory directory, AlbumQueue queue, AlbumProcessingSettings settings)
{
    public async Task<AlbumSummary?> ReadAsync(int id, CancellationToken ct)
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
        var photos = ResolvePhotoFiles(path, metadata);
        var report = AlbumStatusStore.BuildForAlbum(path, status, metadata.Date, ready);
        return new AlbumSummary(id, metadata.Date, name, caption, metadata.AlbumMessageIds.Count, status, hasPreview,
            ready ? pdf.LastWriteTimeUtc.Ticks.ToString() : null, photos.Count > 0,
            ready ? pdf.Length : null, photos.Count, report, KeepOriginal: metadata.KeepOriginal);
    }

    public static List<string> ResolvePhotoFiles(string albumDir, MetaData metadata)
    {
        if (!Directory.Exists(albumDir))
        {
            return [];
        }

        var byStem = Directory.EnumerateFiles(albumDir)
            .Where(FileHelpers.IsImageFile)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (metadata.AlbumMessageIds.Count == 0)
        {
            return byStem;
        }

        var ordered = new List<string>(metadata.AlbumMessageIds.Count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var msgId in metadata.AlbumMessageIds)
        {
            var stem = msgId.ToString();
            var match = byStem.FirstOrDefault(f =>
                string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase));
            if (match is not null && used.Add(match))
            {
                ordered.Add(match);
            }
        }

        foreach (var leftover in byStem)
        {
            if (used.Add(leftover))
            {
                ordered.Add(leftover);
            }
        }

        return ordered;
    }

    public string MarkdownPath(string name) =>
        Path.Combine((settings.TestMode ? settings.TestModeOutputPath : settings.MarkdownOutputPath)!, name + ".md");

    private string? PdfPath(string name)
    {
        var dir = settings.TestMode ? settings.TestModeOutputPath : settings.PdfOutputPath;
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name + ".pdf");
    }

    public async Task<DeleteAlbumResult> DeleteAsync(int id, CancellationToken ct)
    {
        if (queue.Status(id) is not null)
        {
            return DeleteAlbumResult.Busy;
        }

        var albumDir = Path.Combine(directory.BasePath, id.ToString());
        if (!Directory.Exists(albumDir))
        {
            return DeleteAlbumResult.NotFound;
        }

        var published = await directory.GetData<PublishedAlbum>(id, ct);
        var name = published?.Filename ?? (await directory.GetData<PipelineResult>(id, ct))?.Filename;
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name)
        {
            name = null;
        }

        if (name is not null)
        {
            var mdDir = settings.TestMode ? settings.TestModeOutputPath : settings.MarkdownOutputPath;
            if (!string.IsNullOrWhiteSpace(mdDir))
            {
                var mdPath = Path.Combine(mdDir, name + ".md");
                if (File.Exists(mdPath))
                {
                    File.Delete(mdPath);
                }
            }

            if (PdfPath(name) is { } pdfPath && File.Exists(pdfPath))
            {
                File.Delete(pdfPath);
            }
        }

        directory.DeleteAlbumDirectory(id);
        return DeleteAlbumResult.Deleted;
    }

    public bool Retry(int id, bool skipCrop)
    {
        if (queue.Enqueue(new WorkItem(id, true, SkipCrop: skipCrop)) < 0)
        {
            return false;
        }

        AlbumStatusStore.Write(Path.Combine(directory.BasePath, id.ToString()), AlbumStatusStore.CreateQueued(isRetry: true));
        return true;
    }

    public async Task<bool> ReplaceAsync(int id, DirectoryInfo staging, MetaData metadata, bool skipCrop, CancellationToken ct)
    {
        var albumDir = Path.Combine(directory.BasePath, id.ToString());
        if (queue.Status(id) is not null)
        {
            return false;
        }

        // Clear old source photos, crop hints, and cached thumbnails/previews before moving updated draft in
        foreach (var oldFile in Directory.EnumerateFiles(albumDir))
        {
            var name = Path.GetFileName(oldFile);
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".full" ||
                name.EndsWith(".corners.json", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".cropDecision.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "failed", StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(oldFile);
            }
        }

        foreach (var cacheSubdir in new[] { "thumbs", "preview" })
        {
            var sub = Path.Combine(albumDir, cacheSubdir);
            if (Directory.Exists(sub))
            {
                Directory.Delete(sub, true);
            }
        }

        foreach (var stagedFile in Directory.EnumerateFiles(staging.FullName))
        {
            File.Move(stagedFile, Path.Combine(albumDir, Path.GetFileName(stagedFile)), overwrite: true);
        }

        await File.WriteAllTextAsync(Path.Combine(albumDir, "MetaData.json"),
            JsonSerializer.Serialize(metadata), ct);
        AlbumStatusStore.Write(albumDir, AlbumStatusStore.CreateQueued(isRetry: true));

        return queue.Enqueue(new WorkItem(id, true, SkipCrop: skipCrop)) >= 0;
    }

    public async Task PublishDraftAsync(DirectoryInfo staging, MetaData metadata, bool skipCrop, CancellationToken ct)
    {
        var id = metadata.MessageId;
        var path = Path.Combine(directory.BasePath, id.ToString());
        await File.WriteAllTextAsync(Path.Combine(staging.FullName, "MetaData.json"),
            JsonSerializer.Serialize(metadata), ct);
        AlbumStatusStore.Write(staging.FullName, AlbumStatusStore.CreateQueued(isRetry: false));
        Directory.Move(staging.FullName, path);
        queue.Enqueue(new WorkItem(id, false, SkipCrop: skipCrop));
    }
}
