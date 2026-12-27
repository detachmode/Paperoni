using System.Text.Json;

namespace Paperoni.IntegrationTests.Infrastructure;

public sealed class DaemonScenario
{
    internal PaperoniFixture App { get; set; } = null!;
    internal int Id { get; set; }
    internal JsonElement Album { get; private set; }
    internal string Url => $"/albums/{Id}";

    internal async Task WaitAsync(string status) => Album = await App.WaitForStatusAsync(Id, status);

    internal async Task PublishAsync(string title)
    {
        App.Ai.Reply(title);
        Id = await App.UploadAsync("red.png");
        await WaitAsync("Ready");
        Assert.Equal(title, Album.GetProperty("name").GetString());
    }
}
