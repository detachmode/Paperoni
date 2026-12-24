using System.Runtime.CompilerServices;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Paperoni.Ai;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;
using Paperoni.Telegram;
using Serilog;
using ActivityExtensions = Paperoni.Diagnostics.ActivityExtensions;

namespace Paperoni;

internal static class WorkerEntrypoint
{
    public const string ValidateScriptArg = "--validate-script";
    public const string ProcessAlbumArg = "--process-album";
    public const string PendingArg = "--pending";
    public const string RetryArg = "--retry";
    public const string ForceLlmCropArg = "--force-llm-crop";
    public const string SkipCropArg = "--skip-crop";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> RunValidateScriptAsync(string[] args)
    {
        try
        {
            var builder = Host.CreateApplicationBuilder(args);
            builder.Logging.ClearProviders();
            builder.Services.AddAiService(builder.Configuration);
            builder.Services.AddSingleton<IScriptLoader, ScriptLoader>();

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> RunProcessAlbumAsync(string[] args)
    {
        if (!TryParseProcessAlbumArgs(args, out var item, out var pendingCount))
        {
            Console.Error.WriteLine("Invalid worker arguments. Expected: --process-album <albumId> [--pending <n>] [--retry] [--force-llm-crop] [--skip-crop]");
            return 2;
        }

        var builder = Host.CreateApplicationBuilder(args);
        var smokeTestInPipeline = builder.Configuration.GetValue("SmokeTestInPipeline", false);

        builder.Services.AddDiagnostics(builder.Configuration);
        builder.Services.AddAiService(builder.Configuration);
        builder.Services.AddAlbumWorkerServices(builder.Configuration, logConfig: false);
        builder.Services.AddImageProcessing(builder.Configuration);

        if (!smokeTestInPipeline && item.MessageId > 0 && builder.Configuration.GetValue("Telegram:Enabled", true))
        {
            builder.Services.AddTelegramClient(builder.Configuration, logConfig: false);
        }
        else
        {
            builder.Services.AddSingleton<ITelegramReplier, NoOpTelegramReplier>();
        }

        var workingDir = builder.Services.AddPaperoniWorkingDirectory(builder.Configuration);

        builder.Services.AddSerilog(config =>
        {
            config
                .Enrich.FromLogContext()
                .WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss}] [{Level:u3}] [AlbumId={AlbumId}] {Message:lj}{NewLine}{Exception}")
                .WriteTo.File(
                    Path.Combine(workingDir.BasePath, "paperoni.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    outputTemplate:
                    "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] [AlbumId={AlbumId}] {Message:lj}{NewLine}{Exception}",
                    shared: true);
        });

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("Paperoni", serviceVersion: VersionInfo.Version))
            .WithTracing(tracing => tracing
                .AddSource(ActivityExtensions.Tracer.Name)
                .AddProcessor(new BatchActivityExportProcessor(
                    new TraceLogExporter(workingDir, workingDir.BasePath),
                    maxQueueSize: 2048,
                    scheduledDelayMilliseconds: 5000)));

        using var host = builder.Build();
        var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
        var albumIdAccessor = host.Services.GetRequiredService<AlbumIdAccessor>();
        var logger = host.Services.GetRequiredService<ILogger<AlbumProcessor>>();
        var runner = host.Services.GetRequiredService<InProcessAlbumWorkRunner>();

        albumIdAccessor.Id = item.MessageId;
        using var logScope = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = item.MessageId });

        var success = await runner.RunAsync(item, () => pendingCount, CancellationToken.None);

        tracerProvider.ForceFlush();
        await Log.CloseAndFlushAsync();

        return success ? 0 : 1;
    }

    private static bool TryParseProcessAlbumArgs(string[] args, out WorkItem item, out int pendingCount)
    {
        item = default!;
        pendingCount = 0;

        int? albumId = null;
        var isRetry = false;
        var forceLlmCrop = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case ProcessAlbumArg when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsedId):
                    albumId = parsedId;
                    i++;
                    break;
                case PendingArg when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsedPending):
                    pendingCount = parsedPending;
                    i++;
                    break;
                case RetryArg:
                    isRetry = true;
                    break;
                case ForceLlmCropArg:
                    forceLlmCrop = true;
                    break;
            }
        }

        if (albumId is null)
        {
            return false;
        }

        item = new WorkItem(albumId.Value, isRetry, forceLlmCrop, args.Contains(SkipCropArg));
        return true;
    }
}
