using FluentValidation;
using Paperoni.Ai.Chat;
using Paperoni.Contract;

namespace Paperoni.Web.Features.Chat;

internal sealed class ChatRequestValidator : AbstractValidator<ChatRequest>
{
    public ChatRequestValidator()
    {
        RuleFor(x => x.Messages)
            .NotEmpty()
            .WithMessage("Please enter a message.");

        RuleFor(x => x.Messages)
            .Must(HasNonEmptyUserMessage)
            .When(x => x.Messages is { Length: > 0 })
            .WithMessage("Please enter a message.");

        RuleForEach(x => x.Messages)
            .Must(HasValidRole)
            .When(x => x.Messages is not null)
            .WithMessage("Invalid chat message role.");
    }

    private static bool HasNonEmptyUserMessage(ChatTurnRequest[]? messages)
    {
        return messages is not null &&
               messages.Any(m => !string.IsNullOrWhiteSpace(m?.Content) &&
                                 string.Equals(m.Role, ChatRoleNames.User, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasValidRole(ChatTurnRequest? turn)
    {
        return turn is null ||
               string.IsNullOrWhiteSpace(turn.Content) ||
               string.Equals(turn.Role, ChatRoleNames.User, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(turn.Role, ChatRoleNames.Assistant, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class ChatDocumentRequestValidator : AbstractValidator<ChatDocumentRequest>
{
    public ChatDocumentRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .Must(FileHelpers.IsSafeFileName)
            .WithMessage("Invalid document name.");
    }
}
