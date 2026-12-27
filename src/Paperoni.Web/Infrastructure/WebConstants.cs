namespace Paperoni.Web.Infrastructure;

internal static class ApiErrorCodes
{
    public const string Busy = "busy";
    public const string PermissionDenied = "permission_denied";
    public const string IoError = "io_error";
}

internal static class UploadFormFields
{
    public const string Caption = "caption";
    public const string KeepOriginal = "keepOriginal";
    public const string SkipCrop = "skipCrop";
    public const string RotatePrefix = "rotate";
    public const string FullPrefix = "full";
    public const string CornersPrefix = "corners";
    public const string TrueValue = "true";
    public const string OnValue = "on";
}

internal static class UploadLimits
{
    public const int MaxCaptionLength = 2000;
    public const int MaxImageBytes = 30_000_000;
    public const int MinImageHeaderBytes = 8;
    public const int ImageHeaderSampleBytes = 12;
}

internal static class SecurityHeaders
{
    public const string PaperoniHeaderName = "X-Paperoni";
    public const string PaperoniHeaderValue = "1";
    public const string CrossOriginResourcePolicyHeader = "Cross-Origin-Resource-Policy";
    public const string SameOriginValue = "same-origin";
    public const string NoStoreValue = "no-store";
    public const string NoSniffValue = "nosniff";
    public const string ContentSecurityPolicyValue =
        "default-src 'self'; img-src 'self' blob:; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";
    public const string Localhost = "localhost";
    public const string LoopbackV4 = "127.0.0.1";
    public const string LoopbackV6 = "::1";
}

internal static class ContentEncodings
{
    public const string Brotli = "br";
    public const string Gzip = "gzip";
}

internal static class AssetPaths
{
    public const string ResourcePrefix = "Paperoni.";
    public const string AssetsPrefix = "Paperoni.Assets.";
    public const string IndexStylesheetPrefix = "Paperoni.Assets.index-";
}
