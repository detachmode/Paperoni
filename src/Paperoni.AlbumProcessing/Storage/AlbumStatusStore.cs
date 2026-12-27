using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Paperoni.AlbumProcessing.Storage;

public sealed record AlbumStepStatus(string Id, string Label, string State, double? DurationSeconds = null);

public sealed record AlbumStatusReport(
    string Stage,
    string Message,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    double? DurationSeconds,
    string? Error,
    IReadOnlyList<AlbumStepStatus> Steps);

internal static partial class AlbumStatusStore
{
    private const string FileName = "status.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"(PipelineService\.RunAsync|PdfCreator\.CreatePdf|FilePublisher\.PublishFileAsync|AlbumProcessor\.ExecuteAsync)\s+(\d+)ms")]
    private static partial Regex TraceDurationRegex();

    public static AlbumStatusReport CreateQueued(bool isRetry) =>
        new(
            Stage: "Queued",
            Message: isRetry ? "Queued for redo..." : "Queued for processing...",
            StartedAtUtc: DateTime.UtcNow,
            CompletedAtUtc: null,
            DurationSeconds: null,
            Error: null,
            Steps:
            [
                new AlbumStepStatus("upload", "Uploaded", "done"),
                new AlbumStepStatus("ai", "AI summary", "pending"),
                new AlbumStepStatus("pdf", "PDF", "pending"),
                new AlbumStepStatus("publish", "Publish", "pending")
            ]);

