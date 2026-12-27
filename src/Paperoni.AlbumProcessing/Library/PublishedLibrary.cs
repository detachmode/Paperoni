using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Paperoni.Contract;
using UglyToad.PdfPig;

namespace Paperoni.AlbumProcessing.Library;

public sealed record LibraryDocument(string Name, FileInfo? Pdf, FileInfo? Markdown)
{
    public string Id => AlbumFiles.LibraryDocumentIdPrefix +
                        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Name.Normalize()));

    public string Version => $"{Pdf?.LastWriteTimeUtc.Ticks}-{Markdown?.LastWriteTimeUtc.Ticks}";

    public DateTime Date => Name.Length >= 10 &&
                            DateTime.TryParseExact(Name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out var date)
        ? date
        : (Markdown ?? Pdf!).LastWriteTimeUtc;
}

public sealed class PublishedLibrary(AlbumProcessingSettings settings)
{
    private readonly Lock _gate = new();

    private readonly Dictionary<string, (DateTime Updated, long Size, string Content)> _markdownCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, (DateTime Updated, long Size, int Pages)> _pageCountCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, (DateTime Updated, long Size, string? Pdf)> _references = [];

    public int ReadPageCount(FileInfo? file)
    {
        if (file is null || !file.Exists)
        {
            return 0;
        }

        lock (_gate)
        {
            if (_pageCountCache.TryGetValue(file.FullName, out var cached) &&
                cached.Updated == file.LastWriteTimeUtc && cached.Size == file.Length)
            {
                return cached.Pages;
            }
        }

        try
        {
            using var document = PdfDocument.Open(file.FullName);
            var pages = document.NumberOfPages;
            lock (_gate)
            {
                _pageCountCache[file.FullName] = (file.LastWriteTimeUtc, file.Length, pages);
            }

            return pages;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
        catch (Exception)
        {
            lock (_gate)
            {
                _pageCountCache[file.FullName] = (file.LastWriteTimeUtc, file.Length, 0);
            }

            return 0;
        }
    }

    public string ReadMarkdown(FileInfo? file)
    {
        if (file is null || !file.Exists)
        {
            return "";
        }

        lock (_gate)
        {
            if (_markdownCache.TryGetValue(file.FullName, out var cached) &&
                cached.Updated == file.LastWriteTimeUtc && cached.Size == file.Length)
            {
                return cached.Content;
            }
        }

        try
        {
            var content = File.ReadAllText(file.FullName);
            lock (_gate)
            {
                _markdownCache[file.FullName] = (file.LastWriteTimeUtc, file.Length, content);
            }

            return content;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    public List<LibraryDocument> Scan()
    {
        var pdfs = Files(settings.EffectivePdfOutputPath, FileExtensions.Pdf);
        var notes = Files(settings.EffectiveMarkdownOutputPath, FileExtensions.Markdown);
        var activeMdPaths = notes.Values.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activePdfPaths = pdfs.Values.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Resolve PDF references outside the lock so disk I/O doesn't block concurrent readers.
        var noteReferences = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, note) in notes)
        {
            if (!pdfs.ContainsKey(key) && pdfs.Count > 0)
            {
                noteReferences[key] = PdfReference(key, note);
            }
        }

        lock (_gate)
        {
            foreach (var stale in _references.Keys.Where(key => !notes.ContainsKey(key)).ToArray())
            {
                _references.Remove(stale);
            }

            foreach (var stale in _markdownCache.Keys.Where(path => !activeMdPaths.Contains(path)).ToArray())
            {
                _markdownCache.Remove(stale);
            }

            foreach (var stale in _pageCountCache.Keys.Where(path => !activePdfPaths.Contains(path)).ToArray())
            {
                _pageCountCache.Remove(stale);
            }
        }

        var documents = new List<LibraryDocument>();
        foreach (var (key, note) in notes)
        {
            // A renamed note can still refer to the original PDF in its front matter.
            // Only resolve names from the enumerated output files, never paths from the note.
            if (!pdfs.Remove(key, out var pdf) &&
                noteReferences.TryGetValue(key, out var reference) &&
                reference is not null && !notes.ContainsKey(reference))
            {
                pdfs.Remove(reference, out pdf);
            }

            documents.Add(new LibraryDocument(Path.GetFileNameWithoutExtension(note.Name), pdf, note));
        }

        foreach (var pdf in pdfs.Values)
        {
            documents.Add(new LibraryDocument(Path.GetFileNameWithoutExtension(pdf.Name), pdf, null));
        }

        return documents;
    }

    private static Dictionary<string, FileInfo> Files(string? folder, string extension)
    {
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
        {
            return files;
        }

        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase) &&
                !file.Name.StartsWith('.') && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                files.TryAdd(Path.GetFileNameWithoutExtension(file.Name).Normalize(), file);
            }
        }

        return files;
    }

    private string? PdfReference(string key, FileInfo note)
    {
        lock (_gate)
        {
            if (_references.TryGetValue(key, out var cached) &&
                cached.Updated == note.LastWriteTimeUtc && cached.Size == note.Length)
            {
                return cached.Pdf;
            }
        }

        string? reference = null;
        try
        {
            using var reader = note.OpenText();
            var buffer = new char[4096];
            var header = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            using var lines = new StringReader(header);
            if (lines.ReadLine()?.Trim() == AlbumFiles.FrontMatterDelimiter)
            {
                while (lines.ReadLine() is { } line && line.Trim() != AlbumFiles.FrontMatterDelimiter)
                {
                    if (line.StartsWith(AlbumFiles.PdfFrontMatterPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var value = line[AlbumFiles.PdfFrontMatterPrefix.Length..].Trim().Trim('"', '\'', '[', ']');
                        var aliasIdx = value.IndexOf('|');
                        if (aliasIdx >= 0)
                        {
                            value = value[..aliasIdx].Trim();
                        }

                        if (value.EndsWith(FileExtensions.Pdf, StringComparison.OrdinalIgnoreCase))
                        {
                            reference = Path.GetFileNameWithoutExtension(value).Normalize();
                        }

                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        lock (_gate)
        {
            _references[key] = (note.LastWriteTimeUtc, note.Length, reference);
        }

        return reference;
    }
}
