using System.Net;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;

namespace Paperoni.Web.Features.Preview;

internal static partial class MarkdownPreview
{
    private static readonly MarkdownPipeline s_pipeline = Build();

    private static MarkdownPipeline Build()
    {
        var builder = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables();
        builder.InlineParsers.RemoveAll(parser => parser is Markdig.Parsers.Inlines.LinkInlineParser
            or Markdig.Parsers.Inlines.AutolinkInlineParser);
        return builder.Build();
    }

    // A removed citation can leave a list label like "** – date:**" or "**date: **".
    [GeneratedRegex(@"^( {0,3}(?:(?:\d+[.)]|[-+*])[ \t]+)?)(\*\*|__)([^\r\n]+?)\2", RegexOptions.Multiline)]
    private static partial Regex BoldLabel();

    public static string RenderChat(string reply)
    {
        var labels = BoldLabel();
        if (labels.IsMatch(reply))
        {
            var code = Markdown.Parse(reply, s_pipeline).Descendants<CodeBlock>().Select(block => block.Span).ToArray();
            reply = labels.Replace(reply, match =>
            {
                if (code.Any(span => span.Start <= match.Index && match.Index <= span.End))
                {
                    return match.Value;
                }

                var text = match.Groups[3].Value.Trim();
                if (text.StartsWith("– ", StringComparison.Ordinal) || text.StartsWith("— ", StringComparison.Ordinal))
                {
                    text = text[2..].TrimStart();
                }
                var delimiter = match.Groups[2].Value;
                return match.Groups[1].Value + delimiter + text + delimiter;
            });
        }
        return Markdown.ToHtml(reply, s_pipeline);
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
