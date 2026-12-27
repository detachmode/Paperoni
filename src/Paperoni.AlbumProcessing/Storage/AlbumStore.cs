using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.AlbumProcessing.Storage;

public sealed record AlbumSummary(
    object Id,
    DateTime Date,
    string? Name,
    string Caption,
    int Pages,
    AlbumStatus Status,
    bool HasPreview,
    string? Version,
    bool HasImages,
    long? PdfSize,
    int PhotoCount,
    AlbumStatusReport? Report,
    bool Archived = false,
    bool HasPdf = true,
    bool HasMarkdown = true,
    bool KeepOriginal = false,
    IReadOnlyList<PageOptions?>? PageOptions = null,
    bool IsTelegram = false);

public sealed class AlbumStore(WorkingDirectory directory, AlbumQueue queue, AlbumProcessingSettings settings)
{
    public async Task<AlbumSummary?> ReadAsync(int id, CancellationToken ct)
    {
        var metadata = await directory.GetData<MetaData>(id, ct);
        if (metadata is null)
        {
            return null;
        }

        var path = directory.GetAlbumDirectory(id);
        var published = await directory.GetData<PublishedAlbum>(id, ct);
        var rawName = published?.Filename ?? (await directory.GetData<PipelineResult>(id, ct))?.Filename;
        var name = FileHelpers.IsSafeFileName(rawName) ? rawName : null;

        var readyPdf = FindReadyPdf(path, name, published is not null);
        var isReady = readyPdf is not null;
        var hasFailedMarker = File.Exists(Path.Combine(path, AlbumFiles.FailedMarker));
        var status = ResolveStatus(queue.Status(id), hasFailedMarker, isReady);

        var hasPreview = File.Exists(Path.Combine(path, AlbumFiles.PreviewDirectory, "1" + FileExtensions.Jpg));
        var caption = string.Join("\n", metadata.Caption.Where(line => !string.IsNullOrWhiteSpace(line)));
        var photos = FileHelpers.AlbumPages(path, metadata);
        var report = AlbumStatusStore.ReadForStatus(path, status, isReady);
        IReadOnlyList<PageOptions?>? pageOptions = metadata.Pages.Count > 0
            ? photos
                .Select(photo => int.TryParse(Path.GetFileNameWithoutExtension(photo), out var pageId) &&
                                 metadata.Pages.TryGetValue(pageId, out var opts)
                    ? opts
                    : null)
                .ToArray()
            : null;

        return new AlbumSummary(
            id,
            metadata.Date,
            name,
            caption,
            metadata.AlbumMessageIds.Count,
            status,
            hasPreview,
            readyPdf?.LastWriteTimeUtc.Ticks.ToString(),
            photos.Count > 0,
            readyPdf?.Length,
            photos.Count,
            report,
            KeepOriginal: metadata.KeepOriginal,
            PageOptions: pageOptions,
            IsTelegram: metadata.ChatId != 0);
    }

    private FileInfo? FindReadyPdf(string albumPath, string? name, bool hasPublishedRecord)
    {
        if (name is null)
        {
            return null;
        }

        var pdf = new FileInfo(Path.Combine(albumPath, name + FileExtensions.Pdf));
        if (!pdf.Exists)
        {
            return null;
        }

        var hasMarkdown = MarkdownPath(name) is { } mdPath && File.Exists(mdPath);
        return hasPublishedRecord || hasMarkdown ? pdf : null;
    }

    private static AlbumStatus ResolveStatus(AlbumStatus? queuedStatus, bool hasFailedMarker, bool isReady)
    {
        return (queuedStatus, hasFailedMarker, isReady) switch
        {
            ({ } active, _, _) => active,
            (_, true, _) => AlbumStatus.Failed,
            (_, _, true) => AlbumStatus.Ready,
            _ => AlbumStatus.Incomplete
        };
    }

    internal string? MarkdownPath(string name)
    {
        var dir = settings.EffectiveMarkdownOutputPath;
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name + FileExtensions.Markdown);
    }

    internal string? PdfPath(string name)
    {
        var dir = settings.EffectivePdfOutputPath;
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name + FileExtensions.Pdf);
    }

    public async Task<(string Path, string ContentType)?> GetPhotoFileAsync(int id, int photo, bool thumbnail,
        CancellationToken ct)
    {
        var metadata = await directory.GetData<MetaData>(id, ct);
        if (metadata is null)
        {
            return null;
        }

        var albumDir = directory.GetAlbumDirectory(id);
        var files = FileHelpers.AlbumPages(albumDir, metadata);
        if (photo < 1 || photo > files.Count)
        {
            return null;
        }

        var source = files[photo - 1];
        if (thumbnail)
        {
            var thumbPath = Path.Combine(albumDir, AlbumFiles.ThumbsDirectory, $"{photo}_720{FileExtensions.Jpg}");
            var generated = PhotoThumbnails.EnsureThumbnail(source, thumbPath);
            if (generated is not null && File.Exists(generated))
            {
                return (Path.GetFullPath(generated), MediaTypes.Jpeg);
            }
        }

        return (Path.GetFullPath(source), FileHelpers.GetMediaType(source));
    }

    public string? GetPreviewPagePath(int id, int page)
    {
        var path = Path.Combine(directory.GetAlbumDirectory(id), AlbumFiles.PreviewDirectory,
            $"{page}{FileExtensions.Jpg}");
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public string? GetPublishedPdfPath(int id, string name)
    {
        var path = Path.Combine(directory.GetAlbumDirectory(id), name + FileExtensions.Pdf);
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public async Task<string?> ReadPublishedMarkdownAsync(int id, string name, CancellationToken ct)
    {
        var published = await directory.GetData<PublishedAlbum>(id, ct);
        if (published?.Markdown is not null)
        {
            return published.Markdown;
        }

        if (MarkdownPath(name) is { } path && File.Exists(path))
        {
            return await File.ReadAllTextAsync(path, ct);
        }

        return null;
    }

    public async Task<string?> ReadChatDocumentMarkdownAsync(string name, int? id, CancellationToken ct)
    {
        if (MarkdownPath(name) is { } path && File.Exists(path))
        {
            return await File.ReadAllTextAsync(path, ct);
        }

        if (id is int albumId)
        {
            var album = await directory.GetData<PublishedAlbum>(albumId, ct);
            if (album?.Filename == name)
            {
                return album.Markdown;
            }
        }

        return null;
    }
}
