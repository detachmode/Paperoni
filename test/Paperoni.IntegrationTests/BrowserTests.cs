using System.Diagnostics;
using Paperoni.IntegrationTests.Infrastructure;
using Xunit.Abstractions;

namespace Paperoni.IntegrationTests;

public class BrowserTests(ITestOutputHelper output)
{
    private sealed class BrowserFactAttribute : FactAttribute
    {
        public BrowserFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAPERONI_BROWSER_CLIENT")))
            {
                Skip = "Set PAPERONI_BROWSER_CLIENT to the absolute path of src/Paperoni.Web/Client to run Chromium.";
            }
        }
    }

    [BrowserFact]
    public async Task BrowserUsesEmbeddedClientAndRealAlbumApi()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        app.Ai.Reply("Receipt");
        app.Ai.Reply("Revised receipt");

        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = Environment.GetEnvironmentVariable("PAPERONI_BROWSER_CLIENT")!,
            ArgumentList = { "node_modules/@playwright/test/cli.js", "test", "--reporter=list" },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["PAPERONI_INTEGRATION_URL"] = app.Client.BaseAddress!.AbsoluteUri;
        using var browser = Process.Start(start)!;
        var stdout = browser.StandardOutput.ReadToEndAsync();
        var stderr = browser.StandardError.ReadToEndAsync();
        try
        {
            await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.Kill(entireProcessTree: true);
            }
            output.WriteLine(await stdout);
            output.WriteLine(await stderr);
        }

        Assert.Equal(0, browser.ExitCode);
        Assert.Equal(2, app.Ai.Requests.Count);
        Assert.Empty(Directory.GetFiles(app.Published));
    }
}
