namespace Paperoni.Ai.Chat;

public sealed record DocumentChatResult(string Reply, ChatSource[] Sources, int DocumentCount);
