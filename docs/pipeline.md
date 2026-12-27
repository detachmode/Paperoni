# Pipeline script (`.csx`)

Paperoni uses a C# script (`.csx`) to define what the vision model extracts from each scanned document, how the response
is validated, how output files are named, and how the final Markdown note is formatted.

The built-in script is [`src/Paperoni/defaultPipeline.csx`](../src/Paperoni/defaultPipeline.csx). For a real-world
customization that reads parent notes from an Obsidian `Areas` folder, see [
`examples/personalPipeline.csx`](../examples/personalPipeline.csx).

## How it works

Paperoni compiles and runs your script with Roslyn on every album, so edits take effect on the next scan without
restarting. The script is also compiled once at startup so syntax errors show up in the logs immediately.

For each album, Paperoni runs the following steps:

1. **Load script**: Runs the script with per-album globals (`CurrentDate`, `UserInstructions`, `Log`, `Logger`) to
   collect `Schema`, `Prompt`, `GetFilename`, `Format`, and optional `Validate`.
2. **Extract with LLM**: Generates a JSON Schema from `Schema` and sends `Prompt` together with the first `Ai__MaxPages`
   photos to your vision model.
3. **Deserialize & validate**: Parses the JSON response into `Schema` (using `JsonSerializerOptions.Web`, which is
   case-insensitive) and calls `Validate`, if defined. If deserialization or validation fails, Paperoni sends the error
   messages back to the model and retries up to `Ai__MaxRetries` times.
4. **Name & format**: Calls `GetFilename` to obtain the base filename for both `<name>.pdf` and `<name>.md`, then calls
   `Format` to produce the Markdown file content.

### Using a custom script

Copy [`src/Paperoni/defaultPipeline.csx`](../src/Paperoni/defaultPipeline.csx) and either:

- **Docker**: Mount it over the default in `compose.yaml`:
  ```yaml
  volumes:
    - ./pipeline.csx:/app/defaultPipeline.csx:ro
  ```
- **Path setting**: Point `AlbumProcessing__ScriptFilePath` (or `AlbumProcessing:ScriptFilePath` in `appsettings.json`) to your script.

> **Tip:** You can also point `AlbumProcessing__ScriptFilePath` at a Markdown file (`.md`). Paperoni extracts every ```` ```cs ````
> fenced code block in order and maps compiler and runtime error line numbers back to the original `.md` file.

## Required and optional conventions

| Symbol        | Required | Signature                                              | Purpose                                                                                    |
|---------------|----------|--------------------------------------------------------|--------------------------------------------------------------------------------------------|
| `Schema`      | Yes      | `Type`                                                 | Record or class type used to generate the JSON schema and deserialize the model's response |
| `Prompt`      | Yes      | `string`                                               | Instructions sent to the vision model alongside the document images                        |
| `GetFilename` | Yes      | `string GetFilename(T response)`                       | Returns the base filename (no extension, no directory path) used for both `.pdf` and `.md` |
| `Format`      | Yes      | `string Format(T response)`                            | Returns the full Markdown note content (including YAML frontmatter)                        |
| `Validate`    | No       | `void Validate(T response, ValidationContext context)` | Runs custom checks; any failed assertions are sent back to the model on retry              |

`T` in `GetFilename`, `Format`, and `Validate` must match the type assigned to `Schema`.

### Schema attributes

You can annotate your `Schema` record properties to guide the generated JSON schema and deserialization:

- `[property: Description("...")]` (`System.ComponentModel`) — adds a description to the JSON schema field.
- `[property: JsonRequired]` (`System.Text.Json.Serialization`) — marks a property as required during deserialization.
- `[JsonConverter(typeof(...))]` (`System.Text.Json.Serialization`) — customizes enum or value serialization (for
  example, `JsonStringEnumConverter` for string enums).

## Available globals

These variables are injected into every script automatically (no `using` needed):

| Global             | Type             | Description                                                                                                                             |
|--------------------|------------------|-----------------------------------------------------------------------------------------------------------------------------------------|
| `CurrentDate`      | `DateTime`       | Local date and time when the album is processed (`DateTime.Now`). Useful in `Prompt` and as a fallback date in `GetFilename`.           |
| `UserInstructions` | `List<string>`   | User-provided instructions (from the web UI) or Telegram album captions for the current album. Empty if none were provided.             |
| `Log`              | `Action<object>` | Logs to the `PipelineScript.Local` logger. Strings and primitives are logged as-is; objects and records are pretty-printed as JSON.     |
| `Logger`           | `ILogger`        | Standard `Microsoft.Extensions.Logging.ILogger` (`PipelineScript.Local`) for structured logging (`LogInformation`, `LogWarning`, etc.). |

## Available helpers

### `MarkdownHelper` (pre-imported from `Paperoni.AlbumProcessing.Scripting`)

| Method             | Signature                                                | Description                                                                                                                                                                                                                                               |
|--------------------|----------------------------------------------------------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `SanitizeFilename` | `string SanitizeFilename(string title)`                  | Replaces characters invalid in filenames (`< > : " / \ \| ? *` and ASCII control characters `0–31`) with `_`.                                                                                                                                             |
| `AutoFixDate`      | `string AutoFixDate(string title, DateTime? now = null)` | Checks whether `title` starts with a valid date in its first 10 characters (`yyyy-MM-dd`). If missing, prefixes today's date (`yyyy-MM-dd `); if the date is in the future relative to `now` (defaults to `DateTime.Now`), replaces it with today's date. |

