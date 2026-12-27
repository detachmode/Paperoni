using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Paperoni.Pdf;

public static class DependencyInjection
{
    public static IServiceCollection AddPdf(this IServiceCollection services)
    {
        services.AddSingleton<IPdfCreator, PdfCreator>();
        services.TryAddSingleton<PdfThumbnailRenderer>();
        return services;
    }
}
