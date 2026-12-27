using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;

namespace Paperoni.Diagnostics;

internal sealed class MetricsServerService(
    Func<string, string> formatMetrics,
    WorkingDirectory workingDirectory,
    IConfiguration configuration,
    ILogger<MetricsServerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var port = configuration.GetValue("Metrics:Port", 9101);
        if (port <= 0)
        {
            return;
        }

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://+:{port}/");
        try
        {
            listener.Start();
            logger.LogInformation("Prometheus metrics endpoint listening on port {Port} (/metrics)", port);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not start Prometheus metrics listener on port {Port}", port);
            return;
        }

        using var reg = stoppingToken.Register(() =>
        {
            try { listener.Stop(); }
            catch { /* shutting down */ }
        });

        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (HttpListenerException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error accepting metrics HTTP request");
                continue;
            }

            try
            {
                if (ctx.Request.Url?.AbsolutePath == "/metrics")
                {
                    var body = formatMetrics(workingDirectory.BasePath);
                    var bytes = Encoding.UTF8.GetBytes(body);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/plain; version=0.0.4; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes, stoppingToken);
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Error serving /metrics response");
            }
            finally
            {
                try { ctx.Response.Close(); }
                catch { /* ignore */ }
            }
        }
    }
}
