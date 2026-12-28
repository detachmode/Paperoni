using System.Globalization;
using System.Text.RegularExpressions;
using Paperoni.Contract;

namespace Paperoni.Diagnostics;

internal sealed class LogRetriever(WorkingDirectory workingDirectory) : ILogRetriever
{
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff";
    private const string TimeOnlyFormat = "HH:mm:ss.fff";

    private static readonly Regex s_timestampRegex = new(
        @"(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})",
        RegexOptions.Compiled);

    public string GetLogContent(int albumId)
    {
        var albumDir = workingDirectory.GetAlbumDirectory(albumId);
        var logEntries = new List<(DateTime Timestamp, string Line)>();
        var traceEntries = new List<(DateTime Timestamp, string Line)>();

        // 1. Collect per-album log entries from album.log (max 30, preserving multi-line entries)
        var albumLogPath = Path.Combine(albumDir, AlbumFiles.AlbumLog);
        if (File.Exists(albumLogPath))
        {
            var grouped = ReadLogEntries(albumLogPath);
            var start = Math.Max(0, grouped.Count - 30);
            for (var i = start; i < grouped.Count; i++)
            {
                logEntries.Add(grouped[i]);
            }
        }

        // 2. Collect trace lines from traces.log (max 20)
        var tracePath = Path.Combine(albumDir, AlbumFiles.TracesLog);
        if (File.Exists(tracePath))
        {
            foreach (var line in ReadLinesShared(tracePath).Reverse().Take(20))
            {
                traceEntries.Add(ParseAndReconstructTraceLine(line));
            }
        }

        // 3. Merge and sort chronologically (oldest first)
        var allEntries = new List<(DateTime Timestamp, string Line)>(
            logEntries.Count + traceEntries.Count);
        allEntries.AddRange(logEntries);
        allEntries.AddRange(traceEntries);

        if (allEntries.Count == 0)
        {
            return string.Empty;
        }

        allEntries.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

        // 4. Build output with date header
        var firstDate = allEntries[0].Timestamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var lines = new List<string>(allEntries.Count + 1) { $"📋 Album {albumId} — {firstDate}" };
        lines.AddRange(allEntries.Select(e => e.Line));

        return string.Join("\n", lines);
    }

    private static List<(DateTime Timestamp, string Line)> ReadLogEntries(string path)
    {
        var entries = new List<(DateTime Timestamp, string Line)>();
        foreach (var line in ReadLinesShared(path))
        {
            var match = s_timestampRegex.Match(line);
            if (match.Success &&
                DateTime.TryParseExact(match.Value, TimestampFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var timestamp))
            {
                var ts = timestamp.ToString(TimeOnlyFormat, CultureInfo.InvariantCulture);
                var rest = line[(match.Index + match.Length)..];
                var trimmed = rest.TrimStart();
                var content = trimmed.Length >= 2 ? trimmed[2..] : string.Empty;
                entries.Add((timestamp, $"{ts}  {content}"));
            }
            else if (entries.Count > 0)
            {
                var last = entries[^1];
                entries[^1] = (last.Timestamp, last.Line + "\n" + line);
            }
            else
            {
                entries.Add((DateTime.MaxValue, line));
            }
        }

        return entries;
    }

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static (DateTime Timestamp, string Line) ParseAndReconstructTraceLine(string line)
    {
        var match = s_timestampRegex.Match(line);
        if (!match.Success)
        {
            return (DateTime.MaxValue, line);
        }

        if (!DateTime.TryParseExact(match.Value, TimestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
        {
            return (DateTime.MaxValue, line);
        }

        var ts = timestamp.ToString(TimeOnlyFormat);
        var rest = line[(match.Index + match.Length)..];

        return (timestamp, $"{ts}{rest}");
    }
}
