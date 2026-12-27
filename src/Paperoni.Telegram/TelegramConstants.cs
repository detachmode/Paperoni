namespace Paperoni.Telegram;

internal static class TelegramCallbacks
{
    public const string RetryPrefix = "retry:";
    public const string LogsPrefix = "logs:";
    public const string CloseDiagnostic = "close_diag";
}

internal static class TelegramCommands
{
    public const string Version = "/version";
    public const string Help = "/help";
}
