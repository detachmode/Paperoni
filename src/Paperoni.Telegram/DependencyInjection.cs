using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Paperoni.Contract;
using Paperoni.Contract.Validation;
using Telegram.Bot;

namespace Paperoni.Telegram;

public static class DependencyInjection
{
    public static bool IsTelegramEnabled(this IConfiguration configuration)
    {
        return configuration.GetValue<bool?>(TelegramSettings.EnabledKey)
               ?? !string.IsNullOrWhiteSpace(configuration[TelegramSettings.BotTokenKey]);
    }

    public static IServiceCollection AddTelegramClient(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = true)
    {
        collection.AddOptions<TelegramSettings>()
            .Bind(configuration.GetSection(TelegramSettings.SectionName))
            .ValidateWithFluentValidation<TelegramSettings, TelegramSettingsValidator>()
            .ValidateOnStart();
        collection.AddSingleton<TelegramSettings>(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<TelegramSettings>>().Value;
            if (logConfig)
            {
                Console.WriteLine("Telegram:");
                Console.WriteLine($"└─ BotToken={(!string.IsNullOrEmpty(settings.BotToken) ? "***" : "not set")}");
            }

            return settings;
        });

        collection.AddSingleton<ITelegramReplier, TelegramReplier>();
        collection.AddSingleton<IAlbumNotifications>(sp => sp.GetRequiredService<ITelegramReplier>());

        collection.AddSingleton<TelegramBotClient>(sp =>
        {
            var settings = sp.GetRequiredService<TelegramSettings>();
            return new TelegramBotClient(settings.BotToken);
        });
        collection.AddSingleton<ITelegramBotClient>(sp => sp.GetRequiredService<TelegramBotClient>());

        return collection;
    }

    public static IServiceCollection AddTelegramPhotoAlbumCollector(this IServiceCollection collection,
        IConfiguration configuration)
    {
        collection.AddTelegramClient(configuration);
        collection.AddHostedService<TelegramPhotoAlbumCollector>();

        return collection;
    }
}
