using System.Globalization;

namespace Paperoni.AlbumProcessing.Scripting;

public static class MarkdownHelper
{
    private static readonly HashSet<char> s_invalidFilenameChars =
    [
        '\0', '<', '>', ':', '"', '/', '\\', '|', '?', '*',
        .. Enumerable.Range(1, 31).Select(i => (char)i)
    ];

    public static string SanitizeFilename(string title)
    {
        return string.Create(title.Length, title, static (span, t) =>
        {
            t.AsSpan().CopyTo(span);
            for (var i = 0; i < span.Length; i++)
            {
                if (s_invalidFilenameChars.Contains(span[i]))
                {
                    span[i] = '_';
                }
            }
        });
    }

    public static string ResolveDate(string? date, DateTime? now = null)
    {
        var today = DateOnly.FromDateTime(now ?? DateTime.Now);
        var resolved = DateOnly.TryParseExact(
                           date?.Trim(),
                           "yyyy-MM-dd",
                           CultureInfo.InvariantCulture,
                           DateTimeStyles.None,
                           out var parsed)
                       && parsed <= today
            ? parsed
            : today;

        return resolved.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
