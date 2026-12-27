using System.Net;
using System.Net.Http.Json;
using Paperoni.IntegrationTests.Infrastructure;
using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace Paperoni.IntegrationTests;

public class AlbumLifecycleTests(ITestOutputHelper output)
{
    [Fact]
    public async Task UploadPublishesEveryPageAndRemainsSearchableAfterRestart()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        app.Ai.Reply("Receipt");
        var id = await app.UploadAsync("red.png", "blue.png");
        await app.WaitForStatusAsync(id, "Ready");

        var request = Assert.Single(app.Ai.Requests);
        Assert.Equal("local-test", request.GetProperty("model").GetString());
        var parts = request.GetProperty("messages")[0].GetProperty("content").EnumerateArray();
        Assert.Single(parts, part => part.GetProperty("type").GetString() == "image_url");
        var pdf = await app.Client.GetByteArrayAsync($"/albums/{id}/pdf");
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(2, document.NumberOfPages);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(app.Published, "Receipt.pdf")), pdf);
        var markdown = await app.Client.GetStringAsync($"/albums/{id}/md?download=true");
        Assert.Contains("ZX871", markdown);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(app.Published, "Receipt.md")), markdown);

        await app.RestartAsync();
        await app.WaitForStatusAsync(id, "Ready");
        Assert.Equal(new[] { id }, await app.Client.GetFromJsonAsync<int[]>("/albums/search?q=ZX871"));
        Assert.Equal(pdf, await app.Client.GetByteArrayAsync($"/albums/{id}/pdf"));
        using var deleted = await app.Client.DeleteAsync($"/albums/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Directory.GetFiles(app.Published));
        Assert.False(Directory.Exists(Path.Combine(app.Work, id.ToString())));
        Assert.Empty((await app.Client.GetFromJsonAsync<object[]>("/albums"))!);
    }
}
