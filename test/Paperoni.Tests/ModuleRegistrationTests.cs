using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Paperoni.Contract;
using Paperoni.Telegram;
using Paperoni.Web;

namespace Paperoni.Tests;

public class ModuleRegistrationTests
{
    [Theory]
    [InlineData("Web:Port", "0")]
    [InlineData("SmokeTestInPipeline", "true")]
    public void DisabledWebDoesNotRegisterAListener(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config[key] = value;
        var services = new ServiceCollection();

        services.AddPaperoniWeb(config);

        Assert.DoesNotContain(services, service => service.ServiceType == typeof(IHostedService));
    }

    [Theory]
    [InlineData(-42, true, false)]
    [InlineData(42, false, false)]
    [InlineData(42, true, true)]
    public void WorkerCanProcessAlbumsWithoutATelegramClient(int id, bool enabled, bool smokeTest)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Telegram:Enabled"] = enabled.ToString();
        config["SmokeTestInPipeline"] = smokeTest.ToString();
        var services = new ServiceCollection();

        services.AddWorkerNotifications(config, id);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<NoOpTelegramReplier>(provider.GetRequiredService<IAlbumNotifications>());
        Assert.Null(provider.GetService<ITelegramReplier>());
    }
}
