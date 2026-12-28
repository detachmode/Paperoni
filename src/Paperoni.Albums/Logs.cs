namespace Paperoni.Albums;

internal static partial class Logs
{
    [LoggerMessage(Level = LogLevel.Information, Message = "📥 Processing started (retry: {IsRetry})")]
    public static partial void ProcessingAlbum(this ILogger logger, bool isRetry);

    [LoggerMessage(Level = LogLevel.Debug, Message = "🧹 Deleted working directory for album {AlbumId}")]
    public static partial void WorkingDirectoryDeleted(this ILogger logger, int albumId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "🧹 Working directory cleanup: deleted {Count} directories older than {RetentionDays} days")]
    public static partial void WorkingDirectoryCleanupComplete(this ILogger logger, int count, int retentionDays);

    [LoggerMessage(Level = LogLevel.Error, Message = "❌ Error processing album {AlbumId}")]
    public static partial void AlbumProcessingFailed(this ILogger logger, Exception exception, int? albumId);
}
