using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Paperoni.Contract;

public sealed record WorkItem(int MessageId, bool IsRetry);

public class AlbumQueue
{
    private readonly ConcurrentDictionary<int, AlbumStatus> _active = new();
    private readonly Channel<WorkItem> _channel;
    private readonly ILogger<AlbumQueue> _logger;
    private int _pendingCount;

    public AlbumQueue(ILogger<AlbumQueue> logger)
    {
        _channel = Channel.CreateUnbounded<WorkItem>();
        _logger = logger;
    }

    public int PendingCount => _pendingCount;

    public AlbumStatus? Status(int id)
    {
        return _active.TryGetValue(id, out var status) ? status : null;
    }

    public void Complete(int id)
    {
        _active.TryRemove(id, out _);
    }

    public int Enqueue(WorkItem item)
    {
        if (!_active.TryAdd(item.MessageId, AlbumStatus.Queued))
        {
            return -1;
        }

        var depth = Interlocked.Increment(ref _pendingCount);
        if (!_channel.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _pendingCount);
            Complete(item.MessageId);
            throw new InvalidOperationException($"Failed to enqueue album {item.MessageId}");
        }

        _logger.LogInformation("📥 Enqueued album {AlbumId} (retry: {IsRetry}), depth: {Depth}", item.MessageId,
            item.IsRetry, depth);
        return depth;
    }

    public async Task<WorkItem> Dequeue(CancellationToken ct = default)
    {
        var item = await _channel.Reader.ReadAsync(ct);
        _active[item.MessageId] = AlbumStatus.Processing;
        var depth = Interlocked.Decrement(ref _pendingCount);
        _logger.LogInformation("📥 Dequeued album {AlbumId}, depth: {Depth}", item.MessageId, depth);
        return item;
    }
}
