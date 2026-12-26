using System.ComponentModel;
using System.Globalization;
using Paperoni.Ai;

public record AiResponse(
    [property: Description("Title: YYYY-MM-DD Area Counterparty Tags")]
    string Title,

    [property: Description("Lowercase tags, 3-6 items")]
    string[] Tags,

    [property: Description("Document type: Invoice, Receipt, Contract, Letter, Warranty, Reminder, Other")]
    string DocumentType,

    [property: Description("Counterparty - company or person")]
    string Counterparty,

    [property: Description("Date as shown on the document in YYYY-MM-DD format, or null if not present")]
    string? DocumentDate,

    [property: Description("Importance: high, medium, or low")]
    string Importance,

    [property: Description("Area - one of: Car, Motorcycle, Health, Cooking, Housing, Work, Finance, Other")]
    string Area,

    [property: Description("Total amount (gross/final) if mentioned, otherwise null")]
    decimal? Amount,

    [property: Description("Markdown body following the structure specified in the rules")]
    string MarkdownBody
);

string[] ValidAreas = ["Car", "Motorcycle", "Health", "Cooking", "Housing", "Work", "Finance", "Other"];
string[] ValidImportances = ["high", "medium", "low"];

var Schema = typeof(AiResponse);

var Prompt = $"""
Analyse the following document (invoice, receipt, contract, letter, etc.) and extract the key data
for personal record-keeping.

## Extraction requirements

### Rules
- `Title`: Create a title following this pattern:
  **Format:** `YYYY-MM-DD Area Counterparty Tag1 Tag2`
  **Example:** `2025-06-05 Car Smith Auto Repair Invoice`
  **Components:**
    - Document date in YYYY-MM-DD format (fall back to current date if none is visible)
    - Chosen `Area` (from the list below)
    - Name of `Counterparty` (company or person)
    - 2-4 relevant tags (no hyphens, space-separated)
      → Maximum 8-10 words total

- `DocumentDate`: The date as shown on the document in `YYYY-MM-DD` format.
  IMPORTANT! ONLY ADD IF A DATE IS VISIBLE ON THE DOCUMENT, OTHERWISE LEAVE NULL!
- `Counterparty`: Contracting party / issuer / other party (company or person)
- `Area`: One of the following: {string.Join(", ", ValidAreas)}
- `Tags`: List of relevant lowercase tags (3-6 items, e.g. invoice, repair, paid, warranty)

### Importance rules
- **high**: Amount > 400, or important contracts (lease, employment), or warranty/guarantee documents, or terminations/reminders
- **medium**: Amount 100-400, or recurring documents (utility bills), or general letters with relevance
- **low**: Amount < 100, or advertising, or purely informational documents without financial/contractual relevance

### Other rules
- Only capture the **gross/final amount** (no net/VAT breakdown)
- Only use data that is actually present in the document
- Leave missing optional fields as `null`
- Always add an empty line before Markdown tables!

### Context
Current date: {CurrentDate:yyyy-MM-dd HH:mm:ss}
{(Captions.Count > 0 ? $"Additional instructions from user: {string.Join(" | ", Captions)}" : "")}

### MarkdownBody
The MarkdownBody should have this layout:

# Summary
Short and concise summary of the document. Approx. 50 words.

# Key Facts
Extract key facts from the document.
Use Markdown tables when the document contains tabular data, or in the case of an invoice,
list the individual items as a table.

""";

void Validate(AiResponse response, ValidationContext context)
{
    context.Assert(!string.IsNullOrWhiteSpace(response.Title),
        "Title must not be empty. Use the format: YYYY-MM-DD Area Counterparty Tags.");
    context.Assert(!string.IsNullOrWhiteSpace(response.DocumentType),
        "DocumentType must not be empty.");
    context.Assert(!string.IsNullOrWhiteSpace(response.Counterparty),
        "Counterparty must not be empty. Use the issuer, company, person, or other party visible in the document.");
    context.Assert(
        !string.IsNullOrWhiteSpace(response.Importance) &&
        ValidImportances.Contains(response.Importance.Trim(), StringComparer.OrdinalIgnoreCase),
        $"Importance must be one of: {string.Join(", ", ValidImportances)}.");
    context.Assert(
        !string.IsNullOrWhiteSpace(response.Area) &&
        ValidAreas.Contains(response.Area.Trim(), StringComparer.OrdinalIgnoreCase),
        $"Area must be one of: {string.Join(", ", ValidAreas)}.");
    context.Assert(!string.IsNullOrWhiteSpace(response.MarkdownBody),
        "MarkdownBody must not be empty and must include the requested summary and key facts.");
    context.Assert(response.Tags is { Length: >= 3 and <= 6 },
        "Tags must contain 3 to 6 relevant tags.");

    if (response.Tags is not null)
    {
        context.Assert(response.Tags.All(tag => !string.IsNullOrWhiteSpace(tag)),
            "Tags must not contain empty entries.");
    }

    if (!string.IsNullOrWhiteSpace(response.DocumentDate))
    {
        context.Assert(
            DateOnly.TryParseExact(response.DocumentDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            "DocumentDate must be in YYYY-MM-DD format, or null when no date is visible.");
    }

    if (response.Amount.HasValue)
    {
        context.Assert(response.Amount.Value >= 0,
            "Amount must not be negative.");
    }
}

string BuildFilename(AiResponse response)
{
    if (string.IsNullOrWhiteSpace(response.Title))
    {
        throw new InvalidOperationException("Title is empty — the LLM must provide a title.");
    }

    var safeTitle = MarkdownHelper.AutoFixDate(response.Title);
    return MarkdownHelper.SanitizeFilename(safeTitle);
}

string GetFilename(AiResponse response)
{
    Log("The AI returned following response:");
    Log(response);
    return BuildFilename(response);
}

string YamlQuote(string value) =>
    "\"" + value.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

string Format(AiResponse response)
{
    var filename = BuildFilename(response);
    var normalizedArea = ValidAreas.FirstOrDefault(a => a.Equals(response.Area.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? response.Area.Trim();
    var normalizedImportance = response.Importance.Trim().ToLowerInvariant();
    var tags = (response.Tags ?? [])
        .Select(t => t.Trim().ToLowerInvariant().Replace(" ", "-"))
        .Where(t => !string.IsNullOrEmpty(t))
        .Distinct()
        .Select(t => $"  - {YamlQuote(t)}");

    var lines = new List<string>
    {
        "---",
        $"pdf: \"[[{filename}.pdf]]\"",
        $"counterparty: {YamlQuote(response.Counterparty)}",
        $"document_type: {YamlQuote(response.DocumentType)}",
        $"importance: {normalizedImportance}",
    };

    if (!string.IsNullOrWhiteSpace(response.DocumentDate))
    {
        lines.Add($"document_date: {response.DocumentDate.Trim()}");
    }

    if (response.Amount.HasValue)
    {
        lines.Add($"amount: {response.Amount.Value.ToString("F2", CultureInfo.InvariantCulture)}");
    }

    lines.Add("parent:");
    lines.Add($"  - \"[[{normalizedArea}]]\"");
    lines.Add("tags:");
    lines.AddRange(tags);
    lines.Add("---");

    return string.Join("\n", lines) + "\n\n" + response.MarkdownBody.Trim();
}
