using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Paperoni.Contract;
using Serilog;

namespace Paperoni.Diagnostics;

public static class Telemetry
{
    public static void AddPaperoniTelemetry(this IServiceCollection services, WorkingDirectory workingDir)
    {
        services.AddSerilog((sp, config) =>
        {
            var logDir = sp.GetService<DiagnosticsSettings>()?.LogPath;
            if (string.IsNullOrWhiteSpace(logDir))
            {
                logDir = workingDir.BasePath;
            }

            config
                .Enrich.FromLogContext()
                .WriteTo.Console(
                    outputTemplate:
                    "[{Timestamp:HH:mm:ss}] [{Level:u3}] [AlbumId={AlbumId}] {Message:lj}{NewLine}{Exception}")
                .WriteTo.File(
                    Path.Combine(logDir, "paperoni.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    outputTemplate:
                    "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] [AlbumId={AlbumId}] {Message:lj}{NewLine}{Exception}",
                    shared: true)
                .WriteTo.Sink(new AlbumLogSink(workingDir));
        });

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("Paperoni", serviceVersion: VersionInfo.Version))
            .WithTracing(tracing => tracing
                .AddSource(ActivityExtensions.Tracer.Name)
                .AddProcessor(new BatchActivityExportProcessor(
                    new TraceLogExporter(workingDir, workingDir.BasePath),
                    2048,
                    5000)));
    }
}
