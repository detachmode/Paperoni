using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Scripting;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Serilog;
using Serilog.Extensions.Logging;

namespace Paperoni.Tests;

public class LogRetrieverTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("paperoni-log-retriever-");

    public void Dispose()
    {
        if (_root.Exists)
        {
            _root.Delete(true);
        }
    }

    private (WorkingDirectory WorkingDirectory, ILogRetriever Retriever) CreateRetriever()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PaperoniWorkingDirectory"] = _root.FullName,
                ["Diagnostics:LogPath"] = _root.FullName
            })
            .Build();

        var workingDirectory = new WorkingDirectory { PaperoniWorkingDirectory = _root.FullName };
        var services = new ServiceCollection();
        services.AddSingleton(workingDirectory);
        services.AddDiagnostics(config);
        var retriever = services.BuildServiceProvider().GetRequiredService<ILogRetriever>();
        return (workingDirectory, retriever);
    }

    [Fact]
    public void AlbumLogSink_RoutesLogsPerAlbumDirectory_WithoutCrossAlbumLeakage()
    {
        var (workingDirectory, retriever) = CreateRetriever();
        workingDirectory.RequireWorkingDirectory(2);
        workingDirectory.RequireWorkingDirectory(20);
        workingDirectory.RequireWorkingDirectory(1000);

        using var logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Sink(new AlbumLogSink(workingDirectory))
            .CreateLogger();

        logger.ForContext("AlbumId", 1000).Information("⬇️ Downloaded 1002.jpg (151438 bytes)");
        logger.ForContext("AlbumId", 20).Information("📥 Enqueued album {AlbumId}", 20);
        logger.ForContext("AlbumId", 2).Debug("debug line should be skipped");
        logger.ForContext("AlbumId", 2).Information("📥 Processing started (retry: false)");
        logger.Information("📥 Enqueued album {AlbumId} (retry: false), depth: 1", 2);
        logger.Information("Unrelated system message mentioning album 2");

        var content = retriever.GetLogContent(2);

        Assert.Contains("Processing started (retry: false)", content);
        Assert.Contains("Enqueued album 2 (retry: false), depth: 1", content);
        Assert.DoesNotContain("debug line should be skipped", content);
        Assert.DoesNotContain("1002.jpg", content);
        Assert.DoesNotContain("album 20", content);
        Assert.DoesNotContain("Unrelated system message", content);
    }

    [Fact]
    public void AlbumLogSink_DoesNotRecreateDeletedAlbumDirectory()
    {
        var (workingDirectory, _) = CreateRetriever();

        using var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(new AlbumLogSink(workingDirectory))
            .CreateLogger();

        logger.Information("🧹 Deleted working directory for album {AlbumId}", 99);

        Assert.False(Directory.Exists(workingDirectory.GetAlbumDirectory(99)));
    }

    [Fact]
    public void GetLogContent_KeepsMultilineLogEntriesAttachedInOrder()
    {
        var (workingDirectory, retriever) = CreateRetriever();
        var albumDir = workingDirectory.RequireWorkingDirectory(5);
        File.WriteAllLines(Path.Combine(albumDir, AlbumFiles.AlbumLog),
        [
            "[2026-12-27 23:04:48.239] [INF] {",
            "  \"Title\": \"Test\"",
            "}",
            "[2026-12-27 23:04:48.527] [INF] ✅ Processing complete"
        ]);

        var content = retriever.GetLogContent(5);

        var openBrace = content.IndexOf("[INF] {", StringComparison.Ordinal);
        var titleLine = content.IndexOf("\"Title\": \"Test\"", StringComparison.Ordinal);
        var closeBrace = content.IndexOf("\n}\n", StringComparison.Ordinal);
        var completeLine = content.IndexOf("✅ Processing complete", StringComparison.Ordinal);

        Assert.True(openBrace >= 0 && titleLine > openBrace && closeBrace > titleLine && completeLine > closeBrace,
            $"Multi-line log entry was scrambled:\n{content}");
    }

    [Fact]
    public async Task PipelineScript_LogStatements_AreWrittenToAlbumLogAndRetrievedInOrder()
    {
        var (workingDirectory, retriever) = CreateRetriever();
        var albumDir = workingDirectory.RequireWorkingDirectory(7);

        var scriptPath = Path.Combine(_root.FullName, "loggingPipeline.csx");
        await File.WriteAllTextAsync(scriptPath, """
            record Doc(string Title, int Pages);
            Type Schema = typeof(Doc);
            string Prompt = "Extract";
            string GetFilename(Doc doc)
            {
                Log("Running GetFilename");
                Log(doc);
                return doc.Title;
            }
            string Format(Doc doc) => doc.Title;
            """);

        using var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.Sink(new AlbumLogSink(workingDirectory))
            .CreateLogger();
        using var loggerFactory = new SerilogLoggerFactory(serilogLogger);

        var loader = new ScriptLoader(loggerFactory);
        var script = await loader.LoadAsync(scriptPath, new ScriptGlobals([], DateTime.UtcNow));
        var doc = Activator.CreateInstance(script.Schema, "Invoice", 2)!;

        var albumIdAccessor = new AlbumIdAccessor { Id = 7 };
        try
        {
            var filename = script.InvokeGetFilename(doc);
            Assert.Equal("Invoice", filename);
        }
        finally
        {
            albumIdAccessor.Id = null;
        }

        Assert.True(File.Exists(Path.Combine(albumDir, AlbumFiles.AlbumLog)));

        var content = retriever.GetLogContent(7);
        var stepIdx = content.IndexOf("Running GetFilename", StringComparison.Ordinal);
        var titleIdx = content.IndexOf("\"Title\": \"Invoice\"", StringComparison.Ordinal);
        var pagesIdx = content.IndexOf("\"Pages\": 2", StringComparison.Ordinal);

        Assert.True(stepIdx >= 0 && titleIdx > stepIdx && pagesIdx > titleIdx,
            $"Expected script Log() output in order:\n{content}");
    }
}
