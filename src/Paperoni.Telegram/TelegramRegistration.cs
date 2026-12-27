using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Contract;

namespace Paperoni.Telegram;

public static class TelegramRegistration
{
    public static void AddPaperoniTelegram(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("SmokeTestInPipeline") && configuration.IsTelegramEnabled())
        {
            services.AddTelegramPhotoAlbumCollector(configuration);
        }
        else
        {
            services.AddSingleton<IAlbumNotifications, NoOpTelegramReplier>();
            Console.WriteLine("Skipping Telegram bot registration.");
        }
    }
}
