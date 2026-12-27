namespace Paperoni.Web.Features.Chat;

internal sealed record ChatTurnRequest(string? Role, string? Content);

internal sealed record ChatRequest(ChatTurnRequest[]? Messages);

internal sealed record ChatDocumentRequest(string? Name);
