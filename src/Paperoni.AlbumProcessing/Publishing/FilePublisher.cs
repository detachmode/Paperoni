using Paperoni.Contract;
using static Paperoni.Diagnostics.ActivityExtensions;

namespace Paperoni.AlbumProcessing.Publishing;

public sealed class FilePublisher(
    string outputPath,
    ILogger<FilePublisher> logger) : IFilePublisher
{
    private const string MarkdownTypeLabel = "MD";
    private const string PdfTypeLabel = "PDF";

    public async Task PublishStringAsync(string content, string filename, CancellationToken stoppingToken)
    {
        await Tracer.TraceAsync<FilePublisher>(async scope =>
        {
            scope.SetTag("type", MarkdownTypeLabel);

            Directory.CreateDirectory(outputPath);
            var destPath = Path.Combine(outputPath, $"{filename}{FileExtensions.Markdown}");
            await File.WriteAllTextAsync(destPath, content, stoppingToken);

            scope.SetTag("dest", destPath);
            scope.SetTag("sizeKb", content.Length / 1024);

            logger.FilePublished(MarkdownTypeLabel, filename + FileExtensions.Markdown, destPath,
                content.Length / 1024);
        });
    }

    public Task PublishFileAsync(string sourcePath, string filename, CancellationToken stoppingToken)
    {
        return Tracer.TraceAsync<FilePublisher>(scope =>
        {
            scope.SetTag("type", PdfTypeLabel);

            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException("PDF file not found in working directory", sourcePath);
            }

            Directory.CreateDirectory(outputPath);
            var destPath = Path.Combine(outputPath, $"{filename}{FileExtensions.Pdf}");
            File.Copy(sourcePath, destPath, true);

            var fileInfo = new FileInfo(sourcePath);
            scope.SetTag("dest", destPath);
            scope.SetTag("sizeKb", fileInfo.Length / 1024);

            logger.FilePublished(PdfTypeLabel, filename + FileExtensions.Pdf, destPath, fileInfo.Length / 1024);
            return Task.CompletedTask;
        });
    }

    public Task DeletePreviousAsync(string filename, string extension, CancellationToken stoppingToken)
    {
        return Tracer.TraceAsync<FilePublisher>(scope =>
        {
            scope.SetTag("type", extension.TrimStart('.').ToUpperInvariant());

            var filePath = Path.Combine(outputPath, $"{filename}{extension}");
            scope.SetTag("fileToDelete", Path.GetFileName(filePath));

            if (File.Exists(filePath))
            {
                File.Delete(filePath);
                logger.FileDeleted(extension.TrimStart('.').ToUpperInvariant(), filePath);
            }

            return Task.CompletedTask;
        });
    }
}
