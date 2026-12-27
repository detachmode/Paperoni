using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Paperoni.AlbumProcessing.Library;
using Paperoni.AlbumProcessing.Processing;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.AlbumProcessing.Scripting;
using Paperoni.AlbumProcessing.Storage;
using Paperoni.Contract.Validation;

namespace Paperoni.AlbumProcessing;

public static class DependencyInjection
{
    public static async Task ValidatePipelineScript(this IServiceProvider services)
    {
        var processingSettings = services.GetRequiredService<AlbumProcessingSettings>();
        await services.GetRequiredService<IScriptLoader>()
            .LoadAsync(processingSettings.ScriptFilePath!, new ScriptGlobals([], DateTime.Now));
    }

    public static IHostedService GetAlbumProcessor(this IServiceProvider services)
    {
        return services.GetServices<IHostedService>().OfType<AlbumProcessor>().Single();
    }
    public static IServiceCollection AddAlbumProcessor(this IServiceCollection collection, IConfiguration configuration)
    {
        collection.AddAlbumWorkerServices(configuration);
        collection.AddAlbumCatalogServices();
        collection.AddSingleton<IAlbumWorkRunner>(sp => sp.GetRequiredService<InProcessAlbumWorkRunner>());
        collection.TryAddSingleton(TimeProvider.System);
        collection.AddHostedService<AlbumProcessor>();
        collection.AddHostedService<WorkingDirectoryCleanup>();

        return collection;
    }

    public static IServiceCollection AddDaemonAlbumProcessor(this IServiceCollection collection,
        IConfiguration configuration)
    {
        collection.AddAlbumProcessingSettings(configuration, true);
        collection.AddAlbumCatalogServices();
        collection.AddSingleton<IAlbumWorkRunner, SubprocessAlbumWorkRunner>();
        collection.TryAddSingleton(TimeProvider.System);
        collection.AddHostedService<AlbumProcessor>();
        collection.AddHostedService<WorkingDirectoryCleanup>();

        return collection;
    }

    public static IServiceCollection AddAlbumWorkerServices(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = true)
    {
        collection.AddAlbumProcessingSettings(configuration, logConfig);
        collection.AddSingleton<IScriptLoader, ScriptLoader>();
        collection.AddSingleton<AlbumAiPipeline>();
        collection.AddSingleton<InProcessAlbumWorkRunner>();

        collection.AddKeyedSingleton<IFilePublisher, FilePublisher>(PublisherTarget.Markdown, (sp, _) =>
        {
            var settings = sp.GetRequiredService<AlbumProcessingSettings>();
            var logger = sp.GetRequiredService<ILogger<FilePublisher>>();
            return new FilePublisher(settings.EffectiveMarkdownOutputPath!, logger);
        });

        collection.AddKeyedSingleton<IFilePublisher, FilePublisher>(PublisherTarget.Pdf, (sp, _) =>
        {
            var settings = sp.GetRequiredService<AlbumProcessingSettings>();
            var logger = sp.GetRequiredService<ILogger<FilePublisher>>();
            return new FilePublisher(settings.EffectivePdfOutputPath!, logger);
        });

        return collection;
    }

    private static IServiceCollection AddAlbumCatalogServices(this IServiceCollection collection)
    {
        collection.TryAddSingleton<AlbumStore>();
        collection.TryAddSingleton<AlbumWriter>();
        collection.TryAddSingleton<PublishedLibrary>();
        collection.TryAddSingleton<AlbumCatalog>();
        return collection;
    }

    private static IServiceCollection AddAlbumProcessingSettings(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig)
    {
        collection.AddOptions<AlbumProcessingSettings>()
            .Bind(configuration.GetSection(AlbumProcessingSettings.SectionName))
            .ValidateWithFluentValidation<AlbumProcessingSettings, AlbumProcessingSettingsValidator>()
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
                Console.WriteLine($"├─ ScriptFilePath: {settings.ScriptFilePath}");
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
}
