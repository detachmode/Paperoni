# Paperoni

Paperoni is a self-hosted service that ingests photo albums from the built-in web app or optional Telegram bot, produces AI-written Markdown summaries and document-corrected PDFs, and publishes them to configurable output directories.

## Language

**Album**:
A set of photos uploaded via the web app or sent together as a Telegram media group (collected with a 2-second debounce), and processed as a single unit.
_Avoid_: Message group, batch

**AlbumId**:
The primary key throughout the pipeline — a positive incremental integer starting from 1 for all albums (web uploads and optional Telegram uploads alike), allocated as `maxExistingId + 1`. Keys the working directory, web routes, span tags, and per-album log routing.
_Avoid_: msgId, MessageId

**UserInstruction**:
Optional user-provided instructions for the AI attached to an **Album** (entered in the web UI or sent as a Telegram caption). Stored in `MetaData.json` and passed to the **Pipeline Script** via `UserInstructions`.
_Avoid_: Caption (except when referring specifically to Telegram's incoming message field)

**Photo**:
A single source image file belonging to an **Album** (uploaded via the web app or received from Telegram).
_Avoid_: Image (use Photo for source album pages; Image is acceptable in OpenCV/processing contexts)

**Working Directory**:
A per-album folder on disk (`{PaperoniWorkingDirectory}/{albumId}/`) where source photos, `MetaData.json`, AI response, `PipelineResult.json`, and the generated PDF live during processing.

**Pipeline Script**:
A C# script (`.csx`) that defines the schema, prompt, optional validation, filename logic, and output format for the pipeline. Loaded fresh on every album processing cycle. Must define four conventions: `Schema` (Type), `Prompt` (string), `GetFilename` (method), and `Format` (method), plus an optional `Validate` method.
_Avoid_: Config file, template, extension

**Pipeline Result**:
A JSON file (`PipelineResult.json`) persisted in the **Working Directory** containing the deserialized LLM record and the computed filename. Used for retry/delete operations without re-executing the pipeline script.

**PDF**:
The final A4 document combining all processed photos, one per page with 1cm margins. Generated via QuestPDF after the OpenCV correction pipeline.

**Processed Image**:
A photo that has passed through the OpenCV pipeline: optional perspective warp (from user-confirmed corners) and grayscale auto-levels correction (skipped when `KeepOriginal` is set), encoded for PDF embedding.

**Telegram Replier**:
An optional component (active when Telegram is enabled and `MetaData.Telegram` is present) that edits the bot's reply message with progress status and reacts to the source Telegram message.
_Avoid_: Notifier, status updater

**File Publisher**:
A component that writes pipeline output to a configured destination. The Markdown publisher writes a string directly; the PDF publisher copies a file from the **Working Directory**. Registered as two keyed singletons — one for Markdown (`PublisherTarget.Markdown`) and one for PDF (`PublisherTarget.Pdf`).

**ActivityScope**:
A null-safe wrapper around `System.Diagnostics.Activity` that auto-tags `AlbumId` from the ambient **AlbumIdAccessor**,
provides fluent `SetTag`, and is managed by `Tracer.TraceAsync<T>()` / `Tracer.TraceAsync<T, TResult>()` which
automatically set `Ok` on success and `Error` on exception.
_Avoid_: Manual `Tracer.StartActivity<T>()` + `?.SetTag` + `?.SetStatus` pattern (use `TraceAsync` instead).

**AlbumIdAccessor**:
A singleton service that flows the current **AlbumId** through async context via `AsyncLocal<int?>`. Used by **ActivityScope** to auto-tag all spans without manual wiring.
_Avoid_: Passing `msgId` as a parameter to every trace call.

## Relationships

- An **Album** is composed of one or more **Photos**
- An **Album** has exactly one **Working Directory**
- A **Working Directory** contains the raw **Photos**, the LLM raw response, the **Pipeline Result**, and the **PDF**
- Processing an **Album** produces one formatted output (Markdown) and one **PDF**
- The **Pipeline Script** defines the LLM schema, prompt, filename, and output format
- The **Pipeline Result** stores the LLM record and computed filename for retry/delete without re-running the script
- The Markdown output is published via the **File Publisher** (Markdown target)
- The **PDF** is published via the **File Publisher** (PDF target)
- The **Telegram Replier** optionally sends progress updates for Telegram-sourced albums (identified by `Telegram` metadata in `MetaData.json`)

## Example dialogue

> **Dev:** "If an **Album** has no **UserInstruction**, does the formatted output still get written?"
> **User:** "Yes — the **Pipeline Script** determines how user instructions are included. The pipeline injects `UserInstructions` as script globals regardless."

## Flagged ambiguities

- "Image" was used to mean both a source **Photo** and the **Processed Image** after OpenCV — these are distinct pipeline stages.
