using System.Net;
using Paperoni.IntegrationTests.Infrastructure;
using Xunit.Abstractions;

namespace Paperoni.IntegrationTests;

public class RecoveryTests(ITestOutputHelper output)
{
    [Fact]
    public async Task MalformedModelOutputTriggersCorrectionWithThePreviousAnswer()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        app.Ai.ReplyRaw("invalid-output");
        app.Ai.Reply("Corrected");

        var id = await app.UploadAsync("red.png");
        var result = await app.WaitForStatusAsync(id, "Ready");

        Assert.Equal("Corrected", result.GetProperty("name").GetString());
        Assert.Equal(2, app.Ai.Requests.Count);
        var messages = app.Ai.Requests.Last().GetProperty("messages");
        Assert.Contains(messages.EnumerateArray(), message =>
            message.GetProperty("role").GetString() == "assistant" &&
            message.GetProperty("content").ToString().Contains("invalid-output"));
        Assert.Equal("user", messages[messages.GetArrayLength() - 1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task ConcurrentRedosAcceptOnlyOneAndBlockDeletionDuringProcessing()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        app.Ai.Reply("Original");
        var id = await app.UploadAsync("red.png");
        await app.WaitForStatusAsync(id, "Ready");

        var release = app.Ai.HoldReply("Revised");
        var url = $"/albums/{id}";
        async Task<HttpStatusCode> Retry()
        {
            using var response = await app.Client.PostAsync(url + "/redo?skipCrop=true", null);
            return response.StatusCode;
        }

        var attempts = await Task.WhenAll(Retry(), Retry());
        Assert.Contains(HttpStatusCode.Accepted, attempts);
        Assert.Contains(HttpStatusCode.Conflict, attempts);
        await app.WaitForStatusAsync(id, "Processing");
        using var delete = await app.Client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);

        release.SetResult();
        var result = await app.WaitForStatusAsync(id, "Ready");
        Assert.Equal("Revised", result.GetProperty("name").GetString());
        Assert.Equal(2, app.Ai.Requests.Count);
        Assert.False(File.Exists(Path.Combine(app.Published, "Original.pdf")));
        Assert.False(File.Exists(Path.Combine(app.Published, "Original.md")));
    }

    [Fact]
    public async Task TimedOutRedoPreservesLastPublishedDocument()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync(aiTimeout: 4);
        app.Ai.Reply("Original");
        var id = await app.UploadAsync("red.png");
        await app.WaitForStatusAsync(id, "Ready");
        var pdf = await app.Client.GetByteArrayAsync($"/albums/{id}/pdf");
        var markdown = await app.Client.GetStringAsync($"/albums/{id}/md?download=true");

        app.Ai.HoldReply("Late");
        await app.RedoAsync(id);
        var result = await app.WaitForStatusAsync(id, "Failed");

        Assert.Equal(2, app.Ai.Requests.Count);
        Assert.Equal("failed", result.GetProperty("report").GetProperty("steps")[1].GetProperty("state").GetString());
        Assert.Equal(pdf, await app.Client.GetByteArrayAsync($"/albums/{id}/pdf"));
        Assert.Equal(markdown, await app.Client.GetStringAsync($"/albums/{id}/md?download=true"));
    }

    [Fact]
    public async Task UnexpectedWorkerExitDoesNotStopTheDaemonOrPreventRedo()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        // Only the child worker runs this temporary script's formatter.
        var script = await File.ReadAllTextAsync(app.Script);
        await File.AppendAllTextAsync(app.Script, "\nFormat = note => { System.Environment.Exit(73); return string.Empty; };");
        app.Ai.Reply("Interrupted");
        var id = await app.UploadAsync("red.png");
        await app.WaitForStatusAsync(id, "Failed");
        Assert.Single(app.Ai.Requests);

        await File.WriteAllTextAsync(app.Script, script);
        app.Ai.Reply("Recovered");
        await app.RedoAsync(id);
        await app.WaitForStatusAsync(id, "Ready");
        Assert.True(File.Exists(Path.Combine(app.Published, "Recovered.pdf")));
    }

    [Fact]
    public async Task InterruptedUploadSurvivesDaemonRestartAndCanBeRetried()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        app.Ai.HoldReply("Interrupted");
        var id = await app.UploadAsync("red.png");
        await app.WaitUntilAsync(() => Task.FromResult(!app.Ai.Requests.IsEmpty), "worker to reach AI");

        await app.RestartAsync();
        var album = await app.WaitForStatusAsync(id, "Incomplete");
        Assert.True(album.GetProperty("hasImages").GetBoolean());
        app.Ai.Reply("Resumed");
        await app.RedoAsync(id);
        await app.WaitForStatusAsync(id, "Ready");
        Assert.Single(Directory.GetFiles(app.Published, "*.pdf"));
    }

    [Fact]
    public async Task RedoRepairsFailedPdfPublicationAfterMarkdownWasWritten()
    {
        await using var app = new PaperoniFixture(output);
        await app.StartAsync();
        // A directory at the destination fails even on CI machines running as root.
        var pdf = Path.Combine(app.Published, "Invoice.pdf");
        Directory.CreateDirectory(pdf);
        app.Ai.Reply("Invoice");
        var id = await app.UploadAsync("red.png");
        var failed = await app.WaitForStatusAsync(id, "Failed");
        Assert.Equal("failed", failed.GetProperty("report").GetProperty("steps")[3].GetProperty("state").GetString());
        Assert.True(File.Exists(Path.Combine(app.Published, "Invoice.md")));

        Directory.Delete(pdf);
        app.Ai.Reply("Invoice");
        await app.RedoAsync(id);
        await app.WaitForStatusAsync(id, "Ready");
        Assert.Equal(await File.ReadAllBytesAsync(pdf), await app.Client.GetByteArrayAsync($"/albums/{id}/pdf"));
        Assert.Single(Directory.GetFiles(app.Published, "*.md"));
    }
}
