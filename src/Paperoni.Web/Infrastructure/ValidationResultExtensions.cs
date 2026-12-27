using FluentValidation.Results;
using Microsoft.AspNetCore.Http;

namespace Paperoni.Web.Infrastructure;

internal static class ValidationResultExtensions
{
    public static IResult ToBadRequest(this ValidationResult result)
    {
        var message = result.Errors.Count > 0 ? result.Errors[0].ErrorMessage : "Validation failed.";
        return Results.BadRequest(new
        {
            error = message,
            errors = result.ToDictionary()
        });
    }
}
