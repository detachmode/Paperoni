using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class WebRetrySteps(WebFixture web)
{
    private string? _html;

    [Given("a retained Telegram album with unsafe Markdown")]
    public async Task RetainedAsync()
    {
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new MetaData { MessageId = 42, ChatId = 123, AlbumMessageIds = [42] });
        await directory.WriteData(42, new PipelineResult("Letter", []));
        var path = directory.RequireWorkingDirectory(42);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Images", "example-doc.png"), Path.Combine(path, "42.png"));
        await web.Services.GetRequiredService<IPdfCreator>().CreatePdf(42);
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.md"),
            "# Letter\n<script>alert(1)</script>\n![photo](https://example.org/pixel)\n[link](javascript:alert(1))");
        await web.WaitForStatusAsync(42, "Ready");
    }

    [When("I preview the retained note")]
    public async Task PreviewAsync()
    {
        var preview = await web.Client.GetFromJsonAsync<JsonElement>("/albums/42/md");
        _html = preview.GetProperty("html").GetString();
    }

    [Then("the heading remains without scripts, external images or links")]
    public void Safe()
    {
        Assert.Contains("<h1>Letter</h1>", _html);
        Assert.DoesNotContain("<script", _html);
        Assert.DoesNotContain("<img", _html);
        Assert.DoesNotContain("href=", _html);
    }

    [Then("a full-page retry queues the original Telegram album")]
    public async Task TelegramRetryAsync()
    {
        Assert.Equal(HttpStatusCode.Accepted, (await web.Client.PostAsync("/albums/42/redo?skipCrop=true", null)).StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var item = await web.Services.GetRequiredService<AlbumQueue>().Dequeue(timeout.Token);
        Assert.Equal(new WorkItem(42, true, SkipCrop: true), item);
    }

    [Given("a processed single-photo upload")]
    public async Task ProcessedAsync()
    {
        var image = await WebFixture.ImageAsync();
        using var initial = new MultipartFormDataContent();
        initial.Add(new ByteArrayContent(image), "files", "one.png");
        initial.Add(new StringContent("Original caption"), "caption");
        await web.UploadAsync(initial);
        await web.StartProcessorAsync();
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [When("I replace it with 21 photos, rotate the first and change the caption")]
    public async Task ReplaceAsync()
    {
        var image = await WebFixture.ImageAsync();
        using var redoForm = new MultipartFormDataContent();
        redoForm.Add(new ByteArrayContent(image), "files", "page1.png");
        var extra = await WebFixture.ImageAsync("blue.png");
        for (var page = 2; page <= 21; page++)
        {
            redoForm.Add(new ByteArrayContent(extra), "files", $"page{page}.png");
        }

        redoForm.Add(new StringContent("on"), "skipCrop");
        redoForm.Add(new StringContent("90"), "rotate0");
        redoForm.Add(new StringContent("Updated redo caption"), "caption");
        using var redoResponse = await web.Client.PostAsync($"/albums/{web.AlbumId}/redo", redoForm);
        Assert.Equal(HttpStatusCode.Accepted, redoResponse.StatusCode);
        await web.WaitForStatusAsync(web.AlbumId, "Ready");
    }

    [Then("the updated album has the new caption and page count with only two photos sent to AI")]
    public async Task UpdatedAsync()
    {
        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        var updated = albums.Single(a => a.GetProperty("id").GetInt32() == web.AlbumId);
        Assert.Equal("Updated redo caption", updated.GetProperty("caption").GetString());
        Assert.Equal(21, updated.GetProperty("photoCount").GetInt32());
        Assert.Equal(2, web.Ai.LastImages.Length);
        Assert.NotEqual(await WebFixture.ImageAsync(), web.Ai.LastImages[0].Data.ToArray());
    }
}
