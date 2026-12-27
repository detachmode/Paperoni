using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// Load area notes from the vault's `Areas/` folder (e.g., `🏠 Home.md`, `💼 Work.md`).
// Processed documents link back to these area notes via Obsidian wikilinks.
// Because LLMs frequently drop emojis and return only the plain name, we give the LLM
// the stripped names and build a lookup to restore the real filename (with emojis).
var areasDir = Path.Combine(Environment.CurrentDirectory, "Areas");
var areaFiles = Directory.Exists(areasDir) ? Directory.GetFiles(areasDir, "*.md") : [];

var areas = areaFiles
    .Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

// Map emoji-free name (e.g., "Home") -> real note name with emojis (e.g., "🏠 Home")
var areaLookup = areas.ToDictionary(
    name => Regex.Replace(name, @"[^\w\s-]", "").Trim(),
    name => name,
    StringComparer.OrdinalIgnoreCase);

// Plain area names passed to the LLM in the prompt and validation error messages
var areasCleaned = areaLookup.Keys.ToList();

// Resolves an emoji-free area name returned by the LLM back to the real vault note name (with emojis)
string? GetArea(string? areaCleaned) =>
    string.IsNullOrWhiteSpace(areaCleaned)
        ? null
        : areaLookup.TryGetValue(areaCleaned.Trim(), out var match) ? match : null;


[JsonConverter(typeof(JsonStringEnumConverter))]
enum DocImportance { High, Medium, Low }

record AIResponse(
	[property: Description("Format: Category Counterparty Tag1 Tag2")]
	string Title,

	[property: Description("3-6 relevant, lowercase tags")]
	string[] Tags,

	[property: Description("Invoice, Receipt, Contract, Letter, Warranty, Reminder, etc.")]
	string DocumentType,

	string? Counterparty,

	[property: Description("Format YYYY-MM-DD. Only if explicitly shown in the document.")]
	string? DocumentDate,

	DocImportance Importance,

	[property: Description("One of the specified areas; leave empty if none fits")]
	string? Area,

	[property: Description("Gross total amount as a number, otherwise null")]
	decimal? Amount,

	[property: Description("Markdown content following the predefined layout")]
	string MarkdownBody

);

var Schema = typeof(AIResponse);


var Prompt = $"""
You are a document assistant for personal document management (invoice, receipt, contract, letter, etc.). Extract data from the provided document into the defined JSON schema.

### Extraction rules
1. **Title format**: `Category Counterparty Tag1 Tag2`
- Example: `Invoice SmithAuto Workshop Repair`
- Maximum 8 words.
2. **Amounts**: Always use the gross total amount as a decimal number. No currency symbols.
3. **MarkdownBody**:
- Concise and accurate summary (approx. 50 words).
- Use tables for item lists or invoice data.
- There MUST be a blank line before every table.
4. **Validation**: If data cannot be found, leave it null or empty. Do not invent anything.

### Area
One of these: {string.Join(", ", areasCleaned)}

### Importance rules (importance)
- **high**: Amount > 400, or important contracts (lease, employment), or warranty/guarantee documents, or terminations/reminders
- **medium**: Amount 100 - 400, or recurring documents (utility bills), or general letters with relevance
- **low**: Small amounts, or advertising, or purely informational documents without financial/contractual relevance


### Context
Current date: {CurrentDate:yyyy-MM-dd HH:mm:ss}
{(UserInstructions.Count > 0 ? $"Additional instructions from user: {string.Join(" | ", UserInstructions)}" : "")}

### Markdown Layout
# Summary
(approx. 50 words)

# Key Facts
(Extract key facts from the document.
Use Markdown tables when the document contains tabular data, or in the case of an invoice,
list the individual items as a table)

""";

void Validate(AIResponse response, ValidationContext context)
{
    context.Assert(!string.IsNullOrWhiteSpace(response.Title),
        "Title must not be empty. Use the format: Category Counterparty Tag1 Tag2.");
    context.Assert(!string.IsNullOrWhiteSpace(response.DocumentType),
        "DocumentType must not be empty.");
    context.Assert(!string.IsNullOrWhiteSpace(response.MarkdownBody),
        "MarkdownBody must not be empty and must contain both a summary and key facts.");
    context.Assert(response.Tags is { Length: >= 3 and <= 6 },
        "Tags must contain 3 to 6 relevant tags.");

    if (response.Tags is not null)
    {
        context.Assert(response.Tags.All(tag => !string.IsNullOrWhiteSpace(tag)),
            "Tags must not contain empty entries.");
    }

    if (!string.IsNullOrWhiteSpace(response.DocumentDate))
    {
        context.Assert(Regex.IsMatch(response.DocumentDate.Trim(), @"^\d{4}-\d{2}-\d{2}$"),
            "DocumentDate must be in YYYY-MM-DD format, or left empty when no date is visible.");
    }

    if (response.Amount.HasValue)
    {
        context.Assert(response.Amount.Value >= 0,
            "Amount must not be negative.");
    }

    // Ensure the LLM returned a known area (matched against the emoji-free lookup keys)
    if (!string.IsNullOrWhiteSpace(response.Area))
    {
        context.Assert(GetArea(response.Area) is not null,
            $"Area must be empty or match one of the specified areas exactly: {string.Join(", ", areasCleaned)}.");
    }
}


string YamlQuote(string? value) =>
    "\"" + (value ?? "").Trim()
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n") + "\"";

string GetFilename(AIResponse response)
{
    Log("The AI returned following response:");
    Log(response);

    if (string.IsNullOrWhiteSpace(response.Title))
    {
        throw new InvalidOperationException("Title is empty — the LLM must provide a title.");
    }
    // Map the cleaned area name back to the real note name (with emojis) for the output filename
    var area = GetArea(response.Area);

    var date = MarkdownHelper.ResolveDate(response.DocumentDate, CurrentDate);
    var parts = new[] { date, area, response.Title.Trim() }
        .Where(p => !string.IsNullOrWhiteSpace(p));

    return MarkdownHelper.SanitizeFilename(string.Join(" ", parts));
}

string Format(AIResponse response)
{
    var filename = GetFilename(response);

    var tagList = string.Join("\n",
        (response.Tags ?? [])
        .Select(t => t.Trim().ToLowerInvariant().Replace(" ", "-"))
        .Distinct()
        .Select(t => $"  - {YamlQuote(t)}")
    );

    var amountLine = response.Amount.HasValue
        ? $"\namount: {response.Amount.Value.ToString("F2", CultureInfo.InvariantCulture)}"
        : "";

    // Map the cleaned area name back to the real note name (with emojis) so the wikilink resolves in the vault
    var area = GetArea(response.Area);
    var parentBlock = area is null ? "" : $"\nparent:\n  - \"[[{area}]]\"";

    return $"""
---
pdf: "[[{filename}.pdf]]"
counterparty: {YamlQuote(response.Counterparty)}
document_type: {YamlQuote(response.DocumentType)}
importance: {response.Importance}{amountLine}{parentBlock}
tags:
{tagList}
---

{response.MarkdownBody.Trim()}
""";
}
