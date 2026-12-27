namespace Paperoni.Contract;

public static class MediaTypes
{
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string Gif = "image/gif";
    public const string Webp = "image/webp";
    public const string Pdf = "application/pdf";
    public const string Markdown = "text/markdown";
    public const string Html = "text/html";
    public const string JavaScript = "text/javascript";
    public const string Css = "text/css";
    public const string WebManifest = "application/manifest+json";
    public const string Svg = "image/svg+xml";
    public const string ImagePrefix = "image/";
    public const string MultipartFormData = "multipart/form-data";
}

public static class FileExtensions
{
    public const string Png = ".png";
    public const string Jpg = ".jpg";
    public const string Jpeg = ".jpeg";
    public const string Gif = ".gif";
    public const string Webp = ".webp";
    public const string Pdf = ".pdf";
    public const string Markdown = ".md";
    public const string FullMarker = ".full";
    public const string CornersJson = ".corners.json";
    public const string CropDecisionJson = ".cropDecision.json";
    public const string JavaScript = ".js";
    public const string Css = ".css";
    public const string Brotli = ".br";
    public const string Gzip = ".gz";
}

public static class AlbumFiles
{
    public const string MetaDataJson = "MetaData.json";
    public const string StatusJson = "status.json";
    public const string FailedMarker = "failed";
    public const string TracesLog = "traces.log";
    public const string PreviewDirectory = "preview";
    public const string ThumbsDirectory = "thumbs";
    public const string LibraryDocumentIdPrefix = "doc-";
    public const string FrontMatterDelimiter = "---";
    public const string PdfFrontMatterPrefix = "pdf:";
}

public static class ConfigurationKeys
{
    public const string WorkingDirectory = "PaperoniWorkingDirectory";
    public const string SmokeTestInPipeline = "SmokeTestInPipeline";
}
