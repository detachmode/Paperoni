using System.Net;
using System.Net.Http.Json;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class AlbumSteps(DaemonScenario state)
{
    private HttpStatusCode[] _attempts = [];
    private HttpStatusCode _deletion;

    [Given("a published album named {string}")]
    public Task PublishedAsync(string title) => state.PublishAsync(title);

    [When("I upload a photo")]
    public async Task UploadAsync() => state.Id = await state.App.UploadAsync("red.png");

    [When("I upload two pages with an AI limit of one page")]
    public async Task UploadTwoAsync() => state.Id = await state.App.UploadAsync("red.png", "blue.png");

    [When("I retry the album")]
    public Task RetryAsync() => state.App.RedoAsync(state.Id);

    [When("I retry the album twice concurrently")]
    public async Task RetryTwiceAsync()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"));
        async Task<HttpStatusCode> Retry()
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(image), "files", "example-doc.png");
            using var response = await state.App.Client.PutAsync(state.Url, form);
            return response.StatusCode;
        }

        _attempts = await Task.WhenAll(Retry(), Retry());
    }

    [Then("one retry is accepted and the other conflicts")]
    public void OneRetryAccepted()
    {
        Assert.Contains(HttpStatusCode.Accepted, _attempts);
        Assert.Contains(HttpStatusCode.Conflict, _attempts);
    }

    [Then("deletion is refused while the album is processing")]
    public async Task BusyAsync()
    {
        await state.WaitAsync("Processing");
        await DeleteAsync();
        Assert.Equal(HttpStatusCode.Conflict, _deletion);
    }

    [When("I delete the album")]
    public async Task DeleteAsync()
    {
        using var response = await state.App.Client.DeleteAsync(state.Url);
        _deletion = response.StatusCode;
    }

    [Then("no working files, published files or library entries remain")]
    public async Task DeletedAsync()
    {
        Assert.Equal(HttpStatusCode.NoContent, _deletion);
        Assert.Empty(Directory.GetFiles(state.App.Published));
        Assert.False(Directory.Exists(Path.Combine(state.App.Work, state.Id.ToString())));
        Assert.Empty((await state.App.Client.GetFromJsonAsync<object[]>("/albums"))!);
    }

    [Then("searching for {string} finds only this album")]
    public async Task SearchAsync(string query)
    {
        var ids = await state.App.Client.GetFromJsonAsync<int[]>("/albums/search?q=" + Uri.EscapeDataString(query));
        Assert.Equal(new[] { state.Id }, ids);
    }

    [Then("the album becomes ready as {string}")]
    public async Task ReadyAsync(string title)
    {
        await state.WaitAsync("Ready");
        Assert.Equal(title, state.Album.GetProperty("name").GetString());
    }

    [Then("the album is marked as failed")]
    public Task FailedAsync() => state.WaitAsync("Failed");

    [Then("the album fails during the {string} step")]
    public async Task FailedStepAsync(string name)
    {
        await FailedAsync();
        var steps = state.Album.GetProperty("report").GetProperty("steps").EnumerateArray();
        var step = Assert.Single(steps, entry => entry.GetProperty("id").GetString() == name);
        Assert.Equal("failed", step.GetProperty("state").GetString());
    }
}
