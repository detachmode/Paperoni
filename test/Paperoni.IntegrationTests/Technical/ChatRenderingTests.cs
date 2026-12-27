using System.Net;
using System.Text.Json;

namespace Paperoni.IntegrationTests.Technical;

[Trait("Category", "web")]
public sealed class ChatRenderingTests : IAsyncLifetime
{
    private readonly WebFixture _web = new();

    public Task InitializeAsync()
    {
        return _web.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        return _web.StopAsync();
    }

    /// <summary>
    ///     Citation markers like [[D1]] embedded in headings, lists, bold labels, tables, and
    ///     code must be stripped without breaking Markdown formatting or mangling literal
    ///     asterisks inside inline or fenced code.
    /// </summary>
    [Fact]
    public async Task FormattedReplyPreservesMarkdownStructuresWhileStrippingCitationMarkers()
    {
        Directory.CreateDirectory(_web.Output);
        await File.WriteAllTextAsync(Path.Combine(_web.Output, "Statement.md"), "Example");
        _web.Ai.Responses =
        [
            """
            ## Documents

            1. **[[D1]] – 22.06.2026:** First statement
            2. ** – 22.07.2026:** Second statement
            3. **Summary: [[D1]]** See `**example**`.

            | Month | Count |
            | --- | --- |
            | June | 1 |

            ```
            ** literal **
            ```
            """
        ];

        using var response = await _web.Client.PostAsJsonAsync("/chat",
            new { messages = new[] { new { role = "user", content = "List statements" } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var reply = await response.Content.ReadFromJsonAsync<JsonElement>();
        var html = reply.GetProperty("html").GetString();
        Assert.Contains("<ol>", html);
        Assert.Contains("<strong>22.06.2026:</strong>", html);
        Assert.Contains("<strong>22.07.2026:</strong>", html);
        Assert.Contains("<strong>Summary:</strong>", html);
        Assert.Contains("<code>**example**</code>", html);
        Assert.Contains("** literal **", html);
        Assert.Contains("<table>", html);
        Assert.DoesNotContain("[[D1]]", html);
        Assert.Single(reply.GetProperty("sources").EnumerateArray());
    }

    /// <summary>
    ///     Duplicate citation markers ([[D1]][[D1]]) must be deduplicated and hallucinated
    ///     document numbers ([[D999]]) must be ignored while stripping all raw markers.
    /// </summary>
    [Fact]
    public async Task RepeatedAndUnknownCitationMarkersAreDeduplicatedAndIgnored()
    {
        Directory.CreateDirectory(_web.Output);
        await File.WriteAllTextAsync(Path.Combine(_web.Output, "2026-12-25 Invoice.md"),
            "# Invoice\nTotal due: 72.31 EUR");
        _web.Ai.Responses = ["72.31 EUR [[D1]][[D1]][[D999]]"];

        using var response = await _web.Client.PostAsJsonAsync("/chat",
            new { messages = new[] { new { role = "user", content = "What is the total?" } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var reply = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("72.31 EUR", reply.GetProperty("reply").GetString());
        var source = Assert.Single(reply.GetProperty("sources").EnumerateArray());
        Assert.Equal("2026-12-25 Invoice", source.GetProperty("name").GetString());
    }
}
