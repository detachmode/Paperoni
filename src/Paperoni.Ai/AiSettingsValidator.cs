using FluentValidation;

namespace Paperoni.Ai;

internal sealed class AiSettingsValidator : AbstractValidator<AiSettings>
{
    public AiSettingsValidator()
    {
        RuleFor(x => x.MaxPages)
            .GreaterThan(0)
            .WithMessage("Ai:MaxPages must be positive");

        RuleFor(x => x.TimeoutSeconds)
            .GreaterThan(0)
            .WithMessage("Ai:TimeoutSeconds must be positive");

        RuleFor(x => x.MaxRetries)
            .GreaterThanOrEqualTo(0)
            .WithMessage("Ai:MaxRetries cannot be negative");

        RuleFor(x => x.Endpoint)
            .NotEmpty()
            .WithMessage("Ai:Endpoint is required")
            .Must(endpoint => Uri.TryCreate(endpoint, UriKind.Absolute, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.Endpoint))
            .WithMessage("Ai:Endpoint is not a valid URI");

        RuleFor(x => x.Model)
            .NotEmpty()
            .WithMessage("Ai:Model is required");

        RuleFor(x => x.ScriptFilePath)
            .Must(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .WithMessage("Ai:ScriptFilePath must point to an existing script file");

        RuleFor(x => x.ApiKey)
            .NotEmpty()
            .When(x => Uri.TryCreate(x.Endpoint, UriKind.Absolute, out var endpoint) &&
                       !AiSettings.IsLocalEndpoint(endpoint))
            .WithMessage("Ai:ApiKey is required when using a remote endpoint");
    }
}
