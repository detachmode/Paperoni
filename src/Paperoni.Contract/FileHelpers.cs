namespace Paperoni.Contract;

public static class FileHelpers
{
    public static List<string> AlbumPages(string directory, MetaData? metadata)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var images = Directory.EnumerateFiles(directory)
            .Where(IsImageFile)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (metadata?.AlbumMessageIds.Count > 0)
        {
            var byId = images.ToLookup(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase);
            var ordered = metadata.AlbumMessageIds.SelectMany(id => byId[id.ToString()]).ToList();
            if (ordered.Count > 0)
            {
                return ordered;
            }
        }

        return images;
    }

    public static bool IsSafeFileName(string? name)
    {
        return !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name && !name.Contains('\\');
    }

    public static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is FileExtensions.Png or FileExtensions.Jpg or FileExtensions.Jpeg or FileExtensions.Gif
            or FileExtensions.Webp;
    }

    public static string GetMediaType(string pathOrExtension)
    {
        var ext = (pathOrExtension.StartsWith('.') ? pathOrExtension : Path.GetExtension(pathOrExtension))
            .ToLowerInvariant();
        return ext switch
        {
            FileExtensions.Png => MediaTypes.Png,
            FileExtensions.Jpg or FileExtensions.Jpeg => MediaTypes.Jpeg,
            FileExtensions.Gif => MediaTypes.Gif,
            FileExtensions.Webp => MediaTypes.Webp,
            _ => MediaTypes.Jpeg
        };
    }

    public static string? DetectImageExtension(ReadOnlySpan<byte> header)
    {
        if (header is [137, 80, 78, 71, 13, 10, 26, 10, ..])
        {
            return FileExtensions.Png;
        }

        if (header is [255, 216, 255, ..])
        {
            return FileExtensions.Jpg;
        }

        if (header is [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x50, 0x42, ..])
        {
            return FileExtensions.Webp;
        }

        return null;
    }
}
