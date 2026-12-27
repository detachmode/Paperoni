using System.Net;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class AccessSteps(WebFixture web)
{
    private HttpStatusCode _status;

    private async Task<HttpStatusCode> UploadTextAsync()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("not an image"), "files", "photo.png");
        using var response = await web.Client.PostAsync("/albums", form);
        return response.StatusCode;
    }

    [Given("a browser without the Paperoni request header")]
    public void ClearHeader()
    {
        web.Client.DefaultRequestHeaders.Clear();
    }

    [Then("the configured IP and hostname can load the dashboard")]
    public async Task AllowedAsync()
    {
        web.Client.DefaultRequestHeaders.Host = "192.168.0.50:5081";
        Assert.Equal(HttpStatusCode.OK, (await web.Client.GetAsync("/")).StatusCode);
        web.Client.DefaultRequestHeaders.Host = "Paperoni.example.test:5081";
        Assert.Equal(HttpStatusCode.OK, (await web.Client.GetAsync("/")).StatusCode);
    }

    [Then("the allowed host cannot submit an upload without the header")]
    public async Task NoHeaderAsync()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await web.Client.PostAsync("/albums", null)).StatusCode);
    }

    [Then("a hostname with an extra suffix is forbidden")]
    public async Task SuffixAsync()
    {
        web.Client.DefaultRequestHeaders.Host = "paperoni.example.test.invalid:5081";
        Assert.Equal(HttpStatusCode.Forbidden, (await web.Client.GetAsync("/")).StatusCode);
    }

    [When("I upload text disguised as an image")]
    public async Task UploadAsync()
    {
        _status = await UploadTextAsync();
    }

    [Then("the request is rejected as invalid")]
    public void Invalid()
    {
        Assert.Equal(HttpStatusCode.BadRequest, _status);
    }

    [Then("previews and retries for a missing album return not found")]
    public async Task MissingAsync()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync("/albums/999/pdf")).StatusCode);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(await WebFixture.ImageAsync()), "files", "one.png");
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.PutAsync("/albums/999", form)).StatusCode);
    }

    [Then("cross-site uploads and library requests are forbidden")]
    public async Task ForbiddenAsync()
    {
        web.Client.DefaultRequestHeaders.Clear();
        Assert.Equal(HttpStatusCode.Forbidden, await UploadTextAsync());
        web.Client.DefaultRequestHeaders.Host = "example.org";
        Assert.Equal(HttpStatusCode.Forbidden, (await web.Client.GetAsync("/albums")).StatusCode);
    }

    [Then("the working directory is empty")]
    public void Empty()
    {
        Assert.Empty(web.Root.GetFileSystemInfos());
    }
}
