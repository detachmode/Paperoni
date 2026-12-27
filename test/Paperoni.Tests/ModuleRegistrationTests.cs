using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
}
