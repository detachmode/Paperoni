using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;

namespace Paperoni.ImageProcessing;

public sealed class PdfThumbnailRenderer(WorkingDirectory directory, ILogger<PdfThumbnailRenderer> logger)
{
    // Keep PDF decoding outside the daemon and bound concurrent renderer memory.
    private readonly SemaphoreSlim _renderer = new(1);

    public async Task<string?> RenderFirstPageAsync(FileInfo pdf, CancellationToken ct)
    {
        if (!pdf.Exists)
        {
            return null;
        }

        var cache = Path.Combine(Path.GetFullPath(directory.BasePath), ".pdf-thumbnails");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pdf.FullName)));
        var path = Path.Combine(cache, key + ".jpg");
        var updated = pdf.LastWriteTimeUtc;
        if (IsFreshCache(path, updated))
        {
            return path;
        }

        await _renderer.WaitAsync(ct);
        var prefix = Path.Combine(cache, Guid.NewGuid().ToString("N"));
        var temp = prefix + ".jpg";
        try
        {
            if (IsFreshCache(path, updated))
            {
                return path;
            }

            Directory.CreateDirectory(cache);
            using var process = Process.Start(new ProcessStartInfo("pdftoppm")
            {
                UseShellExecute = false,
                ArgumentList =
                {
                    "-q",
                    "-f",
                    "1",
                    "-l",
                    "1",
                    "-singlefile",
                    "-scale-to",
                    "720",
                    "-jpeg",
                    pdf.FullName,
                    prefix
                }
            });
            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                return null;
            }

            if (process.ExitCode != 0 || !File.Exists(temp))
            {
                return null;
            }

            File.SetLastWriteTimeUtc(temp, updated);
            File.Move(temp, path, true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to render a first-page PDF thumbnail");
            return null;
        }
        finally
        {
            _renderer.Release();
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static bool IsFreshCache(string path, DateTime updatedUtc)
    {
        return File.Exists(path) && Math.Abs((File.GetLastWriteTimeUtc(path) - updatedUtc).TotalSeconds) < 1;
    }
}
