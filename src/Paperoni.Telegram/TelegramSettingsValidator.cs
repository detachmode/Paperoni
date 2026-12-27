using FluentValidation;

namespace Paperoni.Telegram;

internal sealed class TelegramSettingsValidator : AbstractValidator<TelegramSettings>
{
    public TelegramSettingsValidator()
    {
        RuleFor(x => x.BotToken)
            .NotEmpty()
            .WithMessage("Telegram:BotToken is required");
    }
}
