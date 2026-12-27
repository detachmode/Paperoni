using Paperoni.Web.Features.Albums;
using Paperoni.Web.Features.Chat;
using Paperoni.Web.Features.Configuration;
using Paperoni.Web.Features.Logs;
using Paperoni.Web.Features.Preview;
using Paperoni.Web.Features.Upload;

namespace Paperoni.Web;

public static class DependencyInjection
{
    public static IServiceCollection AddPaperoniWeb(this IServiceCollection services, IConfiguration configuration)
    {
        if (configuration.GetValue<bool>("SmokeTestInPipeline") || configuration.GetValue("Web:Port", 5080) <= 0)
        {
            return services;
        }

        services.AddSingleton<AlbumsEndpoints>();
        services.AddSingleton<PreviewEndpoints>();
        services.AddSingleton<UploadEndpoints>();
        services.AddSingleton<LogsEndpoints>();
        services.AddSingleton<ConfigurationEndpoints>();
        services.AddSingleton<DocumentTools>();
        services.AddSingleton<ChatEndpoints>();
        services.AddSingleton<AlbumWebServer>();
        services.AddHostedService(sp => sp.GetRequiredService<AlbumWebServer>());
        return services;
    }
}
