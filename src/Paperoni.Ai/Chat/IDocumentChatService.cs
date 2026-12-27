namespace Paperoni.Ai.Chat;

public interface IDocumentChatService
{
    bool IsConfigured { get; }

    Task<DocumentChatResult> AskAsync(IReadOnlyList<ChatTurn> turns, IReadOnlyList<ChatDocument> documents,
        CancellationToken ct);
}
