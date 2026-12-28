using System.Net;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Paperoni.Ai;
using Paperoni.Albums.Storage;
using Paperoni.Contract;
using Paperoni.Contract.Validation;
using Paperoni.ImageProcessing;
using Paperoni.Web.Features.Albums;
using Paperoni.Web.Features.Chat;
using Paperoni.Web.Features.Configuration;
using Paperoni.Web.Features.Logs;
using Paperoni.Web.Features.Preview;
using Paperoni.Web.Features.Scanner;
using Paperoni.Web.Features.Upload;

namespace Paperoni.Web;

public static class DependencyInjection
{
    public static IServiceCollection AddPaperoniWeb(this IServiceCollection services, IConfiguration configuration)
    {
        var webSettings = configuration.GetSection(WebSettings.SectionName).Get<WebSettings>() ?? new WebSettings();
        if (configuration.GetValue<bool>(ConfigurationKeys.SmokeTestInPipeline) || webSettings.Port <= 0)
        {
            return services;
        }

        services.AddOptions<WebSettings>()
            .Bind(configuration.GetSection(WebSettings.SectionName))
            .ValidateWithFluentValidation<WebSettings, WebSettingsValidator>()
            .ValidateOnStart();
        services.TryAddSingleton(sp => sp.GetRequiredService<IOptions<WebSettings>>().Value);

        services.AddDocumentChat(configuration);
        services.AddImageProcessingSettings(configuration);
        services.TryAddSingleton<PdfThumbnailRenderer>();

        services.AddValidatorsFromAssemblyContaining<AlbumWebServer>(ServiceLifetime.Singleton,
            includeInternalTypes: true);

        services.AddSingleton<ScannerEndpoints>();
        services.AddSingleton<AlbumsEndpoints>();
        services.AddSingleton<PreviewEndpoints>();
        services.AddSingleton<UploadEndpoints>();
        services.AddSingleton<LogsEndpoints>();
        services.AddSingleton<ConfigurationEndpoints>();
        services.AddSingleton<ChatEndpoints>();
        services.AddSingleton<AlbumWebServer>();
        services.AddHostedService(sp => sp.GetRequiredService<AlbumWebServer>());
        return services;
    }

    public static WebApplication BuildPaperoniWebApplication(this IServiceProvider services, int port,
        IPAddress? address = null)
    {
        return services.GetRequiredService<AlbumWebServer>().Build(port, address);
    }
}
