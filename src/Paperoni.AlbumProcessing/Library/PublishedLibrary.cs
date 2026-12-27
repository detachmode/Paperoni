using System.Buffers.Text;
using System.Globalization;
using System.Text;
using UglyToad.PdfPig;

namespace Paperoni.AlbumProcessing.Library;

public sealed record LibraryDocument(string Name, FileInfo? Pdf, FileInfo? Markdown)
{
    public string Id => "doc-" + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Name.Normalize()));
    public string Version => $"{Pdf?.LastWriteTimeUtc.Ticks}-{Markdown?.LastWriteTimeUtc.Ticks}";

    public DateTime Date => Name.Length >= 10 &&
        DateTime.TryParseExact(Name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : (Markdown ?? Pdf!).LastWriteTimeUtc;
}

public sealed class PublishedLibrary(AlbumProcessingSettings settings)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime Updated, long Size, string? Pdf)> _references = [];
    private readonly Dictionary<string, (DateTime Updated, long Size, string Content)> _markdownCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Updated, long Size, int Pages)> _pageCountCache = new(StringComparer.OrdinalIgnoreCase);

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
        var pdfs = Files(settings.TestMode ? settings.TestModeOutputPath : settings.PdfOutputPath, ".pdf");
        var notes = Files(settings.TestMode ? settings.TestModeOutputPath : settings.MarkdownOutputPath, ".md");
        var documents = new List<LibraryDocument>();
        lock (_gate)
        {
            foreach (var stale in _references.Keys.Where(key => !notes.ContainsKey(key)).ToArray())
            {
                _references.Remove(stale);
            }

            foreach (var (key, note) in notes)
            {
                // A renamed note can still refer to the original PDF in its front matter.
                // Only resolve names from the enumerated output files, never paths from the note.
                if (!pdfs.Remove(key, out var pdf) && pdfs.Count > 0 &&
                    PdfReference(key, note) is { } reference && !notes.ContainsKey(reference))
                {
                    pdfs.Remove(reference, out pdf);
                }
                documents.Add(new LibraryDocument(Path.GetFileNameWithoutExtension(note.Name), pdf, note));
            }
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
        if (_references.TryGetValue(key, out var cached) &&
            cached.Updated == note.LastWriteTimeUtc && cached.Size == note.Length)
        {
            return cached.Pdf;
        }

        string? reference = null;
        try
        {
            using var reader = note.OpenText();
            var buffer = new char[4096];
            var header = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            using var lines = new StringReader(header);
            if (lines.ReadLine()?.Trim() == "---")
            {
                while (lines.ReadLine() is { } line && line.Trim() != "---")
                {
                    if (line.StartsWith("pdf:", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = line[4..].Trim().Trim('"', '\'', '[', ']');
                        if (value.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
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
        _references[key] = (note.LastWriteTimeUtc, note.Length, reference);
        return reference;
    }
}
