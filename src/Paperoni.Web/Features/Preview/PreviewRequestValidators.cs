using FluentValidation;

namespace Paperoni.Web.Features.Preview;

internal sealed class AlbumPreviewRequestValidator : AbstractValidator<AlbumPreviewRequest>
{
    public AlbumPreviewRequestValidator()
    {
        RuleFor(x => x.Format)
            .Must(format => PreviewFormatParsing.TryParse(format, out _))
            .WithMessage("Unsupported preview format.");
    }
}

internal sealed class LibraryPreviewRequestValidator : AbstractValidator<LibraryPreviewRequest>
{
    public LibraryPreviewRequestValidator()
    {
        RuleFor(x => x.Key)
            .NotEmpty()
            .WithMessage("Document key is required.");

        RuleFor(x => x.Format)
            .Must(format => PreviewFormatParsing.TryParse(format, out _))
            .WithMessage("Unsupported preview format.");
    }
}
