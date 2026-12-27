using System.Net;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Paperoni.Ai;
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

    private async Task<IResult> ChatDocumentAsync(string? name, int? id, CancellationToken ct)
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

        var title = WebUtility.HtmlEncode(name!);
        var stylesheet = typeof(AlbumWebServer).Assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.StartsWith(AssetPaths.IndexStylesheetPrefix, StringComparison.Ordinal) &&
                                 n.EndsWith(FileExtensions.Css, StringComparison.Ordinal))
            ?[AssetPaths.AssetsPrefix.Length..];
        var link = stylesheet is not null ? $"""<link rel="stylesheet" href="/assets/{stylesheet}">""" : "";
        return Results.Content($"""
            <!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{title}</title>{link}
            <article class="markdown-sheet chat-document"><h1>{title}</h1>{MarkdownPreview.Render(markdown)}</article>
            """, MediaTypes.Html);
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
