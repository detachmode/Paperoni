// Standalone one-shot worker process invoked by the Paperoni daemon for each album (and startup
// script validation). Isolating Roslyn, OpenCV, and QuestPDF in a separate executable keeps the
// long-lived daemon free of those dependencies and lets the OS reclaim all JIT and native memory
// as soon as each job finishes.
using OpenTelemetry.Trace;
using Paperoni.Ai;
using Paperoni.Albums;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;
using Paperoni.Pdf;
using Paperoni.Telegram;
using Paperoni.Worker;
using Paperoni.Worker.Processing;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: Paperoni.Worker <validate-script | process-album <id> [--retry] [--pending N]>");
    return 1;
}

return args[0] switch
{
    "validate-script" => await RunValidateScriptAsync(args[1..]),
    "process-album" => await RunProcessAlbumAsync(args[1..]),
    _ => UnknownCommand(args[0])
};

static int UnknownCommand(string command)
{
    Console.Error.WriteLine($"Unknown worker command: {command}");
    return 1;
}

static async Task<int> RunValidateScriptAsync(string[] args)
{
    try
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders();
        builder.Services.AddPaperoniWorkingDirectory(builder.Configuration);
        builder.Services.AddAiService(builder.Configuration);
        builder.Services.AddAlbumWorker(builder.Configuration, logConfig: false);

        using var host = builder.Build();
        await host.Services.ValidatePipelineScript();
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
}

static async Task<int> RunProcessAlbumAsync(string[] args)
{
    if (args.Length == 0 || !int.TryParse(args[0], out var albumId))
    {
        Console.Error.WriteLine("Missing or invalid album ID.");
        return 1;
    }

    var isRetry = args.Contains("--retry");
    var pendingIndex = Array.IndexOf(args, "--pending");
    var pendingCount = pendingIndex >= 0 && pendingIndex + 1 < args.Length
                       && int.TryParse(args[pendingIndex + 1], out var parsedPending)
        ? parsedPending
        : 0;

    var builder = Host.CreateApplicationBuilder(args);
    var workingDir = builder.Services.AddPaperoniWorkingDirectory(builder.Configuration);
    builder.Services.AddDiagnostics(builder.Configuration);
    builder.Services.AddAiService(builder.Configuration);
    builder.Services.AddImageProcessing(builder.Configuration);
    builder.Services.AddPdf();
    builder.Services.AddAlbumWorker(builder.Configuration, logConfig: false);

    if (albumId > 0 && !builder.Configuration.GetValue<bool>(ConfigurationKeys.SmokeTestInPipeline)
                    && builder.Configuration.IsTelegramEnabled())
    {
        builder.Services.AddTelegramClient(builder.Configuration, logConfig: false);
    }
    else
    {
        builder.Services.AddSingleton<IAlbumNotifications, NoOpTelegramReplier>();
    }

    builder.Services.AddPaperoniTelemetry(workingDir);

    using var host = builder.Build();
    var albumIdAccessor = host.Services.GetRequiredService<AlbumIdAccessor>();
    var logger = host.Services.GetRequiredService<ILogger<AlbumWorkRunner>>();
    var runner = host.Services.GetRequiredService<AlbumWorkRunner>();

    albumIdAccessor.Id = albumId;
    var success = false;
    try
    {
        await Paperoni.Diagnostics.ActivityExtensions.Tracer.TraceAsync<AlbumWorkRunner>(async scope =>
        {
            scope.SetTag("isRetry", isRetry);
            using var _ = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = albumId });
            success = await runner.RunAsync(new WorkItem(albumId, isRetry), () => pendingCount, CancellationToken.None);
        });
    }
    catch (Exception ex)
    {
        logger.AlbumProcessingFailed(ex, albumId);
        success = false;
    }
    finally
    {
        albumIdAccessor.Id = null;
        host.Services.GetService<TracerProvider>()?.ForceFlush(5000);
    }

    return success ? 0 : 1;
}
