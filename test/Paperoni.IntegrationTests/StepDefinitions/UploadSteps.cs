using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.Contract;
using UglyToad.PdfPig;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class UploadSteps(WebFixture web)
{
    private HttpStatusCode _status;

    [When("I upload a 21-page album larger than 30 MB")]
    public async Task LargeAsync()
    {
        var first = await WebFixture.ImageAsync("red.png");
        var second = await WebFixture.ImageAsync("blue.png");
        var extra = new byte[1_600_000];
        first.CopyTo(extra, 0); // Pad the remaining images to exceed the former 30 MB album limit.
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(first), "files", "z.png");
        form.Add(new ByteArrayContent(second), "files", "a.png");
        for (var i = 2; i < 21; i++)
        {
            form.Add(new ByteArrayContent(extra), "files", "page.png");
        }

        await web.UploadAsync(form);
    }

    [Then("the AI receives only the first two photos in upload order")]
    public async Task FirstPagesAsync()
    {
        var first = await WebFixture.ImageAsync("red.png");
        var second = await WebFixture.ImageAsync("blue.png");
        Assert.Collection(web.Ai.LastImages,
            page => Assert.Equal(first, page.Data.ToArray()),
            page => Assert.Equal(second, page.Data.ToArray()));
    }

    [Then("the PDF contains all 21 pages")]
    public async Task PagesAsync()
    {
        using var pdf = PdfDocument.Open(await web.Client.GetByteArrayAsync($"/albums/{web.AlbumId}/pdf"));
        Assert.Equal(21, pdf.NumberOfPages);
    }

    [When("I upload a photo with keep original enabled")]
    public async Task KeepAsync()
    {
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new StringContent("true"), "keepOriginal");
        await web.UploadAsync(form);
    }

    [Then("the saved metadata and the dashboard both report keep original")]
    public async Task KeptAsync()
    {
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        var metadata = await directory.GetData<MetaData>(web.AlbumId);
        Assert.NotNull(metadata);
        Assert.True(metadata.KeepOriginal);

        var albums = await web.Client.GetFromJsonAsync<JsonElement[]>("/albums");
        Assert.NotNull(albums);
        Assert.True(albums.Single(a => a.GetProperty("id").GetInt32() == web.AlbumId).GetProperty("keepOriginal").GetBoolean());
    }

    [When("I submit a photo with {word} corners")]
    public async Task CornersAsync(string selection)
    {
        var corners = selection switch
        {
            "malformed" => "invalid",
            "empty" => "[]",
            "self-intersecting" => """[{"x":0,"y":0},{"x":1,"y":1},{"x":0,"y":1},{"x":1,"y":0}]""",
            "out-of-bounds" => """[{"x":-1,"y":0},{"x":1,"y":0},{"x":1,"y":1},{"x":0,"y":1}]""",
            _ => throw new ArgumentOutOfRangeException(nameof(selection))
        };
        using var form = new MultipartFormDataContent();
        var image = await WebFixture.ImageAsync();
        form.Add(new ByteArrayContent(image), "files", "one.png");
        form.Add(new StringContent(corners), "corners0");
        using var response = await web.Client.PostAsync("/albums", form);
        _status = response.StatusCode;
    }

    [When("I submit an invalid upload with (.*)")]
    public async Task InvalidUploadAsync(string reason)
    {
        using var form = new MultipartFormDataContent();
        switch (reason)
        {
            case "no photos":
                form.Add(new StringContent("Caption without files"), "caption");
                break;
            case "an oversize caption":
                form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
                form.Add(new StringContent(new string('a', 2001)), "caption");
                break;
            case "an invalid image":
                form.Add(new ByteArrayContent([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), "files", "fake.png");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(reason));
        }

        using var response = await web.Client.PostAsync("/albums", form);
        _status = response.StatusCode;
    }

    [Then("the upload is rejected without queuing or retaining photos")]
    public void Rejected()
    {
        Assert.Equal(HttpStatusCode.BadRequest, _status);
        Assert.Equal(0, web.Services.GetRequiredService<AlbumQueue>().PendingCount);
        Assert.Empty(web.Root.GetFileSystemInfos());
    }
}
