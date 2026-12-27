using FluentValidation;

namespace Paperoni.AlbumProcessing;

internal sealed class AlbumProcessingSettingsValidator : AbstractValidator<AlbumProcessingSettings>
{
    public AlbumProcessingSettingsValidator()
    {
        RuleFor(x => x.TestModeOutputPath)
            .NotEmpty()
            .When(x => x.TestMode)
            .WithMessage("AlbumProcessing:TestModeOutputPath is required when AlbumProcessing:TestMode is true");

        RuleFor(x => x.MarkdownOutputPath)
            .NotEmpty()
            .When(x => !x.TestMode)
            .WithMessage("AlbumProcessing:MarkdownOutputPath is required");

        RuleFor(x => x.PdfOutputPath)
            .NotEmpty()
            .When(x => !x.TestMode)
            .WithMessage("AlbumProcessing:PdfOutputPath is required");

        RuleFor(x => x.ScriptFilePath)
            .Must(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
            .WithMessage("AlbumProcessing:ScriptFilePath must point to an existing script file");
    }
}
