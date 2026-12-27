namespace Paperoni.Ai;

public interface IPipelineService
{
    Task<PipelineRunResult> RunAsync(
        int albumId,
        Func<DebugOutputType, string, Task>? statusCallback = null,
        CancellationToken stoppingToken = default);
}
