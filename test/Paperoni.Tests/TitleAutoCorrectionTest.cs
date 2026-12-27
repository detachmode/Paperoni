using Paperoni.AlbumProcessing.Scripting;

namespace Paperoni.Tests;

public class TitleAutoCorrectionTest
{
    [Theory]
    [InlineData("2024-05-02", "2024-05-02")]
    [InlineData(" 2026-01-01 ", "2026-01-01")]
    [InlineData("2999-05-02", "2026-01-01")]
    [InlineData("invalid", "2026-01-01")]
    [InlineData("", "2026-01-01")]
    [InlineData(null, "2026-01-01")]
    public void ResolveDate_ReturnsValidNonFutureDateOrToday(string? date, string expected)
    {
        var now = DateTime.Parse("2026-01-01");
        var result = MarkdownHelper.ResolveDate(date, now);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("a/b\\c", "a_b_c")]
    [InlineData("a>b<c", "a_b_c")]
    [InlineData("a?b*c", "a_b_c")]
    [InlineData("a:b|c", "a_b_c")]
    [InlineData("2024-05-02 file/name", "2024-05-02 file_name")]
    public void SanitizeFilename_ReplacesInvalidChars(string input, string expected)
    {
        var result = MarkdownHelper.SanitizeFilename(input);
        Assert.Equal(expected, result);
    }
}
