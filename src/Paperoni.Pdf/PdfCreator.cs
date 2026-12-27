using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Paperoni.Contract;
using Paperoni.ImageProcessing;
using static Paperoni.Diagnostics.ActivityExtensions;

namespace Paperoni.Pdf;

internal sealed class PdfCreator(
    ILogger<PdfCreator> logger,
    WorkingDirectory workingDirectory,
    IImageProcessor imageProcessor) : IPdfCreator
{
    public async Task CreatePdf(int messageId, Func<string, Task>? statusCallback = null,
        CancellationToken cancellationToken = default)
    {
        await Tracer.TraceAsync<PdfCreator>(async scope =>
        {
            var sw = Stopwatch.StartNew();

            var downloadPath = workingDirectory.RequireWorkingDirectory(messageId);
            var aiResult = await workingDirectory.GetData<PipelineResult>(messageId, cancellationToken);
            ArgumentNullException.ThrowIfNull(aiResult);

            var metadata = await workingDirectory.GetData<MetaData>(messageId, cancellationToken);
            var originalImages = FileHelpers.AlbumPages(downloadPath, metadata);
            if (originalImages.Count == 0)
            {
                throw new InvalidOperationException($"No images found for album {messageId}.");
            }

            scope.SetTag("imageCount", originalImages.Count);
            scope.SetTag("title", aiResult.Filename);

            var processedData = await imageProcessor.AutoCorrect(originalImages, metadata, downloadPath, statusCallback,
                cancellationToken);

            var pdfBytes = PdfMerger.MergeToPdf(processedData,
                Path.Combine(downloadPath, AlbumFiles.PreviewDirectory));
            var pdfPath = Path.Combine(downloadPath, $"{aiResult.Filename}{FileExtensions.Pdf}");

            var tempPdfPath = pdfPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPdfPath, pdfBytes, cancellationToken);
                File.Move(tempPdfPath, pdfPath, true);
            }
            finally
            {
                if (File.Exists(tempPdfPath))
                {
                    File.Delete(tempPdfPath);
                }
            }

            sw.Stop();

            scope.SetTag("file", Path.GetFileName(pdfPath));
            scope.SetTag("sizeKb", pdfBytes.Length / 1024);
            scope.SetTag("pages", originalImages.Count);
            scope.SetTag("latencySec", sw.Elapsed.TotalSeconds);

            logger.PdfCreated(Path.GetFileName(pdfPath), pdfBytes.Length / 1024,
                originalImages.Count, sw.Elapsed.TotalSeconds);
        });
    }
}
