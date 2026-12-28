using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Paperoni.Albums.Library;
using Paperoni.Albums.Storage;
using Paperoni.Contract;
using Paperoni.Contract.Validation;

namespace Paperoni.Albums;

/// <summary>
///     Executes a single queued album. In production the daemon wires <c>WorkerProcessSpawner.ProcessAlbumAsync</c>
///     so work runs in an isolated child process; in-process tests wire <c>AlbumWorkRunner.RunAsync</c> directly.
/// </summary>
public delegate Task<bool> AlbumExecutor(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken);

/// <summary>
///     DI registrations for the lightweight shared album library (storage, catalog, queue consumer, and
///     <c>pdftoppm</c> thumbnails). Kept separate from <c>Paperoni.Worker</c> so the daemon and web server
///     never take a dependency on Roslyn or QuestPDF.
/// </summary>
public static class DependencyInjection
{
    public static IHostedService GetAlbumProcessor(this IServiceProvider services)
    {
        return services.GetServices<IHostedService>().OfType<AlbumProcessor>().Single();
    }

    public static IServiceCollection AddPaperoniAlbums(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = true)
    {
        collection.AddOptions<AlbumProcessingSettings>()
            .Bind(configuration.GetSection(AlbumProcessingSettings.SectionName))
            .ValidateWithFluentValidation<AlbumProcessingSettings, AlbumProcessingSettingsValidator>()
            .ValidateOnStart();

        collection.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AlbumProcessingSettings>>();
            var settings = options.Value;
            if (logConfig)
            {
                Console.WriteLine("AlbumProcessing:");
                Console.WriteLine($"├─ MarkdownOutputPath: {settings.MarkdownOutputPath}");
                Console.WriteLine($"├─ PdfOutputPath: {settings.PdfOutputPath}");
                Console.WriteLine($"├─ WorkingDirectoryRetentionDays: {settings.WorkingDirectoryRetentionDays}");
                Console.WriteLine($"├─ ScriptFilePath: {settings.ScriptFilePath}");
                Console.WriteLine($"└─ TestMode: {settings.TestMode}");
                if (settings.TestMode)
                {
                    Console.WriteLine($"   └─ TestModeOutputPath:{settings.TestModeOutputPath}");
                }
            }

            return settings;
        });

        collection.TryAddSingleton<AlbumStore>();
        collection.TryAddSingleton<AlbumWriter>();
        collection.TryAddSingleton<PublishedLibrary>();
        collection.TryAddSingleton<AlbumCatalog>();
        collection.TryAddSingleton<PdfThumbnailRenderer>();
        collection.TryAddSingleton(TimeProvider.System);
        return collection;
    }

    public static IServiceCollection AddAlbumQueueProcessor(this IServiceCollection collection,
        IConfiguration configuration, Func<IServiceProvider, AlbumExecutor> executorFactory, bool logConfig = true)
    {
        collection.AddPaperoniAlbums(configuration, logConfig);
        collection.AddSingleton(executorFactory);
        collection.AddHostedService<AlbumProcessor>();
        collection.AddHostedService<WorkingDirectoryCleanup>();
        return collection;
    }
}
