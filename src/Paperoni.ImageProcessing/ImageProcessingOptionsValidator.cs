using FluentValidation;

namespace Paperoni.ImageProcessing;

internal sealed class CroppingOptionsValidator : AbstractValidator<CroppingOptions>
{
    public CroppingOptionsValidator()
    {
        RuleFor(x => x.Mode)
            .IsInEnum();

        RuleFor(x => x.HighConfidenceThreshold)
            .InclusiveBetween(0.0, 1.0);

        RuleFor(x => x.MediumConfidenceThreshold)
            .InclusiveBetween(0.0, 1.0)
            .LessThanOrEqualTo(x => x.HighConfidenceThreshold);
    }
}
