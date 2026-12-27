using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai.Chat;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract;
using Paperoni.Web.Features.Preview;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Chat;

internal sealed class ChatEndpoints(
    AlbumCatalog catalog,
    AlbumStore store,
    IDocumentChatService chatService,
    IValidator<ChatRequest> chatValidator,
    IValidator<ChatDocumentRequest> documentValidator,
    ILogger<ChatEndpoints> logger)
{
    private const int MaxHistoryTurns = 12;

    public void Map(WebApplication app)
    {
        app.MapPost("/chat", ChatAsync);
        app.MapGet("/chat/document", ChatDocumentAsync);
    }

    private async Task<IResult> ChatDocumentAsync(string? name, int? id, bool? download, CancellationToken ct)
    {
        var validation = await documentValidator.ValidateAsync(new ChatDocumentRequest(name), ct);
        if (!validation.IsValid)
        {
            return Results.NotFound();
        }

        var markdown = await store.ReadChatDocumentMarkdownAsync(name!, id, ct);
        if (markdown is null)
        {
            return Results.NotFound();
        }

        return download == true
            ? Results.File(Encoding.UTF8.GetBytes(markdown), MediaTypes.Markdown, name! + FileExtensions.Markdown)
            : Results.Ok(new { name = name!, html = MarkdownPreview.Render(markdown), markdown });
    }

    private async Task<IResult> ChatAsync(HttpContext context, CancellationToken ct)
    {
        ChatRequest? payload;
        try
        {
            payload = await context.Request.ReadFromJsonAsync<ChatRequest>(JsonSerializerOptions.Web, ct);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "Invalid JSON body." });
        }

        if (payload is null)
        {
            return Results.BadRequest(new { error = "Please enter a message." });
        }

        var validation = await chatValidator.ValidateAsync(payload, ct);
        if (!validation.IsValid)
        {
            return validation.ToBadRequest();
        }

        var turns = payload.Messages!
            .Where(m => !string.IsNullOrWhiteSpace(m.Content))
            .TakeLast(MaxHistoryTurns)
            .Select(m => new ChatTurn(
                string.Equals(m.Role, ChatRoleNames.Assistant, StringComparison.OrdinalIgnoreCase)
                    ? ChatTurnRole.Assistant
                    : ChatTurnRole.User,
                m.Content!))
            .ToList();

        if (!chatService.IsConfigured)
        {
            return Results.Json(new { error = "AI chat is not configured on this server." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            var documents = await catalog.LoadChatDocumentsAsync(ct);
            var result = await chatService.AskAsync(turns, documents, ct);
            return Results.Ok(new
            {
                reply = result.Reply,
                html = MarkdownPreview.RenderChat(result.Reply),
                sources = result.Sources,
                documentCount = result.DocumentCount
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AI chat request failed");
            return Results.Json(new { error = "AI request failed. Please try again in a moment." },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
