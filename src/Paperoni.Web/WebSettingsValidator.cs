using System.Net;
using FluentValidation;

namespace Paperoni.Web;

internal sealed class WebSettingsValidator : AbstractValidator<WebSettings>
{
    public WebSettingsValidator()
    {
        RuleFor(x => x.Address)
            .Must(address => IPAddress.TryParse(address, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Address))
            .WithMessage("Web:Address must be a valid IP address.");
    }
}
