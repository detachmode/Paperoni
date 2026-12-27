using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Paperoni.Contract.Validation;

namespace Paperoni.ImageProcessing;

public static class DependencyInjection
{
    public static IServiceCollection AddImageProcessingSettings(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var cropping = services.AddOptions<CroppingOptions>();
        var processing = services.AddOptions<ImageProcessingOptions>();
        if (configuration is not null)
        {
            cropping.Bind(configuration.GetSection(CroppingOptions.SectionName));
            processing.Bind(configuration.GetSection(ImageProcessingOptions.SectionName));
        }

        cropping.ValidateWithFluentValidation<CroppingOptions, CroppingOptionsValidator>();
        processing.ValidateWithFluentValidation<ImageProcessingOptions, ImageProcessingOptionsValidator>();

        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<CroppingOptions>>().Value);
        services.TryAddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<ImageProcessingOptions>>().Value;
            return opts with { JpegQuality = Math.Clamp(opts.JpegQuality, 1, 100) };
        });
        return services;
    }

    public static IServiceCollection AddImageProcessing(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        services.AddImageProcessingSettings(configuration);
        services.AddSingleton<IPdfCreator, PdfCreator>();
        services.TryAddSingleton<PdfThumbnailRenderer>();
        return services;
    }
}
