namespace Paperoni.AlbumProcessing;

public class AlbumProcessingSettings
{
    public const string SectionName = "AlbumProcessing";

    public bool TestMode { get; set; }
    public string? TestModeOutputPath { get; set; }
    public string? MarkdownOutputPath { get; set; }
    public string? PdfOutputPath { get; set; }
    public int WorkingDirectoryRetentionDays { get; set; }
    public string? ScriptFilePath { get; set; }

    public string? EffectiveMarkdownOutputPath => TestMode ? TestModeOutputPath : MarkdownOutputPath;
    public string? EffectivePdfOutputPath => TestMode ? TestModeOutputPath : PdfOutputPath;
}
