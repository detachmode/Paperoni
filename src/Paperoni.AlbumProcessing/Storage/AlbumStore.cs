using System.Text.Json;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.AlbumProcessing.Storage;

public sealed record AlbumSummary(object Id, DateTime Date, string? Name, string Caption, int Pages, AlbumStatus Status, bool HasPreview,
    string? Version, bool HasImages, long? PdfSize, int PhotoCount, AlbumStatusReport? Report,
    bool Archived = false, bool HasPdf = true, bool HasMarkdown = true, bool KeepOriginal = false);

public sealed record UploadedPageInput(
    Func<Stream> OpenStream,
    string Extension,
    bool Full,
    string? Corners,
    PageRotation Rotation);

public enum DeleteAlbumResult { Deleted, Busy, NotFound }

public enum ReplaceAlbumResult { Accepted, Busy, NotFound, Invalid }

public sealed class AlbumStore(WorkingDirectory directory, AlbumQueue queue, AlbumProcessingSettings settings)
{
    private static readonly JsonSerializerOptions s_writeOptions = new() { WriteIndented = true };
    private static readonly string[] s_cacheSubdirectories = [AlbumFiles.ThumbsDirectory, AlbumFiles.PreviewDirectory];
    private readonly SemaphoreSlim _mutationLock = new(1, 1);

    public async Task<AlbumSummary?> ReadAsync(int id, CancellationToken ct)
    {
        var metadata = await directory.GetData<MetaData>(id, ct);
        if (metadata is null)
        {
            return null;
        }

        var path = directory.GetAlbumDirectory(id);
        var published = await directory.GetData<PublishedAlbum>(id, ct);
        var name = published?.Filename ?? (await directory.GetData<PipelineResult>(id, ct))?.Filename;
        if (!FileHelpers.IsSafeFileName(name))
        {
            name = null;
        }

        FileInfo? pdf = name is not null ? new FileInfo(Path.Combine(path, name + FileExtensions.Pdf)) : null;
        var mdPath = name is not null ? MarkdownPath(name) : null;
        var ready = name is not null && pdf is { Exists: true } &&
                    (published is not null || (mdPath is not null && File.Exists(mdPath)));
        var status = queue.Status(id) ?? (File.Exists(Path.Combine(path, AlbumFiles.FailedMarker)) ? AlbumStatus.Failed :
            ready ? AlbumStatus.Ready : AlbumStatus.Incomplete);
        var hasPreview = File.Exists(Path.Combine(path, AlbumFiles.PreviewDirectory, "1" + FileExtensions.Jpg));
        var caption = string.Join("\n", metadata.Caption.Where(line => !string.IsNullOrWhiteSpace(line)));
        var photos = FileHelpers.AlbumPages(path, metadata);
        var report = AlbumStatusStore.ReadForStatus(path, status, isRetry: ready);
        return new AlbumSummary(id, metadata.Date, name, caption, metadata.AlbumMessageIds.Count, status, hasPreview,
            ready ? pdf!.LastWriteTimeUtc.Ticks.ToString() : null, photos.Count > 0,
            ready ? pdf!.Length : null, photos.Count, report, KeepOriginal: metadata.KeepOriginal);
    }

