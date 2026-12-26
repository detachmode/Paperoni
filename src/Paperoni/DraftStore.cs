using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Paperoni.Contract;
using Paperoni.ImageProcessing;

namespace Paperoni;

internal sealed partial class DraftStore(
    WorkingDirectory directory,
    ImageProcessingOptions imageProcessingOptions)
{
    private const int MaxPages = 20;
    private const long MaxBytes = 29_980_000;
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [GeneratedRegex("^[a-f0-9]{32}$")]
    private static partial Regex ValidDraftIdRegex();

    [GeneratedRegex("^p[0-9]+$")]
    private static partial Regex ValidPageIdRegex();

    private string DraftsRoot => Path.Combine(directory.BasePath, "drafts");

    private string? ResolveDraftDir(string draftId)
    {
        if (!ValidDraftIdRegex().IsMatch(draftId))
        {
            return null;
        }

        var path = Path.Combine(DraftsRoot, draftId);
        return Directory.Exists(path) ? path : null;
    }

    public async Task<DraftDto> CreateAsync(int? redoAlbumId, IReadOnlyList<string>? sourcePhotos,
        string caption, bool keepOriginal, CancellationToken ct)
    {
        CleanupStaleDrafts();
        var draftId = Guid.NewGuid().ToString("N");
        var draftDir = Path.Combine(DraftsRoot, draftId);
        Directory.CreateDirectory(draftDir);

        var state = new DraftState
        {
            Id = draftId,
            RedoAlbumId = redoAlbumId,
            KeepOriginal = keepOriginal,
            NextPageNumber = 1,
            Pages = []
        };

        if (sourcePhotos is { Count: > 0 })
        {
            foreach (var sourcePath in sourcePhotos.Take(MaxPages))
            {
                var bytes = await File.ReadAllBytesAsync(sourcePath, ct);
                var ext = DetectImageExtension(bytes);
                if (ext is null)
                {
                    continue;
                }

                var page = await StagePageAsync(draftDir, state, bytes, ext, ct);
                if (page is not null)
                {
                    state.Pages.Add(page);
                }
            }
        }

        await SaveStateAsync(draftDir, state, ct);
        return ToDto(state, caption);
    }

    public async Task<DraftDto?> AddPagesAsync(string draftId, IFormFileCollection files, CancellationToken ct)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null || files.Count == 0)
        {
            return null;
        }

        var state = await LoadStateAsync(draftDir, ct);
        if (state is null)
        {
            return null;
        }

        var currentBytes = state.Pages.Sum(p => p.Bytes);
        var incomingBytes = files.Sum(f => f.Length);
        if (state.Pages.Count + files.Count > MaxPages || currentBytes + incomingBytes > MaxBytes)
        {
            throw new InvalidOperationException("limit");
        }

        foreach (var file in files)
        {
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();
            var ext = DetectImageExtension(bytes);
            if (ext is null)
            {
                throw new InvalidDataException("invalid_image");
            }

            var page = await StagePageAsync(draftDir, state, bytes, ext, ct);
            if (page is null)
            {
                throw new InvalidDataException("invalid_image");
            }

            state.Pages.Add(page);
        }

        await SaveStateAsync(draftDir, state, ct);
        return ToDto(state);
    }

    public async Task<DraftPageDto?> UpdatePageAsync(string draftId, string pageId, UpdateDraftPageRequest request,
        CancellationToken ct)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null || !ValidPageIdRegex().IsMatch(pageId))
        {
            return null;
        }

        var state = await LoadStateAsync(draftDir, ct);
        var page = state?.Pages.FirstOrDefault(p => p.Id == pageId);
        if (state is null || page is null)
        {
            return null;
        }

        var rotated = false;
        if (request.RotateBy is 90 or 180 or 270)
        {
            var steps = request.RotateBy.Value / 90;
            page.Rotation = (page.Rotation + request.RotateBy.Value) % 360;
            for (var s = 0; s < steps; s++)
            {
                page.Corners = PageCorners.Rotate90CW(page.Corners);
                page.Detected = PageCorners.Rotate90CW(page.Detected);
                page.Presets = page.Presets.Select(preset => preset with
                {
                    Corners = PageCorners.Rotate90CW(preset.Corners)
                }).ToList();
            }
            rotated = true;
        }

        if (request.Full.HasValue)
        {
            page.Full = request.Full.Value;
        }

        if (request.HasActivePreset)
        {
            page.ActivePreset = request.ActivePreset;
        }

        if (request.HasCorners)
        {
            if (request.Corners is not null && !PageCorners.IsValidCrop(request.Corners))
            {
                throw new InvalidDataException("invalid_corners");
            }

            page.Corners = request.Corners;
        }

        var rawPath = Path.Combine(draftDir, page.Id + page.Extension);
        if (!File.Exists(rawPath))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(rawPath, ct);
        if (rotated)
        {
            await WriteSourceAsync(draftDir, page, bytes, ct);
        }

        await WritePreviewAsync(draftDir, page, bytes, state.KeepOriginal, ct);
        page.Rev++;
        await SaveStateAsync(draftDir, state, ct);
        return ToPageDto(state.Id, page);
    }

    public async Task<DraftDto?> RemovePageAsync(string draftId, string pageId, CancellationToken ct)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null || !ValidPageIdRegex().IsMatch(pageId))
        {
            return null;
        }

        var state = await LoadStateAsync(draftDir, ct);
        var page = state?.Pages.FirstOrDefault(p => p.Id == pageId);
        if (state is null || page is null)
        {
            return null;
        }

        state.Pages.Remove(page);
        foreach (var path in new[]
                 {
                     Path.Combine(draftDir, page.Id + page.Extension),
                     Path.Combine(draftDir, page.Id + ".preview.jpg"),
                     Path.Combine(draftDir, page.Id + ".source.jpg")
                 })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        await SaveStateAsync(draftDir, state, ct);
        return ToDto(state);
    }

    public async Task<DraftDto?> UpdateDraftAsync(string draftId, UpdateDraftRequest request, CancellationToken ct)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null)
        {
            return null;
        }

        var state = await LoadStateAsync(draftDir, ct);
        if (state is null)
        {
            return null;
        }

        if (request.Order is { Count: > 0 })
        {
            var byId = state.Pages.ToDictionary(p => p.Id);
            var reordered = new List<DraftPage>(state.Pages.Count);
            foreach (var id in request.Order)
            {
                if (byId.Remove(id, out var match))
                {
                    reordered.Add(match);
                }
            }
            reordered.AddRange(byId.Values);
            state.Pages = reordered;
        }

        if (request.KeepOriginal.HasValue && request.KeepOriginal.Value != state.KeepOriginal)
        {
            state.KeepOriginal = request.KeepOriginal.Value;
            foreach (var page in state.Pages)
            {
                var rawPath = Path.Combine(draftDir, page.Id + page.Extension);
                if (!File.Exists(rawPath))
                {
                    continue;
                }

                var bytes = await File.ReadAllBytesAsync(rawPath, ct);
                await WritePreviewAsync(draftDir, page, bytes, state.KeepOriginal, ct);
                page.Rev++;
            }
        }

        await SaveStateAsync(draftDir, state, ct);
        return ToDto(state);
    }

    public string? GetAssetPath(string draftId, string pageId, bool preview)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null || !ValidPageIdRegex().IsMatch(pageId))
        {
            return null;
        }

        var file = Path.Combine(draftDir, pageId + (preview ? ".preview.jpg" : ".source.jpg"));
        return File.Exists(file) ? Path.GetFullPath(file) : null;
    }

    public async Task<(DraftState State, string DraftDir)?> LoadForSubmitAsync(string draftId, CancellationToken ct)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is null)
        {
            return null;
        }

        var state = await LoadStateAsync(draftDir, ct);
        return state is null ? null : (state, draftDir);
    }

    public void Delete(string draftId)
    {
        var draftDir = ResolveDraftDir(draftId);
        if (draftDir is not null && Directory.Exists(draftDir))
        {
            Directory.Delete(draftDir, recursive: true);
        }
    }

    public static CropPoint[]? ActiveCorners(DraftPage page)
    {
        if (page.Full)
        {
            return null;
        }

        if (PageCorners.IsValidCrop(page.Corners))
        {
            return page.Corners;
        }

        var preset = page.Presets.FirstOrDefault(p => p.Id == page.ActivePreset);
        if (PageCorners.IsValidCrop(preset?.Corners))
        {
            return preset!.Corners;
        }

        return PageCorners.IsValidCrop(page.Detected) ? page.Detected : null;
    }

    private async Task<DraftPage?> StagePageAsync(string draftDir, DraftState state, byte[] bytes, string ext,
        CancellationToken ct)
    {
        var pageId = $"p{state.NextPageNumber++}";
        var rawPath = Path.Combine(draftDir, pageId + ext);
        await File.WriteAllBytesAsync(rawPath, bytes, ct);

        var detection = await Task.Run(() => PageCorners.DetectPresets(bytes), ct);
        var page = new DraftPage
        {
            Id = pageId,
            Extension = ext,
            Bytes = bytes.Length,
            Rotation = 0,
            Full = false,
            Corners = null,
            Detected = detection.Corners,
            BestPreset = detection.BestPreset,
            ActivePreset = detection.BestPreset,
            Presets = [.. detection.Presets],
            Rev = 1
        };

        var sourceOk = await WriteSourceAsync(draftDir, page, bytes, ct);
        var previewOk = await WritePreviewAsync(draftDir, page, bytes, state.KeepOriginal, ct);
        if (!sourceOk || !previewOk)
        {
            if (File.Exists(rawPath))
            {
                File.Delete(rawPath);
            }
            return null;
        }

        return page;
    }

    private static async Task<bool> WriteSourceAsync(string draftDir, DraftPage page, byte[] bytes, CancellationToken ct)
    {
        var rendered = await Task.Run(() => PageCorners.RenderSource(bytes, page.Rotation), ct);
        if (rendered is null)
        {
            return false;
        }

        var path = Path.Combine(draftDir, page.Id + ".source.jpg");
        await File.WriteAllBytesAsync(path + ".tmp", rendered, ct);
        File.Move(path + ".tmp", path, overwrite: true);
        return true;
    }

    private async Task<bool> WritePreviewAsync(string draftDir, DraftPage page, byte[] bytes, bool keepOriginal,
        CancellationToken ct)
    {
        var mode = keepOriginal ? ImageCorrectionMode.None : imageProcessingOptions.CorrectionMode;
        var corners = ActiveCorners(page);
        var rendered = await Task.Run(
            () => PageCorners.RenderPreview(bytes, corners, page.Full, page.Rotation, mode), ct);
        if (rendered is null)
        {
            return false;
        }

        var path = Path.Combine(draftDir, page.Id + ".preview.jpg");
        await File.WriteAllBytesAsync(path + ".tmp", rendered, ct);
        File.Move(path + ".tmp", path, overwrite: true);
        return true;
    }

    private static string? DetectImageExtension(byte[] bytes)
    {
        if (bytes.Length < 8)
        {
            return null;
        }

        return bytes[..8] switch
        {
            [137, 80, 78, 71, 13, 10, 26, 10] => ".png",
            [255, 216, 255, ..] => ".jpg",
            _ => null
        };
    }

    private static async Task<DraftState?> LoadStateAsync(string draftDir, CancellationToken ct)
    {
        var path = Path.Combine(draftDir, "draft.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<DraftState>(json, s_json);
    }

    private static async Task SaveStateAsync(string draftDir, DraftState state, CancellationToken ct)
    {
        var path = Path.Combine(draftDir, "draft.json");
        var json = JsonSerializer.Serialize(state, s_json);
        await File.WriteAllTextAsync(path + ".tmp", json, ct);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private void CleanupStaleDrafts()
    {
        try
        {
            if (!Directory.Exists(DraftsRoot))
            {
                return;
            }

            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var dir in Directory.EnumerateDirectories(DraftsRoot))
            {
                if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static DraftDto ToDto(DraftState state, string? caption = null) =>
        new(state.Id, state.RedoAlbumId, caption, state.KeepOriginal,
            state.Pages.Select(p => ToPageDto(state.Id, p)).ToList());

    private static DraftPageDto ToPageDto(string draftId, DraftPage page) =>
        new(
            page.Id,
            page.Bytes,
            page.Rotation,
            page.Full,
            page.Corners,
            page.Detected,
            page.BestPreset,
            page.ActivePreset,
            page.Presets,
            $"/drafts/{draftId}/pages/{page.Id}/preview?v={page.Rev}",
            $"/drafts/{draftId}/pages/{page.Id}/source?v={page.Rev}");

    internal sealed class DraftState
    {
        public string Id { get; set; } = "";
        public int? RedoAlbumId { get; set; }
        public bool KeepOriginal { get; set; }
        public int NextPageNumber { get; set; } = 1;
        public List<DraftPage> Pages { get; set; } = [];
    }

    internal sealed class DraftPage
    {
        public string Id { get; set; } = "";
        public string Extension { get; set; } = ".jpg";
        public long Bytes { get; set; }
        public int Rotation { get; set; }
        public bool Full { get; set; }
        public CropPoint[]? Corners { get; set; }
        public CropPoint[]? Detected { get; set; }
        public string? BestPreset { get; set; }
        public string? ActivePreset { get; set; }
        public List<CropPresetCandidate> Presets { get; set; } = [];
        public int Rev { get; set; } = 1;
    }
}

internal sealed record DraftDto(
    string DraftId,
    int? RedoAlbumId,
    string? Caption,
    bool KeepOriginal,
    List<DraftPageDto> Pages);

internal sealed record DraftPageDto(
    string Id,
    long Bytes,
    int Rotation,
    bool Full,
    CropPoint[]? Corners,
    CropPoint[]? Detected,
    string? BestPreset,
    string? ActivePreset,
    IReadOnlyList<CropPresetCandidate> Presets,
    string PreviewUrl,
    string SourceUrl);

internal sealed record UpdateDraftRequest(bool? KeepOriginal, List<string>? Order);

internal sealed record SubmitDraftRequest(string? Caption);

internal sealed class UpdateDraftPageRequest
{
    public int? RotateBy { get; set; }
    public bool? Full { get; set; }
    public bool HasCorners { get; set; }
    public CropPoint[]? Corners { get; set; }
    public bool HasActivePreset { get; set; }
    public string? ActivePreset { get; set; }
}
