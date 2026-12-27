using Microsoft.Extensions.Options;
using Paperoni.Ai;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Processing;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Diagnostics;

namespace Paperoni.AlbumProcessing;

public static class DependencyInjection
{
    public static IServiceCollection AddAlbumProcessor(this IServiceCollection collection, IConfiguration configuration)
    {
        collection.AddAlbumWorkerServices(configuration);
        collection.AddSingleton<IAlbumWorkRunner>(sp => sp.GetRequiredService<InProcessAlbumWorkRunner>());
        collection.AddHostedService<AlbumProcessor>();
        collection.AddHostedService<WorkingDirectoryCleanup>();

        return collection;
    }

    public static IServiceCollection AddDaemonAlbumProcessor(this IServiceCollection collection,
        IConfiguration configuration)
    {
        collection.AddAlbumProcessingSettings(configuration, logConfig: true);
        collection.AddMetricsServer(LlmUsageLedger.FormatPrometheus);
        collection.AddSingleton<IAlbumWorkRunner, SubprocessAlbumWorkRunner>();
        collection.AddHostedService<AlbumProcessor>();
        collection.AddHostedService<WorkingDirectoryCleanup>();

        return collection;
    }

    public static IServiceCollection AddAlbumWorkerServices(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = true)
    {
        collection.AddAlbumProcessingSettings(configuration, logConfig);
        collection.AddSingleton<IScriptLoader, ScriptLoader>();
        collection.AddSingleton<InProcessAlbumWorkRunner>();

        collection.AddKeyedSingleton<IFilePublisher, FilePublisher>(PublisherTarget.Markdown, (sp, _) =>
        {
            var settings = sp.GetRequiredService<AlbumProcessingSettings>();
            var logger = sp.GetRequiredService<ILogger<FilePublisher>>();
            var outputPath = ResolveOutputPath(settings, settings.MarkdownOutputPath);
            return new FilePublisher(outputPath, logger);
        });

        collection.AddKeyedSingleton<IFilePublisher, FilePublisher>(PublisherTarget.Pdf, (sp, _) =>
        {
            var settings = sp.GetRequiredService<AlbumProcessingSettings>();
            var logger = sp.GetRequiredService<ILogger<FilePublisher>>();
            var outputPath = ResolveOutputPath(settings, settings.PdfOutputPath);
            return new FilePublisher(outputPath, logger);
        });

        return collection;
    }

    private static IServiceCollection AddAlbumProcessingSettings(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig)
    {
        collection.AddSingleton<AlbumStore>();
        collection.AddSingleton<PublishedLibrary>();
        collection.AddOptions<AlbumProcessingSettings>()
            .Bind(configuration.GetSection("AlbumProcessing"))
            .Validate(settings => !settings.TestMode || !string.IsNullOrWhiteSpace(settings.TestModeOutputPath),
                "AlbumProcessing:TestModeOutputPath is required when AlbumProcessing:TestMode is true")
            .Validate(settings => !string.IsNullOrWhiteSpace(settings.MarkdownOutputPath),
                "AlbumProcessing:MarkdownOutputPath is required")
            .Validate(settings => !string.IsNullOrWhiteSpace(settings.PdfOutputPath),
                "AlbumProcessing:PdfOutputPath is required")
            .ValidateOnStart();

        collection.AddSingleton<AlbumProcessingSettings>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AlbumProcessingSettings>>();
            var settings = options.Value;
            if (logConfig)
            {
                Console.WriteLine("AlbumProcessing:");
                Console.WriteLine($"├─ MarkdownOutputPath: {settings.MarkdownOutputPath}");
                Console.WriteLine($"├─ PdfOutputPath: {settings.PdfOutputPath}");
                Console.WriteLine($"├─ WorkingDirectoryRetentionDays: {settings.WorkingDirectoryRetentionDays}");
                Console.WriteLine($"└─ TestMode: {settings.TestMode}");
                if (settings.TestMode)
                {
                    Console.WriteLine($"   └─ TestModeOutputPath:{settings.TestModeOutputPath}");
                }
            }

            return settings;
        });

        return collection;
    }

    private static string ResolveOutputPath(AlbumProcessingSettings settings, string? normalPath)
    {
        if (settings.TestMode)
        {
            return settings.TestModeOutputPath!;
        }

        return normalPath!;
    }
}