    public string? MarkdownPath(string name)
    {
        var dir = settings.EffectiveMarkdownOutputPath;
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name + FileExtensions.Markdown);
    }

    private string? PdfPath(string name)
    {
        var dir = settings.EffectivePdfOutputPath;
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name + FileExtensions.Pdf);
    }

    public async Task<(string Path, string ContentType)?> GetPhotoFileAsync(int id, int photo, bool thumbnail, CancellationToken ct)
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
        var path = Path.Combine(directory.GetAlbumDirectory(id), AlbumFiles.PreviewDirectory, $"{page}{FileExtensions.Jpg}");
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

    public async Task<DeleteAlbumResult> DeleteAsync(int id, CancellationToken ct)
    {
        await _mutationLock.WaitAsync(ct);
        try
        {
            if (queue.Status(id) is not null)
            {
                return DeleteAlbumResult.Busy;
            }

            var albumDir = directory.GetAlbumDirectory(id);
            if (!Directory.Exists(albumDir))
            {
                return DeleteAlbumResult.NotFound;
            }

            var published = await directory.GetData<PublishedAlbum>(id, ct);
            var name = published?.Filename ?? (await directory.GetData<PipelineResult>(id, ct))?.Filename;
            if (!FileHelpers.IsSafeFileName(name))
            {
                name = null;
            }

            if (name is not null)
            {
                if (MarkdownPath(name) is { } mdPath && File.Exists(mdPath))
                {
                    File.Delete(mdPath);
                }

                if (PdfPath(name) is { } pdfPath && File.Exists(pdfPath))
                {
                    File.Delete(pdfPath);
                }
            }

            directory.DeleteAlbumDirectory(id);
            return DeleteAlbumResult.Deleted;
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    public bool Retry(int id, bool skipCrop)
    {
        _mutationLock.Wait();
        try
        {
            if (queue.Status(id) is not null)
            {
                return false;
            }

            AlbumStatusStore.Write(directory.GetAlbumDirectory(id), AlbumStatusStore.CreateQueued(isRetry: true));
            return queue.Enqueue(new WorkItem(id, true, SkipCrop: skipCrop)) >= 0;
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    public async Task<int?> StageAndPublishAsync(
        IReadOnlyList<UploadedPageInput> pages,
        string caption,
        bool keepOriginal,
        bool skipCrop,
        CancellationToken ct)
    {
        var staging = Directory.CreateDirectory(Path.Combine(directory.BasePath, Guid.NewGuid().ToString("N")));
        try
        {
            var id = GenerateUniqueWebAlbumId();
            var metadata = new MetaData
            {
                MessageId = id,
                Date = DateTime.UtcNow,
                Caption = [caption],
                KeepOriginal = keepOriginal
            };

            if (!await StagePagesAsync(pages, staging.FullName, metadata, ct))
            {
                return null;
            }

            await File.WriteAllTextAsync(Path.Combine(staging.FullName, AlbumFiles.MetaDataJson),
                JsonSerializer.Serialize(metadata, s_writeOptions), ct);
            AlbumStatusStore.Write(staging.FullName, AlbumStatusStore.CreateQueued(isRetry: false));
            Directory.Move(staging.FullName, directory.GetAlbumDirectory(id));
            queue.Enqueue(new WorkItem(id, false, SkipCrop: skipCrop));
            return id;
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(true);
            }
        }
    }

    public async Task<ReplaceAlbumResult> StageAndReplaceAsync(
        int id,
        IReadOnlyList<UploadedPageInput> pages,
        string caption,
        bool keepOriginal,
        bool skipCrop,
        CancellationToken ct)
    {
        var existingMeta = await directory.GetData<MetaData>(id, ct);
        if (existingMeta is null)
        {
            return ReplaceAlbumResult.NotFound;
        }

        if (queue.Status(id) is not null)
        {
            return ReplaceAlbumResult.Busy;
        }

        var staging = Directory.CreateDirectory(Path.Combine(directory.BasePath, Guid.NewGuid().ToString("N")));
        try
        {
            var metadata = new MetaData
            {
                MessageId = existingMeta.MessageId,
                ChatId = existingMeta.ChatId,
                ReplyMessageId = existingMeta.ReplyMessageId,
                Date = existingMeta.Date,
                Caption = [caption],
                KeepOriginal = keepOriginal
            };

            if (!await StagePagesAsync(pages, staging.FullName, metadata, ct))
            {
                return ReplaceAlbumResult.Invalid;
            }

            await _mutationLock.WaitAsync(ct);
            try
            {
                if (queue.Status(id) is not null)
                {
                    return ReplaceAlbumResult.Busy;
                }

                var albumDir = directory.GetAlbumDirectory(id);
                if (!Directory.Exists(albumDir))
                {
                    return ReplaceAlbumResult.NotFound;
                }

                foreach (var oldFile in Directory.EnumerateFiles(albumDir))
                {
                    var name = Path.GetFileName(oldFile);
                    var ext = Path.GetExtension(name).ToLowerInvariant();
                    if (FileHelpers.IsImageFile(oldFile) ||
                        ext == FileExtensions.FullMarker ||
                        name.EndsWith(FileExtensions.CornersJson, StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(FileExtensions.CropDecisionJson, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, AlbumFiles.FailedMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(oldFile);
                    }
                }

                foreach (var cacheSubdir in s_cacheSubdirectories)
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

                await directory.WriteData(id, metadata, ct);
                AlbumStatusStore.Write(albumDir, AlbumStatusStore.CreateQueued(isRetry: true));

                return queue.Enqueue(new WorkItem(id, true, SkipCrop: skipCrop)) >= 0
                    ? ReplaceAlbumResult.Accepted
                    : ReplaceAlbumResult.Busy;
            }
            finally
            {
                _mutationLock.Release();
            }
        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(true);
            }
        }
    }

    private int GenerateUniqueWebAlbumId()
    {
        int id;
        do
        {
            id = Random.Shared.Next(int.MinValue, 0);
        } while (Directory.Exists(directory.GetAlbumDirectory(id)));

        return id;
    }

    private static async Task<bool> StagePagesAsync(
        IReadOnlyList<UploadedPageInput> pages,
        string stagingDir,
        MetaData metadata,
        CancellationToken ct)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            var input = pages[i];
            var page = 1001 + i;

            if (input.Full)
            {
                await File.WriteAllTextAsync(Path.Combine(stagingDir, $"{page}{FileExtensions.FullMarker}"), "", ct);
            }

            if (!string.IsNullOrEmpty(input.Corners))
            {
                await File.WriteAllTextAsync(Path.Combine(stagingDir, $"{page}{FileExtensions.CornersJson}"), input.Corners, ct);
            }

            var targetPath = Path.Combine(stagingDir, page + input.Extension);
            await using var stream = input.OpenStream();
            if (input.Rotation != PageRotation.None)
            {
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct);
                var rotated = PhotoThumbnails.RotateImage(buffer.ToArray(), input.Extension, input.Rotation);
                if (rotated is null)
                {
                    return false;
                }

                await File.WriteAllBytesAsync(targetPath, rotated, ct);
            }
            else
            {
                await using var output = File.Create(targetPath);
                await stream.CopyToAsync(output, ct);
            }

            metadata.AlbumMessageIds.Add(page);
        }

        return true;
    }
}
