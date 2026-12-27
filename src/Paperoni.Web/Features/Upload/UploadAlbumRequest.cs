namespace Paperoni.Web.Features.Upload;

internal sealed record UploadAlbumPage(
    Func<Stream> OpenStream,
    byte[] Header,
    bool Full,
    string? Corners,
    string RawRotation);

internal sealed record UploadAlbumRequest(
    string Caption,
    bool KeepOriginal,
    bool SkipCrop,
    IReadOnlyList<UploadAlbumPage> Pages);
