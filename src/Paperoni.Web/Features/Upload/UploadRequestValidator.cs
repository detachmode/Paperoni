using FluentValidation;
using Paperoni.ImageProcessing;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadRequestValidator : AbstractValidator<RawUploadRequest>
{
    private const int MaxUserInstructionLength = 2000;

    public UploadRequestValidator()
    {
        RuleFor(x => x.UserInstruction)
            .MaximumLength(MaxUserInstructionLength)
            .WithMessage($"User instruction must be at most {MaxUserInstructionLength} characters.");

        RuleFor(x => x.Pages)
            .NotEmpty()
            .WithMessage("At least one photo is required.");

        RuleFor(x => x.MetadataPageCount)
            .LessThanOrEqualTo(x => x.Pages.Count)
            .When(x => x.Pages.Count > 0)
            .WithMessage("Metadata page count exceeds uploaded files.");

        RuleForEach(x => x.Pages).ChildRules(page =>
        {
            page.RuleFor(p => p.Extension)
                .NotNull()
                .WithMessage("Unsupported or invalid image file.");

            page.RuleFor(p => p.Corners)
                .Must(PageCorners.IsValidCrop)
                .When(p => p.Corners is not null)
                .WithMessage("Invalid crop corners.");
        });
    }
}
