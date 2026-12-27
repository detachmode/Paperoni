using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "daemon")]
public sealed class DaemonRecoveryTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly PaperoniFixture _app = new(output);

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    Task IAsyncLifetime.DisposeAsync()
    {
        return DisposeAsync().AsTask();
    }

    public ValueTask DisposeAsync()
    {
        return _app.DisposeAsync();
    }

    /// <summary>
    ///     When the LLM returns non-JSON output, the revision loop must send the malformed
    ///     assistant reply back with a user correction prompt so the model can self-correct.
    /// </summary>
    [Fact]
    public async Task MalformedAiOutputTriggersRevisionWithPreviousResponse()
    {
        _app.Ai.ReplyRaw("invalid-output");
        _app.Ai.Reply("Corrected");

        var id = await _app.UploadAsync("red.png");
        var album = await _app.WaitForStatusAsync(id, "Ready");

        Assert.Equal("Corrected", album.GetProperty("name").GetString());
        Assert.Equal(2, _app.Ai.Requests.Count);

        var messages = _app.Ai.Requests.Last().GetProperty("messages");
        Assert.Contains(messages.EnumerateArray(), message =>
            message.GetProperty("role").GetString() == "assistant" &&
            message.GetProperty("content").ToString().Contains("invalid-output"));
        Assert.Equal("user", messages[messages.GetArrayLength() - 1].GetProperty("role").GetString());
    }

    /// <summary>
    ///     If publishing the PDF fails after Markdown was already written (simulated by a
    ///     directory colliding with the target PDF path), retrying once the obstruction is
    ///     cleared must publish both files without leaving duplicate Markdown.
    /// </summary>
    [Fact]
    public async Task PartialPublishFailureIsRepairedOnRetry()
    {
        var pdfObstruction = Path.Combine(_app.Published, "Invoice.pdf");
        var markdownPath = Path.Combine(_app.Published, "Invoice.md");
        Directory.CreateDirectory(pdfObstruction);

        _app.Ai.Reply("Invoice");
        var id = await _app.UploadAsync("red.png");
        var failed = await _app.WaitForStatusAsync(id, "Failed");

        var steps = failed.GetProperty("report").GetProperty("steps").EnumerateArray();
        var publishStep = Assert.Single(steps, entry => entry.GetProperty("id").GetString() == "publish");
        Assert.Equal("failed", publishStep.GetProperty("state").GetString());
        Assert.True(File.Exists(markdownPath));

        Directory.Delete(pdfObstruction);
        _app.Ai.Reply("Invoice");
        await _app.RedoAsync(id);
        var ready = await _app.WaitForStatusAsync(id, "Ready");

        Assert.Equal("Invoice", ready.GetProperty("name").GetString());
        var publishedPdf = await File.ReadAllBytesAsync(pdfObstruction);
        using (var pdf = PdfDocument.Open(publishedPdf))
        {
            Assert.Equal(1, pdf.NumberOfPages);
        }

        Assert.Equal(publishedPdf, await _app.Client.GetByteArrayAsync($"/albums/{id}/pdf"));
        Assert.Single(Directory.GetFiles(_app.Published, "*.md"));
    }

    /// <summary>
    ///     If the isolated worker subprocess crashes mid-job (simulated by Environment.Exit
    ///     inside the pipeline script), the daemon must mark the album as failed rather than
    ///     hanging, and a subsequent retry must succeed once the script is restored.
    /// </summary>
    [Fact]
    public async Task WorkerSubprocessCrashIsReportedAsFailedAndCanBeRetried()
    {
        var originalScript = await File.ReadAllTextAsync(_app.Script);
        await File.AppendAllTextAsync(_app.Script,
            "\nFormat = note => { System.Environment.Exit(73); return string.Empty; };");

        _app.Ai.Reply("Interrupted");
        var id = await _app.UploadAsync("red.png");
        await _app.WaitForStatusAsync(id, "Failed");
        Assert.Single(_app.Ai.Requests);

        await File.WriteAllTextAsync(_app.Script, originalScript);
        _app.Ai.Reply("Recovered");
        await _app.RedoAsync(id);
        var ready = await _app.WaitForStatusAsync(id, "Ready");

        Assert.Equal("Recovered", ready.GetProperty("name").GetString());
        var publishedPdf = await File.ReadAllBytesAsync(Path.Combine(_app.Published, "Recovered.pdf"));
        using (var pdf = PdfDocument.Open(publishedPdf))
        {
            Assert.Equal(1, pdf.NumberOfPages);
        }

        Assert.Equal(publishedPdf, await _app.Client.GetByteArrayAsync($"/albums/{id}/pdf"));
    }
}
