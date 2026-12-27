using Microsoft.Extensions.Logging;

namespace Paperoni.Pdf;

public static partial class Logs
{
    [LoggerMessage(Level = LogLevel.Information, Message = "📄 PDF: {File} ({Size}KB, {Pages} pages, {Latency:F1}s)")]
    public static partial void PdfCreated(this ILogger logger, string file, long size, int pages, double latency);
}
