using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Paperoni.Ai;

var areasDir = Path.Combine(Environment.CurrentDirectory, "Areas");
var areaFiles = Directory.Exists(areasDir) ? Directory.GetFiles(areasDir, "*.md") : [];

var areas = areaFiles
    .Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

var areaLookup = areas.ToDictionary(
    name => Regex.Replace(name, @"[^\w\s-]", "").Trim(),
    name => name,
    StringComparer.OrdinalIgnoreCase);

var areasCleaned = areaLookup.Keys.ToList();

string? GetArea(string? areaCleaned) =>
    string.IsNullOrWhiteSpace(areaCleaned)
        ? null
        : areaLookup.TryGetValue(areaCleaned.Trim(), out var match) ? match : null;


[JsonConverter(typeof(JsonStringEnumConverter))]
enum DocImportance { High, Medium, Low }

record AIResponse(
	[property: Description("Format: Kategorie Gegenpart Tag1 Tag2")]
	string Title,

	[property: Description("3-6 relevante, kleingeschriebene Tags")]
	string[] Tags,

	[property: Description("Rechnung, Quittung, Vertrag, Brief, Garantie, Mahnung, etc.")]
	string DocumentType,

	string? Counterparty,

	[property: Description("Format YYYY-MM-DD. Nur wenn explizit im Dokument.")]
	string? DocumentDate,

	DocImportance Importance,

	[property: Description("Eine der vorgegebenen Areas, wenn nichts passt, leer lassen")]
	string? Area,

	[property: Description("Brutto-Endbetrag als Zahl, sonst null")]
	decimal? Amount,

	[property: Description("Markdown Inhalt mit folgendem vordefiniertem Layout")]
	string MarkdownBody

);

var Schema = typeof(AIResponse);


var Prompt = $"""
Du bist ein Dokumenten-Assistent für private Dokumenten-Verwaltung (Rechnung, Quittung, Vertrag, Brief, etc.). Extrahiere Daten aus dem vorliegenden Dokument in das definierte JSON-Schema.

### Regeln zur Extraktion
1. **Titel-Format**: `Kategorie Gegenpart Tag1 Tag2`
- Beispiel: `Rechnung MusterGmbH Werkstatt Reparatur`
- Maximal 8 Wörter.
2. **Beträge**: Immer den Brutto-Endbetrag als Dezimalzahl. Keine Währungssymbole.
3. **MarkdownBody**:
- Absolut präzise Zusammenfassung (ca. 50 Wörter).
- Tabellen für Artikelauflistungen oder Rechnungsdaten verwenden.
- Vor jeder Tabelle MUSS eine Leerzeile stehen.
4. **Validierung**: Wenn Daten nicht auffindbar sind, lasse sie null oder leer. Erfinde nichts.

### Area
Einer aus diesen: {string.Join(", ", areasCleaned)}

### Regeln für die Wichtigkeitsbewertung (importance)
- **high**: Betrag > 400 €, oder wichtige Verträge (Mietvertrag, Arbeitsvertrag), oder Garantie-/Gewährleistungsdokumente, oder Kündigungen/Mahnungen
- **medium**: Betrag 100 - 400 €, oder wiederkehrende Dokumente (Nebenkostenabrechnung), oder allgemeine Briefe mit Relevanz
- **low**: Kleinstbeträge, oder Werbung, oder rein informative Dokumente ohne finanzielle/vertragliche Relevanz


### Kontext
Aktuelles Datum: {CurrentDate:yyyy-MM-dd HH:mm:ss}
{(Captions.Count > 0 ? $"Zusätzliche Anweisungen vom Benutzer: {string.Join(" | ", Captions)}" : "")}

### Markdown Layout
# Zusammenfassung
(ca. 50 Wörter)

# Wichtige Fakten
(Extrahiere wichtige Fakten aus dem Dokumente.
Benutze Markdown Tabellen, wenn im Dokument Daten in Tabellen vorliegen, oder im Fall einer Rechnung,
dann die einzelnen Artikel als Tabelle)

""";

void Validate(AIResponse response, ValidationContext context)
{
    context.Assert(!string.IsNullOrWhiteSpace(response.Title),
        "Title darf nicht leer sein. Verwende das Format: Kategorie Gegenpart Tag1 Tag2.");
    context.Assert(!string.IsNullOrWhiteSpace(response.DocumentType),
        "DocumentType darf nicht leer sein.");
    context.Assert(!string.IsNullOrWhiteSpace(response.MarkdownBody),
        "MarkdownBody darf nicht leer sein und muss Zusammenfassung sowie wichtige Fakten enthalten.");
    context.Assert(response.Tags is { Length: >= 3 and <= 6 },
        "Tags muss 3 bis 6 relevante Tags enthalten.");

    if (response.Tags is not null)
    {
        context.Assert(response.Tags.All(tag => !string.IsNullOrWhiteSpace(tag)),
            "Tags duerfen keine leeren Eintraege enthalten.");
    }

    if (!string.IsNullOrWhiteSpace(response.DocumentDate))
    {
        context.Assert(Regex.IsMatch(response.DocumentDate.Trim(), @"^\d{4}-\d{2}-\d{2}$"),
            "DocumentDate muss im Format YYYY-MM-DD angegeben werden, oder leer bleiben wenn kein Datum sichtbar ist.");
    }

    if (response.Amount.HasValue)
    {
        context.Assert(response.Amount.Value >= 0,
            "Amount darf nicht negativ sein.");
    }

    if (!string.IsNullOrWhiteSpace(response.Area))
    {
        context.Assert(GetArea(response.Area) is not null,
            $"Area muss leer sein oder exakt einer der vorgegebenen Areas entsprechen: {string.Join(", ", areasCleaned)}.");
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
    var area = GetArea(response.Area);

    var date = string.IsNullOrWhiteSpace(response.DocumentDate)
        ? CurrentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : response.DocumentDate.Trim();
    var parts = new[] { date, area, response.Title.Trim() }
        .Where(p => !string.IsNullOrWhiteSpace(p));

    string safeTitle = string.Join(" ", parts);
    return MarkdownHelper.SanitizeFilename(MarkdownHelper.AutoFixDate(safeTitle, CurrentDate));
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
