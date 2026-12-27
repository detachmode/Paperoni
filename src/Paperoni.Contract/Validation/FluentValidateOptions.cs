using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Paperoni.Contract.Validation;

public sealed class FluentValidateOptions<TOptions>(
    IServiceProvider serviceProvider,
    string? optionName) : IValidateOptions<TOptions>
    where TOptions : class
{
    public ValidateOptionsResult Validate(string? name, TOptions options)
    {
        if (name is not null && !string.Equals(name, optionName, StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Skip;
        }

        ArgumentNullException.ThrowIfNull(options);

        var validator = serviceProvider.GetRequiredService<IValidator<TOptions>>();
        var result = validator.Validate(options);
        if (result.IsValid)
        {
            return ValidateOptionsResult.Success;
        }

        var errors = result.Errors
            .Select(failure => failure.ErrorMessage)
            .ToArray();

        return ValidateOptionsResult.Fail(errors);
    }
}
