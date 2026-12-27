namespace Paperoni.Contract;

public static class FileHelpers
{
    public static List<string> AlbumPages(string directory, MetaData? metadata)
    {
        var images = Directory.EnumerateFiles(directory)
            .Where(IsImageFile)
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToList();
        if (metadata?.AlbumMessageIds.Count > 0)
        {
            var byId = images.ToLookup(Path.GetFileNameWithoutExtension);
            var ordered = metadata.AlbumMessageIds.SelectMany(id => byId[id.ToString()]).ToList();
            if (ordered.Count > 0)
            {
                return ordered;
            }
        }

        return images;
    }

    public static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp";
    }
}
