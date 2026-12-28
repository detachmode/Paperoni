using Paperoni.Albums;
using Paperoni.Contract;
using Paperoni.Worker.Processing;
using Paperoni.Worker.Publishing;
using Paperoni.Worker.Scripting;

namespace Paperoni.Worker;

/// <summary>
///     DI registrations for heavy album processing (Roslyn scripting, AI extraction, PDF generation, and publishing).
///     Use <see cref="AddAlbumWorker" /> in the standalone worker process, or <see cref="AddInProcessAlbumProcessor" />
///     in tests that run the queue and worker in the same process.
/// </summary>
public static class DependencyInjection
{
    public static async Task ValidatePipelineScript(this IServiceProvider services)
    {
        var processingSettings = services.GetRequiredService<AlbumProcessingSettings>();
        await services.GetRequiredService<IScriptLoader>()
            .LoadAsync(processingSettings.ScriptFilePath!, new ScriptGlobals([], DateTime.Now));
    }

    public static IServiceCollection AddAlbumWorker(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = false)
    {
        collection.AddPaperoniAlbums(configuration, logConfig);
        collection.AddSingleton<IScriptLoader, ScriptLoader>();
        collection.AddSingleton<AlbumAiPipeline>();
        collection.AddSingleton<AlbumWorkRunner>();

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

    public static IServiceCollection AddInProcessAlbumProcessor(this IServiceCollection collection,
        IConfiguration configuration, bool logConfig = true)
    {
        collection.AddAlbumWorker(configuration, logConfig);
        collection.AddAlbumQueueProcessor(configuration,
            sp => sp.GetRequiredService<AlbumWorkRunner>().RunAsync,
            logConfig);
        return collection;
    }
}
