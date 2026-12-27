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
    private string? _citedDocumentName;
    private JsonElement _reply;
    private string? _toolResult;

    [Given("a scanned invoice {string} with a total of {string}")]
    public async Task ScannedInvoiceAsync(string name, string total)
    {
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, name + ".md"), $"# Invoice\nTotal due: {total}");
        web.Ai.Responses = [$"{total} [[D1]]"];
    }

    [When("I ask the assistant {string}")]
    public async Task AskAssistantAsync(string question)
    {
        using var response = await web.Client.PostAsJsonAsync("/chat",
            new { messages = new[] { new { role = "user", content = question } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _reply = await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Then("the answer is {string}")]
    public void AnswerEquals(string expectedAnswer)
    {
        Assert.Equal(expectedAnswer, _reply.GetProperty("reply").GetString());
        Assert.False(string.IsNullOrWhiteSpace(_reply.GetProperty("html").GetString()));
    }

    [Then("only {string} is cited")]
    public void OnlyDocumentCited(string expectedSource)
    {
        var source = Assert.Single(_reply.GetProperty("sources").EnumerateArray());
        _citedDocumentName = source.GetProperty("name").GetString();
        Assert.Equal(expectedSource, _citedDocumentName);
    }

    [Then("opening the cited document returns its rendered HTML preview")]
    public async Task CitedDocumentReturnsHtmlAsync()
    {
        var note = await web.Client.GetFromJsonAsync<JsonElement>("/chat/document?name=" +
                                                                  Uri.EscapeDataString(_citedDocumentName!));
        Assert.Equal(_citedDocumentName, note.GetProperty("name").GetString());
        Assert.Contains("<h1>", note.GetProperty("html").GetString());
        Assert.Contains("72.31 EUR", note.GetProperty("html").GetString());
    }

    [Then("opening the cited document returns its Markdown source")]
    public async Task CitedDocumentReturnsMarkdownAsync()
    {
        var note = await web.Client.GetFromJsonAsync<JsonElement>("/chat/document?name=" +
                                                                  Uri.EscapeDataString(_citedDocumentName!));
        Assert.Contains("72.31 EUR", note.GetProperty("markdown").GetString());
    }

    [Given("a retained letter about a Monday appointment and an unrelated note")]
    public async Task RetainedLetterAndUnrelatedNoteAsync()
    {
        var directory = web.Services.GetRequiredService<WorkingDirectory>();
        await directory.WriteData(42, new PublishedAlbum("Letter", "The appointment is on Monday."));
        Directory.CreateDirectory(web.Output);
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Letter.md"), "The appointment is on Monday.");
        await File.WriteAllTextAsync(Path.Combine(web.Output, "Other.md"), "Unrelated");
        web.Ai.Responses = ["Monday, according to Letter.", "Hello!"];
    }

    [Then("only the retained letter is cited")]
    public void OnlyRetainedLetterCited()
    {
        var source = Assert.Single(_reply.GetProperty("sources").EnumerateArray());
        Assert.Equal(42, source.GetProperty("albumId").GetInt32());
    }

    [Then("the reply has no document citations")]
    public void NoDocumentCitations()
    {
        Assert.Empty(_reply.GetProperty("sources").EnumerateArray());
    }

    [Given("an archive containing a poppyseed cake recipe {string} with {string} and {int} newer invoices")]
    public async Task OlderRecipeWithNewerInvoicesAsync(string recipeName, string ingredient, int newerInvoiceCount)
    {
        Directory.CreateDirectory(web.Output);
        var oldRecipe = Path.Combine(web.Output, recipeName + ".md");
        await File.WriteAllTextAsync(oldRecipe, $"# Mohn-Kaesekuchen\nZutaten: {ingredient}, 500g Quark, Kirschen.");
        File.SetLastWriteTimeUtc(oldRecipe, new DateTime(2026, 8, 8, 0, 0, 0, DateTimeKind.Utc));

        for (var i = 1; i <= newerInvoiceCount; i++)
        {
            var newer = Path.Combine(web.Output, $"2026-11-{i:00} Invoice {i}.md");
            await File.WriteAllTextAsync(newer, new string('x', 1000));
            File.SetLastWriteTimeUtc(newer, new DateTime(2026, 11, i, 0, 0, 0, DateTimeKind.Utc));
        }

        var recipeNumber = newerInvoiceCount + 1;
        web.Ai.Handler = (messages, options) =>
        {
            Assert.NotNull(options?.Tools);
            Assert.Contains(options!.Tools!, t => t.Name == "search_documents");
            Assert.Contains(options.Tools!, t => t.Name == "read_document");

            var toolMsg = messages.LastOrDefault(m => m.Role == ChatRole.Tool);
            if (toolMsg is null)
            {
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new FunctionCallContent("call-1", "read_document",
                        new Dictionary<string, object?> { ["documentNumber"] = recipeNumber })
                ]));
            }

            _toolResult = toolMsg.Contents.OfType<FunctionResultContent>().FirstOrDefault()?.Result?.ToString();
            return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                $"Du brauchst {ingredient} und 500g Quark. [[D{recipeNumber}]]"));
        };
    }

    [Then("the assistant read the recipe using its document tools")]
    public void AssistantUsedDocumentTools()
    {
        Assert.Equal(26, _reply.GetProperty("documentCount").GetInt32());
        Assert.Contains("250g Mohn", _toolResult);
    }

    [Then("the answer mentions {string}")]
    public void AnswerMentions(string text)
    {
        Assert.Contains(text, _reply.GetProperty("reply").GetString());
    }
}
