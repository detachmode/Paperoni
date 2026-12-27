using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Paperoni.IntegrationTests.Infrastructure;

internal sealed class FakeAiServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<Func<CancellationToken, Task<string>>> _replies = new();

    public FakeAiServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.MapPost("/v1/chat/completions", StreamAsync);
    }

    public ConcurrentQueue<JsonElement> Requests { get; } = new();
    public string Endpoint => _app.Urls.Single() + "/v1";

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    public Task StartAsync()
    {
        return _app.StartAsync();
    }

    public void Reply(string title, string markdownBody = "Order details")
    {
        ReplyRaw(Note(title, markdownBody));
    }

    public void ReplyRaw(string content)
    {
        _replies.Enqueue(_ => Task.FromResult(content));
    }

    public TaskCompletionSource HoldReply(string title)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _replies.Enqueue(async ct =>
        {
            await release.Task.WaitAsync(ct);
            return Note(title);
        });
        return release;
    }

    private static string Note(string title, string markdownBody = "Order details")
    {
        return JsonSerializer.Serialize(new { Title = title, Summary = "Order summary", MarkdownBody = markdownBody });
    }

    private async Task StreamAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        var request = await context.Request.ReadFromJsonAsync<JsonElement>(ct);
        Requests.Enqueue(request);
        if (!request.GetProperty("stream").GetBoolean() || !_replies.TryDequeue(out var reply))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Unexpected AI request", ct);
            return;
        }

        var content = await reply(ct);
        context.Response.ContentType = "text/event-stream";

        async Task Chunk(object delta, string? finish = null)
        {
            var json = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion.chunk",
                created = 1700000000,
                model = "local-test",
                choices = new[] { new { index = 0, delta, finish_reason = finish } }
            });
            await context.Response.WriteAsync($"data: {json}\n\n", ct);
            await context.Response.Body.FlushAsync(ct);
        }

        var middle = content.Length / 2;
        await Chunk(new { role = "assistant", content = content[..middle] });
        await Chunk(new { content = content[middle..] });
        await Chunk(new { }, "stop");
        await context.Response.WriteAsync("data: [DONE]\n\n", ct);
    }
}
