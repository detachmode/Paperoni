using System.Net;
using Markdig;

namespace Paperoni;

internal static class MarkdownPreview
{
    private static readonly MarkdownPipeline s_pipeline = Build();

    private static MarkdownPipeline Build()
    {
        var builder = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables();
        builder.InlineParsers.RemoveAll(parser => parser is Markdig.Parsers.Inlines.LinkInlineParser
            or Markdig.Parsers.Inlines.AutolinkInlineParser);
        return builder.Build();
    }

    public static string Render(string markdown)
    {
        var text = markdown.ReplaceLineEndings("\n");
        var end = text.IndexOf("\n---\n", StringComparison.Ordinal);
        if (text.StartsWith("---\n", StringComparison.Ordinal) && end >= 4)
        {
            return "<pre>" + WebUtility.HtmlEncode(text[4..end]) + "</pre>" +
                   Markdown.ToHtml(text[(end + 5)..], s_pipeline);
        }

        return Markdown.ToHtml(text, s_pipeline);
    }
}
