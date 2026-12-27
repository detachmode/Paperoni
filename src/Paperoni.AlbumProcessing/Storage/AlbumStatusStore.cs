using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Paperoni.Contract;

namespace Paperoni.AlbumProcessing.Storage;

[JsonConverter(typeof(JsonStringEnumConverter<AlbumStage>))]
public enum AlbumStage
{
    Queued,
    [JsonStringEnumMemberName("AI summary")]
    AiSummary,
    [JsonStringEnumMemberName("PDF")]
    Pdf,
    Publish,
    Done,
    Failed
}

[JsonConverter(typeof(JsonStringEnumConverter<AlbumStepId>))]
public enum AlbumStepId
{
    [JsonStringEnumMemberName("upload")]
    Upload,
    [JsonStringEnumMemberName("ai")]
    Ai,
    [JsonStringEnumMemberName("pdf")]
    Pdf,
    [JsonStringEnumMemberName("publish")]
    Publish
}

[JsonConverter(typeof(JsonStringEnumConverter<AlbumStepState>))]
public enum AlbumStepState
{
    [JsonStringEnumMemberName("pending")]
    Pending,
    [JsonStringEnumMemberName("running")]
    Running,
    [JsonStringEnumMemberName("done")]
    Done,
    [JsonStringEnumMemberName("failed")]
    Failed
}

internal static class AlbumStepLabels
{
    public const string Uploaded = "Uploaded";
    public const string AiSummary = "AI summary";
    public const string Pdf = "PDF";
    public const string Publish = "Publish";
}

public sealed record AlbumStepStatus(AlbumStepId Id, string Label, AlbumStepState State, double? DurationSeconds = null);

public sealed record AlbumStatusReport(
    AlbumStage Stage,
    string Message,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    double? DurationSeconds,
    string? Error,
    IReadOnlyList<AlbumStepStatus> Steps);

internal static partial class AlbumStatusStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [GeneratedRegex(@"\s*\.{2,}")]
    private static partial Regex TrailingDotsRegex();

    public static AlbumStatusReport CreateQueued(bool isRetry) =>
        new(
            Stage: AlbumStage.Queued,
            Message: isRetry ? "Queued for redo..." : "Queued for processing...",
            StartedAtUtc: DateTime.UtcNow,
            CompletedAtUtc: null,
            DurationSeconds: null,
            Error: null,
            Steps:
            [
                new AlbumStepStatus(AlbumStepId.Upload, AlbumStepLabels.Uploaded, AlbumStepState.Done),
                new AlbumStepStatus(AlbumStepId.Ai, AlbumStepLabels.AiSummary, AlbumStepState.Pending),
                new AlbumStepStatus(AlbumStepId.Pdf, AlbumStepLabels.Pdf, AlbumStepState.Pending),
                new AlbumStepStatus(AlbumStepId.Publish, AlbumStepLabels.Publish, AlbumStepState.Pending)
            ]);

    public static void Write(string albumDir, AlbumStatusReport report)
    {
        try
        {
            if (!Directory.Exists(albumDir))
            {
                return;
            }

            var target = Path.Combine(albumDir, AlbumFiles.StatusJson);
            var temp = Path.Combine(albumDir, $"{AlbumFiles.StatusJson}.{Guid.NewGuid():N}.tmp");
            var json = JsonSerializer.Serialize(report, s_jsonOptions);
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static AlbumStatusReport? Read(string albumDir)
    {
        var path = Path.Combine(albumDir, AlbumFiles.StatusJson);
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

    public static AlbumStatusReport? ReadForStatus(string albumDir, AlbumStatus status, bool isRetry)
    {
        var stored = Read(albumDir);
        if (status == AlbumStatus.Queued)
        {
            return stored?.Stage == AlbumStage.Queued ? stored : CreateQueued(isRetry);
        }

        if (stored is null)
        {
            return null;
        }

        var isConsistent = status switch
        {
            AlbumStatus.Failed => stored.Stage == AlbumStage.Failed,
            AlbumStatus.Ready => stored.Stage == AlbumStage.Done,
            AlbumStatus.Processing => stored.Stage is not (AlbumStage.Done or AlbumStage.Failed),
            _ => false
        };

        return isConsistent ? stored : null;
    }

    public static string CleanStageMessage(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        var i = 0;
        while (i < trimmed.Length && !char.IsLetterOrDigit(trimmed[i]))
        {
            i++;
        }

        var cleaned = TrailingDotsRegex().Replace(trimmed[i..].Trim(), "...");
        return string.IsNullOrWhiteSpace(cleaned) ? trimmed : cleaned;
    }

    public static string FormatDuration(double seconds)
    {
        var rounded = (int)Math.Round(seconds, MidpointRounding.AwayFromZero);
        if (rounded >= 60)
        {
            return $"{rounded / 60}m {rounded % 60}s";
        }

        return string.Create(CultureInfo.InvariantCulture, $"{seconds:F1}s");
    }
}
