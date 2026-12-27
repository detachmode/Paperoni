using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Paperoni.Ai;

[JsonConverter(typeof(ImportanceConverter))]
public enum Importance { high, medium, low }

public sealed class ImportanceConverter()
    : JsonStringEnumConverter<Importance>(allowIntegerValues: false);

public record AiResponse(
    [property: Description("Counterparty followed by 2-4 descriptive keywords, without the date or area")]
    string Title,

    [property: Description("Lowercase tags, 3-6 items")]
    string[] Tags,

    [property: Description("Document type: Invoice, Receipt, Contract, Letter, Warranty, Reminder, Other")]
    string DocumentType,

    [property: Description("Counterparty - company or person")]
    string Counterparty,

    [property: Description("Date as shown on the document in YYYY-MM-DD format, or null if not present")]
    string? DocumentDate,

    [property: JsonRequired]
    Importance Importance,

    [property: Description("One area from the list in the prompt")]
    string Area,

    [property: Description("Total amount (gross/final) if mentioned, otherwise null")]
    decimal? Amount,

    [property: Description("Markdown body following the structure specified in the rules")]
    string MarkdownBody
);

string[] ValidAreas = ["Finance", "Housing", "Health", "Insurance", "Work", "Vehicles", "Education", "Travel", "Shopping", "Other"];

var Schema = typeof(AiResponse);

var Prompt = $"""
Extract the document details for personal record-keeping. Leave missing optional fields null.

### Extraction rules
- `Title`: Use the counterparty followed by 2-4 space-separated keywords, e.g. `Smith Auto Repair Invoice`.
  Use at most 8 words. Paperoni adds the date and area, so omit both from the title.
- `DocumentDate`: Use YYYY-MM-DD only when a date is visible on the document. Otherwise return null.
- `Counterparty`: Identify the issuer, company or person.
- `Area`: Choose one of {string.Join(", ", ValidAreas)}.
- `Tags`: Choose 3-6 lowercase tags, e.g. invoice, repair, paid, warranty.
- `Amount`: Use the gross total only, excluding any separate net or VAT breakdown.

### Importance rules
- **high**: Amount > 400, or important contracts (lease, employment), or warranty/guarantee documents, or terminations/reminders
- **medium**: Amount 100-400, or recurring documents (utility bills), or general letters with relevance
- **low**: Amount < 100, or advertising, or purely informational documents without financial/contractual relevance

### Context
Current date: {CurrentDate:yyyy-MM-dd HH:mm:ss}
{(UserInstructions.Count > 0 ? $"Additional instructions from user: {string.Join(" | ", UserInstructions)}" : "")}

### MarkdownBody
Leave a blank line before each Markdown table. Use this layout:

# Summary
Short and concise summary of the document. Approx. 50 words.

# Key Facts
Extract key facts from the document.
Use Markdown tables when the document contains tabular data, or in the case of an invoice,
list the individual items as a table.

""";

string? GetArea(string? area) =>
    ValidAreas.FirstOrDefault(name => name.Equals(area?.Trim(), StringComparison.OrdinalIgnoreCase));

void Validate(AiResponse response, ValidationContext context)
{
    context.Assert(!string.IsNullOrWhiteSpace(response.Title),
        "Title must contain the counterparty and keywords without the date or area.");
    context.Assert(!string.IsNullOrWhiteSpace(response.DocumentType),
        "DocumentType must not be empty.");
    context.Assert(!string.IsNullOrWhiteSpace(response.Counterparty),
        "Counterparty must not be empty. Use the issuer, company, person, or other party visible in the document.");
    context.Assert(GetArea(response.Area) is not null,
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

    context.Assert(response.Amount is null or >= 0, "Amount must not be negative.");
}

string GetFilename(AiResponse response)
{
    var date = string.IsNullOrWhiteSpace(response.DocumentDate)
        ? CurrentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : response.DocumentDate.Trim();
    var title = $"{date} {GetArea(response.Area)} {response.Title.Trim()}";
    return MarkdownHelper.SanitizeFilename(MarkdownHelper.AutoFixDate(title, CurrentDate));
}

string YamlQuote(string value) =>
    "\"" + value.Trim()
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n") + "\"";

string OptionalField(string key, string? value) =>
    string.IsNullOrWhiteSpace(value) ? "" : $"\n{key}: {value.Trim()}";

string Format(AiResponse response)
{
    var tags = response.Tags
        .Select(tag => tag.Trim().ToLowerInvariant().Replace(' ', '-'))
        .Distinct()
        .Select(tag => $"  - {YamlQuote(tag)}");

    var date = OptionalField("document_date", response.DocumentDate);
    var amount = OptionalField("amount", response.Amount?.ToString("F2", CultureInfo.InvariantCulture));

    return $"""
---
pdf: "[[{GetFilename(response)}.pdf]]"
counterparty: {YamlQuote(response.Counterparty)}
document_type: {YamlQuote(response.DocumentType)}
importance: {response.Importance}{date}{amount}
parent:
  - "[[{GetArea(response.Area)}]]"
tags:
{string.Join("\n", tags)}
---

{response.MarkdownBody.Trim()}
""";
}
