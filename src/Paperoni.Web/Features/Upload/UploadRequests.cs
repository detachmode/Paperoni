using Paperoni.Contract;

namespace Paperoni.Web.Features.Upload;

internal sealed record UploadMetadata(
    string? UserInstruction = null,
    bool KeepOriginal = false,
    UploadPageMetadata[]? Pages = null);

internal sealed record UploadPageMetadata(
    bool Full = false,
    CropPoint[]? Corners = null);

internal sealed record RawUploadPage(
    Func<Stream> OpenStream,
    string? Extension,
    bool Full,
    CropPoint[]? Corners);

internal sealed record RawUploadRequest(
    string UserInstruction,
    bool KeepOriginal,
    IReadOnlyList<RawUploadPage> Pages,
    int MetadataPageCount);