### `ValidationContext` (global namespace)

Passed as the second parameter to `Validate(T response, ValidationContext context)`:

| Member        | Signature                                     | Description                                                                                                                   |
|---------------|-----------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------|
| `Assert`      | `void Assert(bool condition, string message)` | Records `message` as a validation failure when `condition` is `false`. All recorded failures are sent back to the LLM to fix. |
| `Failures`    | `IReadOnlyList<string>`                       | All failure messages recorded so far.                                                                                         |
| `HasFailures` | `bool`                                        | `true` if at least one assertion failed.                                                                                      |

## Pre-imported namespaces

The following namespaces are imported automatically in every script:

- `System`
- `System.Collections.Generic`
- `System.Linq`
- `System.ComponentModel`
- `Microsoft.Extensions.Logging`
- `Paperoni.AlbumProcessing.Scripting`

You can import any other standard .NET namespace (such as `System.Globalization`, `System.IO`,
`System.Text.Json.Serialization`, `System.Text.RegularExpressions`) with regular `using` directives at
the top of the file.

## Minimal example

```csharp
using System.ComponentModel;
using System.Globalization;

public record Doc(
    [property: Description("Short descriptive title without date")]
    string Title,
    [property: Description("Document date in YYYY-MM-DD format, or null")]
    string? DocumentDate,
    [property: Description("Concise Markdown summary")]
    string Summary
);

var Schema = typeof(Doc);

var Prompt = $"""
Extract the document title, date, and a concise Markdown summary.
Current date: {CurrentDate:yyyy-MM-dd}
{(UserInstructions.Count > 0 ? $"Additional instructions from user: {string.Join(" | ", UserInstructions)}" : "")}
""";

void Validate(Doc doc, ValidationContext context)
{
    context.Assert(!string.IsNullOrWhiteSpace(doc.Title), "Title must not be empty.");
    context.Assert(!string.IsNullOrWhiteSpace(doc.Summary), "Summary must not be empty.");
}

string GetFilename(Doc doc)
{
    var date = string.IsNullOrWhiteSpace(doc.DocumentDate)
        ? CurrentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : doc.DocumentDate.Trim();
    return MarkdownHelper.SanitizeFilename(
        MarkdownHelper.AutoFixDate($"{date} {doc.Title.Trim()}", CurrentDate));
}

string Format(Doc doc) => $"""
---
pdf: "[[{GetFilename(doc)}.pdf]]"
---

{doc.Summary.Trim()}
""";
```
