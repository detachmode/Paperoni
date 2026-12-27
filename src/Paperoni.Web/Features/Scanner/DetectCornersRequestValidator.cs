using FluentValidation;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Scanner;

internal sealed class DetectCornersRequestValidator : AbstractValidator<DetectCornersRequest>
{
    public DetectCornersRequestValidator()
    {
        RuleFor(x => x.ImageBytes)
            .NotNull()
            .Must(bytes => bytes.Length is >= UploadLimits.MinImageHeaderBytes and <= UploadLimits.MaxImageBytes)
            .WithMessage(
                $"Image must be between {UploadLimits.MinImageHeaderBytes} bytes and {UploadLimits.MaxImageBytes} bytes.");
    }
}
