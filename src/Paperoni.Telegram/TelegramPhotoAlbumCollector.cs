using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Paperoni.Telegram;

internal sealed class TelegramPhotoAlbumCollector(
    ITelegramBotClient botClient,
    AlbumQueue queue,
    WorkingDirectory workingDirectory,
    ITelegramReplier telegram,
    ILogger<TelegramPhotoAlbumCollector> logger) : IHostedService
{
    private readonly ConcurrentDictionary<AlbumKey, Album> _albums = new();
    private readonly TimeSpan _debounceTime = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var me = await botClient.GetMe(cancellationToken);
        if (botClient is TelegramBotClient tgBot)
        {
            tgBot.OnMessage += HandleMessage;
            tgBot.OnUpdate += HandleUpdate;
        }

        logger.LogInformation("@Started Telegram bot {Username} and listening for messages", me.Username);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping telegram bot message handler");
        if (botClient is TelegramBotClient tgBot)
        {
            tgBot.OnMessage -= HandleMessage;
            tgBot.OnUpdate -= HandleUpdate;
        }

        foreach (var (_, buffer) in _albums)
        {
            lock (buffer.SyncRoot)
            {
                buffer.Timer?.Dispose();
                buffer.Timer = null;
            }
        }

        _albums.Clear();
        return Task.CompletedTask;
    }

    private async Task HandleUpdate(Update update)
    {
        if (update.CallbackQuery is not { } query)
        {
            return;
        }

        if (query.Data is not { } data)
        {
            logger.LogWarning("Callback query has no data");
            return;
        }

        logger.LogInformation("Callback received: {Data}", data);

        await botClient.AnswerCallbackQuery(query.Id);

        if (data.StartsWith(TelegramCallbacks.RetryPrefix, StringComparison.Ordinal) &&
            int.TryParse(data.AsSpan(TelegramCallbacks.RetryPrefix.Length), out var retryId))
        {
            if (queue.Status(retryId) is not null)
            {
                logger.LogInformation("Retry ignored for busy album {AlbumId}", retryId);
                return;
            }

            var albumDir = workingDirectory.GetAlbumDirectory(retryId);
            var existingMetadata = await workingDirectory.GetData<MetaData>(retryId);
            if (FileHelpers.AlbumPages(albumDir, existingMetadata).Count == 0)
            {
                logger.LogWarning("Retry rejected for album {AlbumId}: no images found in working directory", retryId);
                if (query.Message is { } missingMessage)
                {
                    await botClient.EditMessageText(missingMessage.Chat.Id, missingMessage.MessageId,
                        $"❌ Cannot retry album {retryId}: original images are no longer available.");
                }

                return;
            }

            if (query.Message is { } message)
            {
                await botClient.EditMessageText(message.Chat.Id, message.MessageId, $"🔄 Retrying album {retryId} ..");
                await EnsureRetryMetadata(retryId, message, existingMetadata);
            }

            queue.Enqueue(new WorkItem(retryId, true));
            logger.LogInformation("Retry requested for album {AlbumId}", retryId);
        }
        else if (data == TelegramCallbacks.CloseDiagnostic)
        {
            if (query.Message is { } diagMsg)
            {
                await botClient.DeleteMessage(diagMsg.Chat.Id, diagMsg.MessageId);
            }
        }
        else if (data.StartsWith(TelegramCallbacks.LogsPrefix, StringComparison.Ordinal) &&
                 int.TryParse(data.AsSpan(TelegramCallbacks.LogsPrefix.Length), out var logId))
        {
            logger.LogInformation("Logs requested for album {AlbumId}", logId);
            try
            {
                await telegram.ShowDiagnostic(logId);
                logger.LogInformation("Diagnostic shown for album {AlbumId}", logId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to show diagnostic for album {AlbumId}", logId);
            }
        }
        else
        {
            logger.LogWarning("Unknown callback data: {Data}", data);
        }
    }

    private async Task EnsureRetryMetadata(int albumId, Message replyMessage, MetaData? existingMetadata)
    {
        var metadata = existingMetadata ?? new MetaData
        {
            AlbumId = albumId,
            Date = replyMessage.Date,
            PageIds = [albumId]
        };

        if (metadata.AlbumId == 0)
        {
            metadata.AlbumId = albumId;
        }

        metadata.Telegram ??= new TelegramMetadata();
        metadata.Telegram.ChatId = replyMessage.Chat.Id;
        metadata.Telegram.ReplyMessageId = replyMessage.MessageId;
        if (metadata.Telegram.MessageId == 0)
        {
            metadata.Telegram.MessageId = albumId;
        }

        if (metadata.PageIds.Count == 0)
        {
            metadata.PageIds.Add(albumId);
        }

        await workingDirectory.WriteData(albumId, metadata);
    }

    private async Task HandleCommand(Message message, string text)
    {
        if (text == TelegramCommands.Version)
        {
            await botClient.SendMessage(message.Chat.Id, CommandResponses.Version());
        }
        else if (text == TelegramCommands.Help)
        {
            await botClient.SendMessage(message.Chat.Id, CommandResponses.Help());
        }
    }

    private async Task HandleMessage(Message message, UpdateType type)
    {
        if (message.Text is { } text && text.StartsWith('/'))
        {
            await HandleCommand(message, text);
            return;
        }

        string? fileId = null;

        if (message.Photo is { Length: > 0 } photoSizes)
        {
            fileId = photoSizes[^1].FileId;
        }
        else if (message.Document is { } document)
        {
            var isImage = (document.MimeType is { } mimeType &&
                           mimeType.StartsWith(MediaTypes.ImagePrefix, StringComparison.OrdinalIgnoreCase)) ||
                          (document.FileName is { } fileName && FileHelpers.IsImageFile(fileName));

            if (isImage)
            {
                fileId = document.FileId;
            }
        }

        if (fileId == null)
        {
            return;
        }

        var file = new TelegramPhotoFile(
            message.Chat.Id,
            message.MessageId,
            fileId,
            message.Caption,
            message.Date
        );

        if (string.IsNullOrEmpty(message.MediaGroupId))
        {
            logger.LogInformation("Photo {MsgId} received (single)", message.MessageId);

            try
            {
                await DownloadAndEnqueue([file]);
            }
            catch (Exception e)
            {
                logger.DownloadError(e);
            }

            return;
        }

        var key = new AlbumKey(message.Chat.Id, message.MediaGroupId);

        var buffer = _albums.GetOrAdd(key, _ => new Album());

        lock (buffer.SyncRoot)
        {
            buffer.Photos[message.MessageId] = file;
            logger.LogInformation("Photo {MsgId} added to media group {GroupId}", message.MessageId,
                message.MediaGroupId);

            buffer.Timer?.Dispose();

            buffer.Timer = new Timer(
#pragma warning disable CS4014
                _ => Flush(key),
#pragma warning restore CS4014
                null,
                _debounceTime,
                Timeout.InfiniteTimeSpan
            );
        }
    }

    private async Task Flush(AlbumKey key)
    {
        try
        {
            if (!_albums.TryRemove(key, out var buffer))
            {
                return;
            }

            List<TelegramPhotoFile> photos;
            lock (buffer.SyncRoot)
            {
                buffer.Timer?.Dispose();
                buffer.Timer = null;
                photos = buffer.Photos.Values.ToList();
            }

            if (photos.Count == 0)
            {
                return;
            }

            logger.LogInformation("Flushing album {AlbumId} with {Count} photos",
                photos[0].MessageId, photos.Count);

            await DownloadAndEnqueue(photos);
        }
        catch (Exception e)
        {
            logger.DownloadError(e);
        }
    }

    private async Task DownloadAndEnqueue(List<TelegramPhotoFile> photos)
    {
        var first = photos[0];
        var albumId = workingDirectory.AllocateAlbumId();
        var chatId = first.ChatId;

        using var logScope = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = albumId });

        var downloadFolder = workingDirectory.RequireWorkingDirectory(albumId);
        await SaveMetaData(albumId, photos);

        await DownloadAlbumFiles(albumId, photos, downloadFolder);

        var markup = new InlineKeyboardMarkup([
            [
                InlineKeyboardButton.WithCallbackData("🔄 Retry", $"{TelegramCallbacks.RetryPrefix}{albumId}"),
                InlineKeyboardButton.WithCallbackData("📋 Logs", $"{TelegramCallbacks.LogsPrefix}{albumId}")
            ]
        ]);

        var botReply = await botClient.SendMessage(chatId,
            $"Downloaded album ({albumId}) with {photos.Count} files — queued for processing ⏳️",
            replyParameters: first.MessageId,
            replyMarkup: markup);

        await SaveMetaData(albumId, photos, botReply.MessageId);

        queue.Enqueue(new WorkItem(albumId, false));
    }

    private async Task DownloadAlbumFiles(int albumId, List<TelegramPhotoFile> photos, string downloadFolder)
    {
        await _semaphore.WaitAsync();
        try
        {
            var totalBytes = 0L;
            foreach (var photo in photos)
            {
                totalBytes += await DownloadFile(downloadFolder, photo.MessageId, photo.FileId);
            }

            logger.AlbumDownloaded(photos.Count, albumId, totalBytes);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task SaveMetaData(int albumId, List<TelegramPhotoFile> photos, int? replyMessageId = null)
    {
        var first = photos[0];
        var userInstruction = string.Join("\n",
            photos.Select(photo => photo.Caption).Where(c => !string.IsNullOrWhiteSpace(c)));
        var metaData = new MetaData
        {
            AlbumId = albumId,
            Date = first.Date,
            UserInstruction = string.IsNullOrWhiteSpace(userInstruction) ? null : userInstruction,
            PageIds = photos.Select(photo => photo.MessageId).ToList(),
            Telegram = new TelegramMetadata
            {
                ChatId = first.ChatId,
                MessageId = first.MessageId,
                ReplyMessageId = replyMessageId
            }
        };

        await workingDirectory.WriteData(albumId, metaData);
    }

    private async Task<long> DownloadFile(string path, int messageId, string fileId)
    {
        var tempPath = Path.Combine(path, $"{messageId}.{Guid.NewGuid():N}.tmp");
        try
        {
            var tgFile = await botClient.GetFile(fileId);
            await using (var stream = File.Create(tempPath))
            {
                await botClient.DownloadFile(tgFile, stream);
            }

            var header = new byte[12];
            int read;
            await using (var stream = File.OpenRead(tempPath))
            {
                read = await stream.ReadAtLeastAsync(header, header.Length, false);
            }

            var extension = FileHelpers.DetectImageExtension(header.AsSpan(0, read))
                            ?? (tgFile.FilePath is { } tgPath && FileHelpers.IsImageFile(tgPath)
                                ? Path.GetExtension(tgPath).ToLowerInvariant()
                                : FileExtensions.Jpg);

            var name = messageId + extension;
            var filePath = Path.Combine(path, name);
            File.Move(tempPath, filePath, true);

            var size = new FileInfo(filePath).Length;
            logger.FileDownloaded(name, size);
            return size;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