    public static void Write(string albumDir, AlbumStatusReport report)
    {
        try
        {
            if (!Directory.Exists(albumDir))
            {
                return;
            }

            var target = Path.Combine(albumDir, FileName);
            var temp = Path.Combine(albumDir, $"{FileName}.{Guid.NewGuid():N}.tmp");
            var json = JsonSerializer.Serialize(report, s_jsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static AlbumStatusReport? Read(string albumDir)
    {
        var path = Path.Combine(albumDir, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return JsonSerializer.Deserialize<AlbumStatusReport>(stream, s_jsonOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static AlbumStatusReport BuildForAlbum(string albumDir, string status, DateTime albumDateUtc, bool hasResult)
    {
        var stored = Read(albumDir);
        if (stored is not null)
        {
            if (status == "Queued" && stored.Stage != "Queued")
            {
                return CreateQueued(isRetry: hasResult);
            }

            if (status == "Failed" && stored.Stage != "Failed")
            {
                return SynthesizeFromDisk(albumDir, status, albumDateUtc, hasResult);
            }

            if (status == "Ready" && stored.Stage is "Queued" or "Processing" or "AI summary" or "PDF" or "Publish")
            {
                return SynthesizeFromDisk(albumDir, status, albumDateUtc, hasResult);
            }

            return stored;
        }

        return SynthesizeFromDisk(albumDir, status, albumDateUtc, hasResult);
    }

    private static AlbumStatusReport SynthesizeFromDisk(string albumDir, string status, DateTime albumDateUtc, bool hasResult)
    {
        double? aiSec = null;
        double? pdfSec = null;
        double? pubSec = null;
        double? totalSec = null;

        var tracePath = Path.Combine(albumDir, "traces.log");
        if (File.Exists(tracePath))
        {
            try
            {
                using var stream = new FileStream(tracePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    var match = TraceDurationRegex().Match(line);
                    if (!match.Success)
                    {
                        continue;
                    }

                    var seconds = Math.Round(int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / 1000.0, 2);
                    switch (match.Groups[1].Value)
                    {
                        case "PipelineService.RunAsync":
                            aiSec = seconds;
                            break;
                        case "PdfCreator.CreatePdf":
                            pdfSec = seconds;
                            break;
                        case "FilePublisher.PublishFileAsync":
                            pubSec = seconds;
                            break;
                        case "AlbumProcessor.ExecuteAsync":
                            totalSec = seconds;
                            break;
                    }
                }
            }
            catch (IOException)
            {
            }
        }

        if (totalSec is null && (aiSec.HasValue || pdfSec.HasValue))
        {
            totalSec = Math.Round((aiSec ?? 0) + (pdfSec ?? 0) + (pubSec ?? 0), 2);
        }

        return status switch
        {
            "Ready" => new AlbumStatusReport(
                Stage: "Done",
                Message: totalSec.HasValue ? $"Done in {FormatDuration(totalSec.Value)}" : "Completed",
                StartedAtUtc: albumDateUtc,
                CompletedAtUtc: albumDateUtc,
                DurationSeconds: totalSec,
                Error: null,
                Steps:
                [
                    new AlbumStepStatus("upload", "Uploaded", "done"),
                    new AlbumStepStatus("ai", "AI summary", "done", aiSec),
                    new AlbumStepStatus("pdf", "PDF", "done", pdfSec),
                    new AlbumStepStatus("publish", "Publish", "done", pubSec)
                ]),
            "Queued" => CreateQueued(isRetry: hasResult),
            "Processing" => new AlbumStatusReport(
                Stage: "Processing",
                Message: "Processing album...",
                StartedAtUtc: DateTime.UtcNow,
                CompletedAtUtc: null,
                DurationSeconds: null,
                Error: null,
                Steps:
                [
                    new AlbumStepStatus("upload", "Uploaded", "done"),
                    new AlbumStepStatus("ai", "AI summary", "running"),
                    new AlbumStepStatus("pdf", "PDF", "pending"),
                    new AlbumStepStatus("publish", "Publish", "pending")
                ]),
            "Failed" => new AlbumStatusReport(
                Stage: "Failed",
                Message: "Processing failed. Inspect logs or run Redo.",
                StartedAtUtc: albumDateUtc,
                CompletedAtUtc: null,
                DurationSeconds: totalSec,
                Error: "Processing failed. Inspect logs for details.",
                Steps:
                [
                    new AlbumStepStatus("upload", "Uploaded", "done"),
                    new AlbumStepStatus("ai", "AI summary", aiSec.HasValue ? "done" : "failed", aiSec),
                    new AlbumStepStatus("pdf", "PDF", pdfSec.HasValue ? "done" : aiSec.HasValue ? "failed" : "pending", pdfSec),
                    new AlbumStepStatus("publish", "Publish", aiSec.HasValue && pdfSec.HasValue ? "failed" : "pending", pubSec)
                ]),
            _ => new AlbumStatusReport(
                Stage: "Incomplete",
                Message: "Output files are not ready yet.",
                StartedAtUtc: albumDateUtc,
                CompletedAtUtc: null,
                DurationSeconds: totalSec,
                Error: null,
                Steps:
                [
                    new AlbumStepStatus("upload", "Uploaded", "done"),
                    new AlbumStepStatus("ai", "AI summary", aiSec.HasValue ? "done" : "pending", aiSec),
                    new AlbumStepStatus("pdf", "PDF", pdfSec.HasValue ? "done" : "pending", pdfSec),
                    new AlbumStepStatus("publish", "Publish", "pending", pubSec)
                ])
        };
    }

    public static string CleanStageMessage(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        // Strip leading emoji/symbol prefix so status lines stay crisp and typographically consistent
        var trimmed = raw.Trim();
        var i = 0;
        while (i < trimmed.Length && !char.IsLetterOrDigit(trimmed[i]))
        {
            i++;
        }

        var cleaned = trimmed[i..].Trim().Replace(" ..", "...", StringComparison.Ordinal).Replace("..", "...", StringComparison.Ordinal);
        return string.IsNullOrWhiteSpace(cleaned) ? trimmed : cleaned;
    }

    public static string FormatDuration(double seconds)
    {
        if (seconds >= 60)
        {
            var mins = (int)(seconds / 60);
            var rem = (int)Math.Round(seconds % 60);
            return $"{mins}m {rem}s";
        }

        return string.Create(CultureInfo.InvariantCulture, $"{seconds:F1}s");
    }
}
