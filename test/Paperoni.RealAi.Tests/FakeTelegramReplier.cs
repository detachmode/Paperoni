using Paperoni.Contract;
using Reqnroll;

namespace Paperoni.RealAi.Tests;

public class FakeTelegramReplier(IReqnrollOutputHelper outputHelper) : IAlbumNotifications
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task EditReply(int msgId, string text)
    {
        if (text.StartsWith('✅'))
        {
            _done.TrySetResult();
        }

        return Task.CompletedTask;
    }

    public Task ReplyError(int albumId, string errorMessage)
    {
        _done.TrySetException(new InvalidOperationException(errorMessage));
        return Task.CompletedTask;
    }

    public Task SetReaction(int albumMsgId, string emoji)
    {
        return Task.CompletedTask;
    }

    public Task UpdateDashboard(int albumId, string stage, int queueDepth)
    {
        outputHelper.WriteLine("Dashboard update:" + stage);
        return Task.CompletedTask;
    }

    public Task WaitForCompletionAsync(CancellationToken ct = default, int timeoutSeconds = 60)
    {
        return _done.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct).WaitAsync(ct);
    }
}
