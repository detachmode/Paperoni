using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Paperoni.Web.Features.Preview;

internal sealed class PdfThumbnails(string workingDirectory, ILogger logger)
{
    // Keep PDF decoding outside the daemon and bound concurrent renderer memory.
    private readonly SemaphoreSlim _renderer = new(1);

    internal async Task<IResult> FirstPageAsync(FileInfo pdf, CancellationToken ct)
    {
        var cache = Path.Combine(workingDirectory, ".pdf-thumbnails");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pdf.FullName)));
        var path = Path.Combine(cache, key + ".jpg");
        var updated = pdf.LastWriteTimeUtc;
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) == updated)
        {
            return Results.File(path, "image/jpeg");
        }

        await _renderer.WaitAsync(ct);
        var prefix = Path.Combine(cache, Guid.NewGuid().ToString("N"));
        var temp = prefix + ".jpg";
        try
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) == updated)
            {
                return Results.File(path, "image/jpeg");
            }

            Directory.CreateDirectory(cache);
            using var process = Process.Start(new ProcessStartInfo("pdftoppm")
            {
                UseShellExecute = false,
                ArgumentList = { "-q", "-f", "1", "-l", "1", "-singlefile", "-scale-to", "720", "-jpeg", pdf.FullName, prefix }
            });
            if (process is null)
            {
                return Results.NotFound();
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
                return Results.NotFound();
            }

            if (process.ExitCode != 0 || !File.Exists(temp))
            {
                return Results.NotFound();
            }

            File.SetLastWriteTimeUtc(temp, updated);
            File.Move(temp, path, overwrite: true);
            return Results.File(path, "image/jpeg");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to render a first-page PDF thumbnail");
            return Results.NotFound();
        }
        finally
        {
            _renderer.Release();
            File.Delete(temp);
        }
    }
}
