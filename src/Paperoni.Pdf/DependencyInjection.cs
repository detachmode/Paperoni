using Microsoft.Extensions.DependencyInjection;

namespace Paperoni.Pdf;

public static class DependencyInjection
{
    public static IServiceCollection AddPdf(this IServiceCollection services)
    {
        services.AddSingleton<IPdfCreator, PdfCreator>();
        return services;
    }
}
