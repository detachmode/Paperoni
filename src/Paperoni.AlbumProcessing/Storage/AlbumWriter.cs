using System.Text.Json;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.AlbumProcessing.Storage;

public sealed record UploadedPageInput(
    Func<Stream> OpenStream,
    string Extension,
    bool Full,
    string? Corners);

public enum DeleteAlbumResult { Deleted, Busy, NotFound }

public enum ReplaceAlbumResult { Accepted, Busy, NotFound }

public sealed class AlbumWriter(WorkingDirectory directory, AlbumQueue queue, AlbumStore store)
{
    private static readonly JsonSerializerOptions s_writeOptions = new() { WriteIndented = true };
    private static readonly string[] s_cacheSubdirectories = [AlbumFiles.ThumbsDirectory, AlbumFiles.PreviewDirectory];
    private readonly SemaphoreSlim _mutationLock = new(1, 1);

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
                if (store.MarkdownPath(name) is { } mdPath && File.Exists(mdPath))
                {
                    File.Delete(mdPath);
                }

                if (store.PdfPath(name) is { } pdfPath && File.Exists(pdfPath))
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

    public async Task<int> PublishAsync(
        IReadOnlyList<UploadedPageInput> pages,
        string caption,
        bool keepOriginal,
        CancellationToken ct)
    {
        int id;
        string albumDir;
        await _mutationLock.WaitAsync(ct);
        try
        {
            id = GenerateUniqueWebAlbumId();
            albumDir = Directory.CreateDirectory(directory.GetAlbumDirectory(id)).FullName;
        }
        finally
        {
            _mutationLock.Release();
        }

        try
        {
            var metadata = new MetaData
            {
                MessageId = id,
                Date = DateTime.UtcNow,
                Caption = [caption],
                KeepOriginal = keepOriginal
            };

            await WritePagesAsync(pages, albumDir, metadata, ct);

            await File.WriteAllTextAsync(Path.Combine(albumDir, AlbumFiles.MetaDataJson),
                JsonSerializer.Serialize(metadata, s_writeOptions), ct);
            AlbumStatusStore.Write(albumDir, AlbumStatusStore.CreateQueued(isRetry: false));
            queue.Enqueue(new WorkItem(id, false));
            return id;
        }
        catch
        {
            if (Directory.Exists(albumDir))
            {
                Directory.Delete(albumDir, true);
            }

            throw;
        }
    }

    public async Task<ReplaceAlbumResult> ReplaceAsync(
        int id,
        IReadOnlyList<UploadedPageInput> pages,
        string caption,
        bool keepOriginal,
        CancellationToken ct)
    {
        await _mutationLock.WaitAsync(ct);
        try
        {
            if (queue.Status(id) is not null)
            {
                return ReplaceAlbumResult.Busy;
            }

            var albumDir = directory.GetAlbumDirectory(id);
            var existingMeta = Directory.Exists(albumDir) ? await directory.GetData<MetaData>(id, ct) : null;
            if (existingMeta is null)
            {
                return ReplaceAlbumResult.NotFound;
            }

            foreach (var oldFile in Directory.EnumerateFiles(albumDir))
            {
                if (IsReplaceableArtifact(oldFile))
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

            var metadata = new MetaData
            {
                MessageId = existingMeta.MessageId,
                ChatId = existingMeta.ChatId,
                ReplyMessageId = existingMeta.ReplyMessageId,
                Date = existingMeta.Date,
                Caption = [caption],
                KeepOriginal = keepOriginal
            };

            await WritePagesAsync(pages, albumDir, metadata, ct);
            await directory.WriteData(id, metadata, ct);
            AlbumStatusStore.Write(albumDir, AlbumStatusStore.CreateQueued(isRetry: true));

            return queue.Enqueue(new WorkItem(id, true)) >= 0
                ? ReplaceAlbumResult.Accepted
                : ReplaceAlbumResult.Busy;
        }
        finally
        {
            _mutationLock.Release();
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

    private static bool IsReplaceableArtifact(string filePath)
    {
        var name = Path.GetFileName(filePath);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        return FileHelpers.IsImageFile(filePath) ||
            ext == FileExtensions.FullMarker ||
            name.EndsWith(FileExtensions.CornersJson, StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(FileExtensions.CropDecisionJson, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, AlbumFiles.FailedMarker, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WritePagesAsync(
        IReadOnlyList<UploadedPageInput> pages,
        string albumDir,
        MetaData metadata,
        CancellationToken ct)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            var input = pages[i];
            var page = 1001 + i;

            if (input.Full)
            {
                await File.WriteAllTextAsync(Path.Combine(albumDir, $"{page}{FileExtensions.FullMarker}"), "", ct);
            }

            if (!string.IsNullOrEmpty(input.Corners))
            {
                await File.WriteAllTextAsync(Path.Combine(albumDir, $"{page}{FileExtensions.CornersJson}"), input.Corners, ct);
            }

            var targetPath = Path.Combine(albumDir, page + input.Extension);
            await using var stream = input.OpenStream();
            await using var output = File.Create(targetPath);
            await stream.CopyToAsync(output, ct);

            metadata.AlbumMessageIds.Add(page);
        }
    }
}
