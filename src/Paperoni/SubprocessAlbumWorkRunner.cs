using System.Diagnostics;
using System.Reflection;
using Paperoni.Contract;

namespace Paperoni;

internal sealed class SubprocessAlbumWorkRunner(ILogger<SubprocessAlbumWorkRunner> logger) : IAlbumWorkRunner
{
    public async Task<bool> RunAsync(WorkItem item, Func<int> getPendingCount, CancellationToken stoppingToken)
    {
        var args = new List<string>
        {
            WorkerEntrypoint.ProcessAlbumArg,
            item.MessageId.ToString(),
            WorkerEntrypoint.PendingArg,
            getPendingCount().ToString()
        };

        if (item.IsRetry)
        {
            args.Add(WorkerEntrypoint.RetryArg);
        }

        if (item.ForceLlmCrop)
        {
            args.Add(WorkerEntrypoint.ForceLlmCropArg);
        }

        if (item.SkipCrop)
        {
            args.Add(WorkerEntrypoint.SkipCropArg);
        }

        var exitCode = await RunSelfAsync(args, stoppingToken);
        if (exitCode != 0)
        {
            logger.LogWarning("Worker subprocess for album {AlbumId} exited with code {ExitCode}",
                item.MessageId, exitCode);
            return false;
        }

        return true;
    }

    public static async Task ValidatePipelineScriptAsync(CancellationToken cancellationToken = default)
    {
        var exitCode = await RunSelfAsync([WorkerEntrypoint.ValidateScriptArg], cancellationToken);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"Pipeline script validation failed (worker exited with code {exitCode}).");
        }
    }

    private static async Task<int> RunSelfAsync(IReadOnlyList<string> workerArgs, CancellationToken cancellationToken)
    {
        var processPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("Unable to determine current executable path.");

        var psi = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false
        };

        var exeName = Path.GetFileNameWithoutExtension(processPath);
        if (exeName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var entryLocation = Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrEmpty(entryLocation))
            {
                psi.ArgumentList.Add(entryLocation);
            }
        }

        foreach (var arg in workerArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
                            ?? throw new InvalidOperationException("Failed to start Paperoni worker subprocess.");

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }
}
