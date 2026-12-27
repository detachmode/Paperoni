using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Paperoni.AlbumProcessing.Publishing;
using Paperoni.Contract;

namespace Paperoni.IntegrationTests.StepDefinitions;

[Binding]
public sealed class ChatSteps(WebFixture web)
{
    private JsonElement _reply;
    private string? _toolResult;

    [Given("a scanned invoice and a reply with repeated and unknown citations")]
    public async Task InvoiceAsync()
    {
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "2026-12-25 Invoice.md"), "# Invoice\nTotal due: 72.31 EUR");

        web.Ai.Responses = ["72.31 EUR [[D1]][[D1]][[D999]]"];
    }

    [Then("an empty chat request is rejected")]
    public async Task EmptyAsync()
    {
        using var empty = await web.Client.PostAsJsonAsync("/chat", new { messages = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [When("I ask chat {string}")]
    public async Task AskAsync(string question)
    {
        using var response = await web.Client.PostAsJsonAsync("/chat", new
        {
            messages = new[] { new { role = "user", content = question } }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _reply = await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Then("the reply links only to the invoice and its styled preview")]
    public async Task InvoicePreviewAsync()
    {
        Assert.False(string.IsNullOrWhiteSpace(_reply.GetProperty("reply").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(_reply.GetProperty("html").GetString()));
        Assert.Equal(1, _reply.GetProperty("documentCount").GetInt32());
        Assert.Equal("72.31 EUR", _reply.GetProperty("reply").GetString());
        var source = Assert.Single(_reply.GetProperty("sources").EnumerateArray());
        Assert.Equal("2026-12-25 Invoice", source.GetProperty("name").GetString());
        var note = await web.Client.GetFromJsonAsync<JsonElement>("/chat/document?name=2026-12-25%20Invoice");
        Assert.Equal("2026-12-25 Invoice", note.GetProperty("name").GetString());
        Assert.Contains("<h1>", note.GetProperty("html").GetString());
        Assert.Contains("72.31 EUR", note.GetProperty("html").GetString());
        Assert.Contains("72.31 EUR", note.GetProperty("markdown").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await web.Client.GetAsync("/chat/document?name=..%2Finvoice")).StatusCode);
    }

    [Given("a statement reply with citations, bold labels, a table and code")]
    public async Task StatementAsync()
    {
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Statement.md"), "Example");
        web.Ai.Responses = ["""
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
            """];
    }

    [Then("the rendered reply preserves formatting and has one source")]
    public void Formatting()
    {
        var html = _reply.GetProperty("html").GetString();
        Assert.Contains("<ol>", html);
        Assert.Contains("<strong>22.06.2026:</strong>", html);
        Assert.Contains("<strong>22.07.2026:</strong>", html);
        Assert.Contains("<strong>Summary:</strong>", html);
        Assert.Contains("<code>**example**</code>", html);
        Assert.Contains("** literal **", html);
        Assert.Contains("<table>", html);
        Assert.DoesNotContain("[[D1]]", html);
        Assert.Single(_reply.GetProperty("sources").EnumerateArray());
    }

    [Given("a retained letter and a reply that mentions it by name")]
    public async Task LetterAsync()
    {
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new PublishedAlbum("Letter", "The appointment is on Monday."));
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.md"), "The appointment is on Monday.");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Other.md"), "Unrelated");
        web.Ai.Responses = ["Monday, according to Letter.", "Hello!"];
    }

    [Then("only the retained letter is cited")]
    public void Letter()
    {
        var source = Assert.Single(_reply.GetProperty("sources").EnumerateArray());
        Assert.Equal(42, source.GetProperty("albumId").GetInt32());
    }

    [Then("the general reply has no sources")]
    public void GeneralReply()
    {
        Assert.Empty(_reply.GetProperty("sources").EnumerateArray());
    }

    [Given("a recipe followed by 25 newer invoices")]
    public async Task RecipeAsync()
    {
        Directory.CreateDirectory(web.Output);
        var oldRecipe = Path.Combine(web.Output, "2026-08-08 Mohn-Kaesekuchen.md");
        await File.WriteAllTextAsync(oldRecipe, "# Mohn-Kaesekuchen\nZutaten: 250g Mohn, 500g Quark, Kirschen.");
        File.SetLastWriteTimeUtc(oldRecipe, new DateTime(2026, 8, 8, 0, 0, 0, DateTimeKind.Utc));

        for (var i = 1; i <= 25; i++)
        {
            var newer = Path.Combine(web.Output, $"2026-11-{i:00} Invoice {i}.md");
            await File.WriteAllTextAsync(newer, new string('x', 1000));
            File.SetLastWriteTimeUtc(newer, new DateTime(2026, 11, i, 0, 0, 0, DateTimeKind.Utc));
        }

        web.Ai.Handler = (messages, options) =>
        {
            Assert.NotNull(options?.Tools);
            Assert.Contains(options!.Tools!, t => t.Name == "search_documents");
            Assert.Contains(options.Tools!, t => t.Name == "read_document");

            var list = messages.ToList();
            var toolMsg = list.LastOrDefault(m => m.Role == ChatRole.Tool);
            if (toolMsg is null)
            {
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new FunctionCallContent("call-1", "read_document", new Dictionary<string, object?> { ["documentNumber"] = 26 })
                ]));
            }

            _toolResult = toolMsg.Contents.OfType<FunctionResultContent>().FirstOrDefault()?.Result?.ToString();
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Du brauchst 250g Mohn und 500g Quark. [[D26]]"));
        };
    }

    [Then("the assistant reads the recipe and cites it in the answer")]
    public void Recipe()
    {
        Assert.Equal(26, _reply.GetProperty("documentCount").GetInt32());
        Assert.Contains("250g Mohn", _toolResult);
        Assert.Contains("250g Mohn", _reply.GetProperty("reply").GetString());
        var source = Assert.Single(_reply.GetProperty("sources").EnumerateArray());
        Assert.Equal("2026-08-08 Mohn-Kaesekuchen", source.GetProperty("name").GetString());
    }
}
