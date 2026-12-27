using System.Runtime.CompilerServices;
using OpenTelemetry.Trace;
using Paperoni.Ai;
using Paperoni.AlbumProcessing.Processing;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Paperoni.ImageProcessing;

namespace Paperoni.AlbumProcessing.Workers;

public static class WorkerEntrypoint
{
    public const string ValidateScriptArg = "--validate-script";
    public const string ProcessAlbumArg = "--process-album";
    public const string PendingArg = "--pending";
    public const string RetryArg = "--retry";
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
    public static async Task<int> RunProcessAlbumAsync(string[] args,
        Action<IServiceCollection, IConfiguration, int> configureNotifications)
    {
        if (!TryParseProcessAlbumArgs(args, out var item, out var pendingCount))
        {
            Console.Error.WriteLine("Invalid worker arguments. Expected: --process-album <albumId> [--pending <n>] [--retry] [--skip-crop]");
            return 2;
        }

        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddDiagnostics(builder.Configuration);
        builder.Services.AddAiService(builder.Configuration);
        builder.Services.AddAlbumWorkerServices(builder.Configuration, logConfig: false);
        builder.Services.AddImageProcessing(builder.Configuration);

        configureNotifications(builder.Services, builder.Configuration, item.MessageId);
        var workingDir = builder.Services.AddPaperoniWorkingDirectory(builder.Configuration);
        builder.Services.AddPaperoniTelemetry(workingDir);

        using var host = builder.Build();
        var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
        var albumIdAccessor = host.Services.GetRequiredService<AlbumIdAccessor>();
        var logger = host.Services.GetRequiredService<ILogger<AlbumProcessor>>();
        var runner = host.Services.GetRequiredService<InProcessAlbumWorkRunner>();

        albumIdAccessor.Id = item.MessageId;
        using var logScope = logger.BeginScope(new Dictionary<string, object> { ["AlbumId"] = item.MessageId });

        var success = await runner.RunAsync(item, () => pendingCount, CancellationToken.None);

        tracerProvider.ForceFlush();

        return success ? 0 : 1;
    }

    public static Task ValidatePipelineScriptAsync(CancellationToken cancellationToken = default) =>
        SubprocessAlbumWorkRunner.ValidatePipelineScriptAsync(cancellationToken);

    private static bool TryParseProcessAlbumArgs(string[] args, out WorkItem item, out int pendingCount)
    {
        item = default!;
        pendingCount = 0;

        int? albumId = null;
        var isRetry = false;
        var skipCrop = false;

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
                case SkipCropArg:
                    skipCrop = true;
                    break;
            }
        }

        if (albumId is null)
        {
            return false;
        }

        item = new WorkItem(albumId.Value, isRetry, skipCrop);
        return true;
    }
}
