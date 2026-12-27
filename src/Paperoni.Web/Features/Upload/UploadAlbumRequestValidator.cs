using System.Globalization;
using FluentValidation;
using Paperoni.Contract;
using Paperoni.ImageProcessing;
using Paperoni.Web.Infrastructure;

namespace Paperoni.Web.Features.Upload;

internal sealed class UploadAlbumRequestValidator : AbstractValidator<UploadAlbumRequest>
{
    public UploadAlbumRequestValidator()
    {
        RuleFor(x => x.Caption)
            .MaximumLength(UploadLimits.MaxCaptionLength)
            .WithMessage($"Caption must be at most {UploadLimits.MaxCaptionLength} characters.");

        RuleFor(x => x.Pages)
            .NotEmpty()
            .WithMessage("At least one photo is required.");

        RuleForEach(x => x.Pages)
            .SetValidator(new UploadAlbumPageValidator());
    }
}

internal sealed class UploadAlbumPageValidator : AbstractValidator<UploadAlbumPage>
{
    public UploadAlbumPageValidator()
    {
        RuleFor(x => x.RawRotation)
            .Must(IsValidRotation)
            .WithMessage("Rotation must be 0, 90, 180, or 270 degrees.");

        RuleFor(x => x.Corners)
            .Must(corners => PageCorners.IsValid(corners!))
            .When(x => !string.IsNullOrEmpty(x.Corners))
            .WithMessage("Invalid crop corners.");

        RuleFor(x => x.Header)
            .NotNull()
            .Must(header => header.Length >= UploadLimits.MinImageHeaderBytes &&
                            FileHelpers.DetectImageExtension(header) is not null)
            .WithMessage("Unsupported or invalid image file.");
    }

    private static bool IsValidRotation(string? raw) =>
        string.IsNullOrEmpty(raw) ||
        (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var degrees) &&
         Enum.IsDefined(typeof(PageRotation), degrees));
}
