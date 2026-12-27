using System.Globalization;
using Paperoni.Contract;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Paperoni.Diagnostics;

public sealed class AlbumLogSink(WorkingDirectory workingDirectory) : ILogEventSink
{
    private static readonly MessageTemplateTextFormatter s_formatter = new(
        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] {Message:lj}{NewLine}{Exception}",
        CultureInfo.InvariantCulture);

    private readonly Lock _writeLock = new();

    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Level < LogEventLevel.Information)
        {
            return;
        }

        if (ResolveAlbumId(logEvent) is not { } albumId)
        {
            return;
        }

        var albumDir = workingDirectory.GetAlbumDirectory(albumId);
        if (!Directory.Exists(albumDir))
        {
            return;
        }

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        s_formatter.Format(logEvent, writer);
        var formatted = writer.ToString();

        var path = Path.Combine(albumDir, AlbumFiles.AlbumLog);
        lock (_writeLock)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var fileWriter = new StreamWriter(stream);
                fileWriter.Write(formatted);
            }
            catch (IOException)
            {
                // Ignore transient I/O errors (e.g. directory deleted concurrently).
            }
        }
    }

    private static int? ResolveAlbumId(LogEvent logEvent)
    {
        if (logEvent.Properties.TryGetValue("AlbumId", out var prop) && prop is ScalarValue { Value: { } raw })
        {
            switch (raw)
            {
                case int id:
                    return id;
                case long longId and >= int.MinValue and <= int.MaxValue:
                    return (int)longId;
                case string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                    return parsed;
            }
        }

        return AlbumIdAccessor.GetCurrentId();
    }
}
