using Microsoft.Extensions.Logging.Abstractions;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;

namespace Paperoni.Tests;

public class AlbumIdTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("paperoni-album-id-");

    public void Dispose()
    {
        if (_root.Exists)
        {
            _root.Delete(true);
        }
    }

    private AlbumWriter CreateWriter(out WorkingDirectory workingDirectory, out AlbumQueue queue)
    {
        workingDirectory = new WorkingDirectory { PaperoniWorkingDirectory = _root.FullName };
        queue = new AlbumQueue(NullLogger<AlbumQueue>.Instance);
        var store = new AlbumStore(workingDirectory, queue, new AlbumProcessingSettings());
        return new AlbumWriter(workingDirectory, queue, store);
    }

    private static IReadOnlyList<UploadedPageInput> SinglePage()
    {
        return
        [
            new UploadedPageInput(() => new MemoryStream([0xFF, 0xD8, 0xFF, 0xD9]), ".jpg", false, null)
        ];
    }

    [Fact]
    public async Task PublishAsync_AssignsIncrementalIdsStartingFromOne()
    {
        var writer = CreateWriter(out _, out _);

        var first = await writer.PublishAsync(SinglePage(), "first", false, CancellationToken.None);
        var second = await writer.PublishAsync(SinglePage(), "second", false, CancellationToken.None);
        var third = await writer.PublishAsync(SinglePage(), "third", false, CancellationToken.None);

        Assert.Equal(1, first);
        Assert.Equal(2, second);
        Assert.Equal(3, third);
    }

    [Fact]
    public async Task PublishAsync_IgnoresLegacyNegativeDirectories_AndStartsAtOne()
    {
        var writer = CreateWriter(out _, out _);
        Directory.CreateDirectory(Path.Combine(_root.FullName, "-421863580"));
        Directory.CreateDirectory(Path.Combine(_root.FullName, "-1811435824"));

        var first = await writer.PublishAsync(SinglePage(), "first", false, CancellationToken.None);
        var second = await writer.PublishAsync(SinglePage(), "second", false, CancellationToken.None);

        Assert.Equal(1, first);
        Assert.Equal(2, second);
    }

    [Fact]
    public async Task PublishAsync_ReusesLowestAvailableAfterAllDeleted_AndIncrementsPastMax()
    {
        var writer = CreateWriter(out _, out var queue);

        var first = await writer.PublishAsync(SinglePage(), "first", false, CancellationToken.None);
        var second = await writer.PublishAsync(SinglePage(), "second", false, CancellationToken.None);
        Assert.Equal(1, first);
        Assert.Equal(2, second);

        queue.Complete(first);
        Assert.Equal(DeleteAlbumResult.Deleted, await writer.DeleteAsync(first, CancellationToken.None));

        var third = await writer.PublishAsync(SinglePage(), "third", false, CancellationToken.None);
        Assert.Equal(3, third);
    }

    [Fact]
    public async Task AlbumStore_ReadAsync_DistinguishesWebAndTelegramAlbumsByTelegramMetadata()
    {
        var workingDirectory = new WorkingDirectory { PaperoniWorkingDirectory = _root.FullName };
        var queue = new AlbumQueue(NullLogger<AlbumQueue>.Instance);
        var store = new AlbumStore(workingDirectory, queue, new AlbumProcessingSettings());
        var writer = new AlbumWriter(workingDirectory, queue, store);

        var webId = await writer.PublishAsync(SinglePage(), "web", false, CancellationToken.None);
        Assert.Equal(1, webId);

        var telegramId = workingDirectory.AllocateAlbumId();
        Assert.Equal(2, telegramId);
        await workingDirectory.WriteData(telegramId, new MetaData
        {
            AlbumId = telegramId,
            PageIds = [9001],
            Telegram = new TelegramMetadata
            {
                ChatId = 453654424,
                MessageId = 9001
            }
        });

        var webSummary = await store.ReadAsync(webId, CancellationToken.None);
        var telegramSummary = await store.ReadAsync(telegramId, CancellationToken.None);

        Assert.NotNull(webSummary);
        Assert.False(webSummary.IsTelegram);
        Assert.Equal("web", webSummary.UserInstruction);

        Assert.NotNull(telegramSummary);
        Assert.True(telegramSummary.IsTelegram);
    }
}
