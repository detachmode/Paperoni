namespace Paperoni.Contract;

public interface IAlbumNotifications
{
    Task EditReply(int msgId, string text);
    Task ReplyError(int albumId, string errorMessage);
    Task SetReaction(int albumMsgId, string emoji);
    Task UpdateDashboard(int albumId, string stage, int queueDepth);
    Task DeleteDashboard();
}
