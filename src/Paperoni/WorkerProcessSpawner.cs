using System.Diagnostics;
using Paperoni.Contract;

namespace Paperoni;

/// <summary>
///     Spawns the standalone <c>Paperoni.Worker</c> executable for script validation and album processing.
///     Running heavy work (Roslyn script compilation, OpenAI extraction, OpenCV, QuestPDF) in a short-lived
///     child process ensures the OS reclaims all JIT code, dynamic script assemblies, and native heaps on exit,
///     and keeps those dependencies completely out of the long-lived daemon.
/// </summary>
internal sealed class WorkerProcessSpawner(ILogger<WorkerProcessSpawner> logger)
{
    private const string WorkerName = "Paperoni.Worker";

    public static async Task ValidateScriptAsync(CancellationToken cancellationToken = default)
    {
        var exitCode = await RunAsync(["validate-script"], cancellationToken);
        if (exitCode != 0)
        {
            throw new InvalidOperationException(
                $"Pipeline script validation failed (worker exited with code {exitCode}).");
        }
    }

    public async Task<bool> ProcessAlbumAsync(
        WorkItem item,
        Func<int> getPendingCount,
        CancellationToken stoppingToken)
    {
        var args = new List<string>
        {
            "process-album",
            item.AlbumId.ToString(),
            "--pending",
            getPendingCount().ToString()
        };

        if (item.IsRetry)
        {
            args.Add("--retry");
        }

        var exitCode = await RunAsync(args, stoppingToken);
        if (exitCode != 0)
        {
            logger.LogWarning("Worker subprocess for album {AlbumId} exited with code {ExitCode}",
                item.AlbumId, exitCode);
            return false;
        }

        return true;
    }

    private static async Task<int> RunAsync(IReadOnlyList<string> workerArgs, CancellationToken cancellationToken)
    {
        var psi = CreateStartInfo(workerArgs);
        using var process = Process.Start(psi)
                            ?? throw new InvalidOperationException("Failed to start Paperoni.Worker subprocess.");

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

    private static ProcessStartInfo CreateStartInfo(IReadOnlyList<string> workerArgs)
    {
        var baseDir = AppContext.BaseDirectory;
        var nativeName = OperatingSystem.IsWindows() ? $"{WorkerName}.exe" : WorkerName;
        var nativePath = Path.Combine(baseDir, nativeName);

        ProcessStartInfo psi;
        if (File.Exists(nativePath))
        {
            psi = new ProcessStartInfo(nativePath) { UseShellExecute = false };
        }
        else
        {
            var dllPath = ResolveWorkerDll(baseDir)
                          ?? throw new FileNotFoundException(
                              $"Could not locate {nativeName} or {WorkerName}.dll in '{baseDir}'.");
            psi = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            psi.ArgumentList.Add(dllPath);
        }

        foreach (var arg in workerArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        return psi;
    }

    private static string? ResolveWorkerDll(string baseDir)
    {
        var direct = Path.Combine(baseDir, $"{WorkerName}.dll");
        if (File.Exists(direct))
        {
            return direct;
        }

        // Fallback for local "dotnet run --project src/Paperoni": look in sibling src/Paperoni.Worker/bin/<Config>/<Tfm>
        var tfmDir = new DirectoryInfo(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var configDir = tfmDir.Parent;
        var binDir = configDir?.Parent;
        var projectDir = binDir?.Parent;
        var srcDir = projectDir?.Parent;
        if (configDir is not null && srcDir is not null)
        {
            var sibling = Path.Combine(srcDir.FullName, WorkerName, "bin", configDir.Name, tfmDir.Name,
                $"{WorkerName}.dll");
            if (File.Exists(sibling))
            {
                return sibling;
            }
        }

        return null;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch
        {
        }
    }
}
