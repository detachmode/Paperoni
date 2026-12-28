using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Paperoni.Ai;
using Paperoni.Telegram;
using Paperoni.Web;

namespace Paperoni.Tests;

public class ValidationTests
{
    [Fact]
    public void SettingsValidators_RejectInvalidOptions()
    {
        var aiConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ai:MaxPages"] = "0",
            ["Ai:Endpoint"] = "not-a-uri"
        }).Build();
        var aiServices = new ServiceCollection();
        aiServices.AddAiService(aiConfig);
        using var aiProvider = aiServices.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => aiProvider.GetRequiredService<IOptions<AiSettings>>().Value);

        var albumConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AlbumProcessing:TestMode"] = "true" }).Build();
        var albumServices = new ServiceCollection();
        albumServices.AddInProcessAlbumProcessor(albumConfig, false);
        using var albumProvider = albumServices.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            albumProvider.GetRequiredService<IOptions<AlbumProcessingSettings>>().Value);

        var telegramConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotToken"] = "" }).Build();
        var telegramServices = new ServiceCollection();
        telegramServices.AddTelegramClient(telegramConfig, false);
        using var telegramProvider = telegramServices.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            telegramProvider.GetRequiredService<IOptions<TelegramSettings>>().Value);

        var webConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Web:Port"] = "5080",
            ["Web:Address"] = "not-an-ip"
        }).Build();
        var webServices = new ServiceCollection();
        webServices.AddPaperoniWeb(webConfig);
        using var webProvider = webServices.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => webProvider.GetRequiredService<IOptions<WebSettings>>().Value);
    }
}
