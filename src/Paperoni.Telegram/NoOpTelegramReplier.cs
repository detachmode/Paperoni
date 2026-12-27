using Paperoni.Contract;

namespace Paperoni.Telegram;

public sealed class NoOpTelegramReplier : IAlbumNotifications
{
    public Task EditReply(int msgId, string text)
    {
        return Task.CompletedTask;
    }

    public Task ReplyError(int albumId, string errorMessage)
    {
        return Task.CompletedTask;
    }

    public Task SetReaction(int albumMsgId, string emoji)
    {
        return Task.CompletedTask;
    }

    public Task UpdateDashboard(int albumId, string stage, int queueDepth)
    {
        return Task.CompletedTask;
    }
}
