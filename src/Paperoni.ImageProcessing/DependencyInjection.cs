using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Paperoni.ImageProcessing;

public static class DependencyInjection
{
    public static IServiceCollection AddImageProcessingSettings(this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        var processing = services.AddOptions<ImageProcessingOptions>();
        if (configuration is not null)
        {
            processing.Bind(configuration.GetSection(ImageProcessingOptions.SectionName));
        }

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
        services.TryAddSingleton<IImageProcessor, ImageProcessor>();
        return services;
    }
}
