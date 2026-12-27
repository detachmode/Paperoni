using Xunit.Abstractions;

namespace Paperoni.IntegrationTests.Infrastructure;

[Binding]
public sealed class DaemonHooks(DaemonScenario state, ITestOutputHelper output)
{
    [BeforeScenario("daemon")]
    public void Prepare(ScenarioContext context)
    {
        state.App = new PaperoniFixture(output)
        {
            AiTimeoutSeconds = context.ScenarioInfo.Tags.Contains("timeout") ? 4 : 30
        };
    }

    [AfterScenario("daemon")]
    public async Task StopAsync()
    {
        await state.App.DisposeAsync();
    }
}

[Binding]
public sealed class WebHooks(WebFixture web)
{
    [BeforeScenario("web")]
    public Task StartAsync()
    {
        return web.InitializeAsync();
    }

    [AfterScenario("web")]
    public Task StopAsync()
    {
        return web.StopAsync();
    }
}
