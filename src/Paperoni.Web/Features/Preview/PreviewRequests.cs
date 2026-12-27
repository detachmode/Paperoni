namespace Paperoni.Web.Features.Preview;

internal enum PreviewFormat
{
    Thumbnail,
    Pdf,
    Md
}

internal static class PreviewFormatParsing
{
    public static bool TryParse(string? value, out PreviewFormat format)
    {
        format = default;
        return !string.IsNullOrWhiteSpace(value) &&
               !int.TryParse(value, out _) &&
               Enum.TryParse(value, ignoreCase: true, out format) &&
               Enum.IsDefined(format);
    }
}

internal sealed record AlbumPreviewRequest(int Id, string Format, bool Download);

internal sealed record LibraryPreviewRequest(string Key, string Format, bool Download);
