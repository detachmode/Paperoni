<h1 align="center">
  <img src="src/Paperoni.Web/icon.svg" width="96" height="96" alt="Paperoni icon">
  <br>
  Paperoni
</h1>

<p align="center">
  <strong>Turn phone photos of receipts, invoices, and letters into automatically named A4 PDFs and structured Markdown notes.</strong>
</p>

<p align="center">
  <a href="https://github.com/detachmode/Paperoni/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/detachmode/Paperoni/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://github.com/detachmode/Paperoni/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/detachmode/Paperoni"></a>
  <a href="https://github.com/detachmode/Paperoni/releases"><img alt="Release downloads" src="https://img.shields.io/github/downloads/detachmode/Paperoni/total"></a>
  <a href="https://github.com/detachmode/Paperoni/pkgs/container/paperoni"><img alt="Docker image on GHCR" src="https://img.shields.io/badge/Docker-GHCR-2496ED?logo=docker&amp;logoColor=white"></a>
  <a href="#building-from-source"><img alt=".NET 11" src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&amp;logoColor=white"></a>
</p>

<p align="center">
  <a href="#run-with-docker-compose">Docker Quickstart</a> ·
  <a href="#ai-setup">AI Setup</a> ·
  <a href="#pipeline-script">Pipeline Script</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#install-without-docker">Native Install</a>
</p>

<p align="center">
  <img src="docs/hero-mobile.png" width="100%" alt="Paperoni mobile web app turning a scanned document into a straightened A4 PDF and a structured Markdown note in Obsidian">
</p>

---

Paperoni is a self-hosted document scanner that turns photos of receipts, invoices, and letters into clean A4 PDFs and
structured Markdown notes. **Paperoni requires a vision-capable LLM with an OpenAI-compatible API.**

Upload photos through the built-in web app or send them to the optional Telegram bot.

## How the default pipeline works

You never have to type a filename, date, or category yourself. Upload your photos and Paperoni handles the rest:

- **PDF assembly**: Straightens and combines every scanned page into a single A4 PDF.
- **Metadata & note generation**: The LLM reads the first 6 pages by default (adjust `Ai__MaxPages` depending on your
  model), extracts the document date, identifies the counterparty, assigns an area (such as Finance, Health, or
  Insurance), generates 3–6 relevant tags, and writes a Markdown note with a concise summary and extracted key facts.
- **Automatic filenames**: Using the counterparty and a few keywords, the LLM suggests a short title, and Paperoni
  prefixes it with the document date and area to name both files automatically (falling back to today's date if the
  document date is missing or in the future):

```text
2025-06-05 Vehicles Smith Auto Repair Invoice.pdf
2025-06-05 Vehicles Smith Auto Repair Invoice.md
```

Everything is written as plain `.pdf` and `.md` files on disk. There is no proprietary database, so you can point the
output folders directly at an Obsidian vault.

> You can customize the Markdown structure, prompt, validation rules, and filename pattern in [
> `defaultPipeline.csx`](src/Paperoni/defaultPipeline.csx). See [Pipeline script](#pipeline-script) for details.
>
> For a real-world example, see [my personal pipeline](examples/personalPipeline.csx). It uses the filenames in my
> Obsidian `Areas` folder to choose a parent note.

### Example Markdown note

For every document you scan, Paperoni saves a matching A4 PDF and Markdown note with YAML frontmatter, wikilinks, a
concise summary, and extracted key facts:

```markdown
---
pdf: "[[2025-06-05 Vehicles Smith Auto Repair Invoice.pdf]]"
counterparty: "Smith Auto Repair"
document_type: "Invoice"
importance: medium
document_date: 2025-06-05
amount: 114.00
parent:
  - "[[Vehicles]]"
tags:
  - "invoice"
  - "repair"
  - "paid"
---

# Summary
Vehicle repair invoice for an oil change and filter replacement at Smith Auto Repair.

# Key Facts

| Item | Amount |
|------|--------|
| Oil change | 89.00 |
| Filter | 25.00 |
```

## Highlights

- **Zero manual naming**: Skip typing filenames, dates, or tags—Paperoni reads each document and automatically names
  and organizes both the PDF and Markdown note.
- **Browser scanner and library**: Drop JPEG or PNG photos or snap pages from your phone camera. Drag thumbnails to
  reorder pages, adjust detected crop corners or rotation, preview PDFs and Markdown side by side, and search across
  notes.
- **Ask AI**: Ask questions across your scanned Markdown library directly in the browser, with optional separate model
  settings for chat.
- **Local or cloud vision models**: Works with any OpenAI-compatible endpoint that accepts images (such as llama.cpp,
  Ollama, vLLM, or cloud providers).
- **Local image cleanup**: OpenCV edge detection, perspective warp, auto-levels or shadow normalization, and A4 PDF
  assembly via QuestPDF.
- **Customizable C# pipeline**: Edit [`defaultPipeline.csx`](src/Paperoni/defaultPipeline.csx) to tailor fields, areas,
  validation retries, and note formatting. Changes reload automatically on the next scan.
- **Optional Telegram bot**: Send photo albums from Telegram into the same processing pipeline and output folders.
- **Multilingual UI**: Ships with English, Deutsch, Español, Français, Italiano, Português, 日本語, and 中文.

<p align="center">
  <img src="docs/hero-desktop.png" width="100%" alt="Paperoni desktop two-panel web app showing the document library grid alongside a Markdown preview">
</p>

## Run with Docker Compose

You need Docker Compose and an OpenAI-compatible vision model (local or cloud). Telegram is disabled by default.

1. Save [`docker-compose-example.yml`](docker-compose-example.yml) as `compose.yaml` in an empty folder.
2. Update `Ai__Endpoint` and `Ai__Model` for your model (see [AI setup](#ai-setup) below).
3. Start Paperoni:

```bash
docker compose up -d
```

4. Open [http://127.0.0.1:5080](http://127.0.0.1:5080) on the same machine.

Finished files are written to `./output/pdf` and `./output/markdown`.

> **Privacy and network access:** Paperoni sends the first `Ai__MaxPages` photos to your AI provider before cropping.
> The web app has no login: anyone who can reach it can read scanned documents and trigger AI requests. Keep it bound to
> loopback (`127.0.0.1`) or on a trusted private network (such as a home LAN or Tailscale).

## AI setup

Paperoni uses `Ai__Endpoint`, `Ai__Model`, and optionally `Ai__ApiKey` for document extraction.

### Local model

Start your local OpenAI-compatible server first (for example, `llama-server`). Point `compose.yaml` to the Docker host
and keep the `extra_hosts` entry from [`docker-compose-example.yml`](docker-compose-example.yml) so the container can
reach it:

```yaml
environment:
  Ai__Endpoint: "http://host.docker.internal:2276"
  Ai__Model: "qwen-3.6-35b-a3b-q4"
```

Make sure your model server listens on an interface reachable from Docker.

### Cloud model

Set your provider's endpoint, model name, and API key:

```yaml
environment:
  Ai__Endpoint: "https://opencode.ai/zen/go/v1"
  Ai__Model: "qwen3.6-plus"
  Ai__ApiKey: "your-api-key"
```

### Separate model for Ask AI (optional)

By default, **Ask AI** reuses `Ai__Endpoint`, `Ai__Model`, and `Ai__ApiKey`. To use a different (for example, faster
text-only) model for library chat, set `Ai__ChatEndpoint`, `Ai__ChatModel`, and `Ai__ChatApiKey`.

## Scanning and managing documents

1. **Add pages**: Drop JPEG or PNG photos into the chat or use the camera button on a phone. Add optional
   **Instructions** to pass extra context into the prompt.
2. **Review crop and order**: Drag thumbnails to reorder pages—place key pages first since the model reads the first
   `Ai__MaxPages` pages (6 by default) while the PDF includes every page. Select any thumbnail to inspect the detected
   outline, drag corners or edges, rotate the page, **Reset** to the detected crop, or choose **Full** to keep the whole
   photo. If edge detection is uncertain, Paperoni keeps the full photo.
3. **Process and preview**: Choose **Send**. Paperoni replies in the chat with the finished document. Open it to preview
   or download the A4 PDF and Markdown note (Markdown preview shows frontmatter separately and disables HTML, external
   images, and links).
4. **Redo when needed**: Use **Redo album** to rerun the pipeline and overwrite the published files, or **Redo without
   auto-trim** to keep full pages for that run while still applying other image corrections (requires retained source
   photos).
5. **Browse and search**: Switch between **All** and **Library** to browse older published documents (paired by filename
   or the note's `pdf` frontmatter, including standalone PDFs or notes, sorted by filename date or modification time),
   search Markdown content, or use **Ask AI** to query across your notes.

Temporary working directories (source photos, previews, and logs) are cleaned up after 7 days by default; published PDFs
and Markdown files remain in your output folders.

## Optional: Telegram bot

To scan documents by sending photo albums to a Telegram bot alongside the web app:

1. Create a bot with [BotFather](https://t.me/BotFather) and copy the token.
2. In `compose.yaml`, set `Telegram__Enabled: "true"` and set `Telegram__BotToken` to your token.
3. Restart the container:

```bash
docker compose up -d
```

For native installs, set `Telegram:BotToken` in `appsettings.json`. Any non-blank token enables Telegram unless
`Telegram:Enabled` is explicitly `false`.

## Pipeline script

Document extraction and Markdown formatting are defined by a C# script (`.csx`), defaulting to [
`src/Paperoni/defaultPipeline.csx`](src/Paperoni/defaultPipeline.csx). To customize it, copy the file and either:

- Mount it in `compose.yaml` as `./pipeline.csx:/app/defaultPipeline.csx:ro`, or
- Point `AlbumProcessing__ScriptFilePath` to your copy.

Paperoni reloads the script on every album, so edits take effect without restarting. Check startup logs if a script
fails to compile. See [docs/pipeline.md](docs/pipeline.md) for the full scripting guide, available globals, and helpers.

| Convention                                | Required | Purpose                                                                                      |
|-------------------------------------------|----------|----------------------------------------------------------------------------------------------|
| `Schema` (`Type`)                         | Yes      | Record type used to generate the JSON schema for the model response                          |
| `Prompt` (`string`)                       | Yes      | System prompt and extraction rules (has access to `CurrentDate` and `UserInstructions`)      |
| `GetFilename(T)` (`string`)               | Yes      | Maps the parsed response to a safe base filename for `.pdf` and `.md`                        |
| `Format(T)` (`string`)                    | Yes      | Renders the final Markdown file (including YAML frontmatter)                                 |
| `Validate(T, ValidationContext)` (`void`) | No       | Asserts custom rules; failures are sent back to the model and retried up to `Ai__MaxRetries` |

## Configuration

Use double underscores (`__`) in environment variables to map nested keys from `appsettings.json` (for example,
`Ai__Endpoint` maps to `Ai:Endpoint`).

### Core settings

| Setting                               | Default               | Description                                                                                                             |
|---------------------------------------|-----------------------|-------------------------------------------------------------------------------------------------------------------------|
| `Ai__Endpoint`                        | Required              | OpenAI-compatible vision endpoint URL (local or cloud)                                                                  |
| `Ai__Model`                           | Required              | Model name for document extraction                                                                                      |
| `Ai__ApiKey`                          | None                  | API key (required for remote providers)                                                                                 |
| `AlbumProcessing__MarkdownOutputPath` | Required              | Output directory for generated `.md` notes                                                                              |
| `AlbumProcessing__PdfOutputPath`      | Required              | Output directory for generated `.pdf` files                                                                             |
| `Telegram__Enabled`                   | Off unless token set  | `false` for browser-only use, `true` to require a bot token                                                             |
| `Telegram__BotToken`                  | None                  | Bot token from BotFather                                                                                                |
| `Web__Port`                           | `5080`                | Browser UI port (`0` disables the web UI)                                                                               |
| `Web__Address`                        | `127.0.0.1`           | Bind address (set to a LAN IPv4 address for phone access on a trusted network; overrides `Web__Container`)              |
| `Web__AllowedHosts`                   | `localhost;127.0.0.1` | Extra allowed HTTP hostnames or IPs separated by `;` (no ports), e.g. for LAN or Tailscale (provides no authentication) |
| `AlbumProcessing__ScriptFilePath`     | `defaultPipeline.csx` | Path to the C# pipeline script                                                                                          |

<details>
<summary><strong>All optional and tuning settings</strong></summary>

| Setting                                          | Default           | Description                                                                                                  |
|--------------------------------------------------|-------------------|--------------------------------------------------------------------------------------------------------------|
| `Ai__ChatEndpoint`                               | `Ai__Endpoint`    | Separate OpenAI-compatible endpoint for Ask AI chat                                                          |
| `Ai__ChatModel`                                  | `Ai__Model`       | Separate model name for Ask AI chat                                                                          |
| `Ai__ChatApiKey`                                 | `Ai__ApiKey`      | Separate API key for Ask AI chat                                                                             |
| `Ai__TimeoutSeconds`                             | `600`             | Request timeout in seconds                                                                                   |
| `Ai__MaxPages`                                   | `6`               | Number of pages sent to the model, starting with the first page. Must be positive.                           |
| `Ai__MaxRetries`                                 | `2`               | Retries on LLM or validation failure                                                                         |
| `Web__Container`                                 | `false`           | Listen on all interfaces inside Docker (publish only to host loopback)                                       |
| `Cropping__Mode`                                 | `Auto`            | `Auto` accepts high-confidence OpenCV crops. `OpenCvOnly` uses any detected outline. `Off` keeps full pages. |
| `Cropping__HighConfidenceThreshold`              | `0.75`            | OpenCV score cutoff for high-confidence crops                                                                |
| `Cropping__MediumConfidenceThreshold`            | `0.45`            | OpenCV score cutoff for medium-confidence crops                                                              |
| `ImageProcessing__CorrectionMode`                | `AutoLevels`      | PDF image correction mode: `AutoLevels`, `ShadowNormalized`, or `None`                                       |
| `AlbumProcessing__WorkingDirectoryRetentionDays` | `7`               | Days to retain per-album working directories (`<= 0` keeps forever)                                          |
| `AlbumProcessing__TestMode`                      | `false`           | Route all output to `TestModeOutputPath`                                                                     |
| `AlbumProcessing__TestModeOutputPath`            | None              | Output directory when test mode is enabled                                                                   |
| `PaperoniWorkingDirectory`                       | `~/.paperoni`     | Root folder for per-album working directories and cached PDF thumbnails                                      |
| `Diagnostics__LogPath`                           | Working directory | Directory for log files                                                                                      |

</details>

## Install without Docker

> **Note:** Native installs without Docker are currently untested. Docker Compose is the recommended way to run
> Paperoni.

1. Download the [latest release](https://github.com/detachmode/Paperoni/releases/latest) for Windows (`x64`), Linux
   (`x64` / `arm64`), or macOS (`x64` / `arm64`).
2. Install the **ASP.NET Core 10 runtime** and extract the archive.
3. Edit `appsettings.json` to configure `Ai` (`Endpoint`, `Model`, and optional `ApiKey`) and `AlbumProcessing`
   (`MarkdownOutputPath` and `PdfOutputPath`).
4. Optional: put Poppler's `pdftoppm` on your `PATH` to generate thumbnail previews for older PDFs in the library (the
   Docker image already includes Poppler).
5. Run the `Paperoni` executable and open [http://127.0.0.1:5080](http://127.0.0.1:5080).

## Building from source

Requires the **.NET 11 SDK** and **Node.js 24** (with npm). The .NET build installs frontend dependencies when needed,
type-checks the React/TypeScript app, and embeds Vite's production bundle into the binary.

```bash
dotnet test test/Paperoni.Tests/Paperoni.Tests.csproj
dotnet run --project src/Paperoni
```

### Project layout

- `Paperoni` starts the daemon or a worker and packages the configuration and pipeline script.
- `Paperoni.AlbumProcessing` owns the album queue consumer, worker execution, storage, publishing, and document library.
- `Paperoni.Web` hosts the optional HTTP server. Routes live under `Features/`, and `Build/Client.targets` builds and
  embeds the React app from `Client/`.
- `Paperoni.Telegram` collects photos and implements the progress notifications defined in `Paperoni.Contract`.

### Integration tests

Each [Reqnroll feature](test/Paperoni.IntegrationTests/Features) describes one capability, such as album retries or
document search.
[Step definitions](test/Paperoni.IntegrationTests/StepDefinitions) share state within a scenario. Each scenario gets a
fresh workspace.

- `@web` starts the HTTP server in process with a fake chat client. Scenarios control when the queue starts processing
  uploads.
- `@daemon` launches Paperoni and its worker subprocesses with Telegram disabled. A local HTTP server streams scripted
  AI responses.

Run both groups from the repository root with `dotnet test test/Paperoni.IntegrationTests`.
To run a single group or feature, use an xUnit filter.

```bash
dotnet test test/Paperoni.IntegrationTests --filter Category=web
dotnet test test/Paperoni.IntegrationTests --filter Category=daemon
dotnet test test/Paperoni.IntegrationTests --filter "FeatureTitle=Album retry"
```

To include the Chromium lifecycle test, install the browser once and point the test runner at the client directory.
The .NET build installs the client dependencies.

```bash
dotnet build test/Paperoni.IntegrationTests
(cd src/Paperoni.Web/Client && npx playwright install chromium)
PAPERONI_BROWSER_CLIENT="$PWD/src/Paperoni.Web/Client" dotnet test test/Paperoni.IntegrationTests
```

CI runs both scenario groups on Linux, Windows and macOS. Linux also runs Chromium against the embedded client
and the separate mocked UI suite. The browser test uploads and deletes documents in the fixture's temporary workspace.

The **Live AI tests** workflow runs manually and uses the `AI_API_KEY` repository secret. Running
`dotnet test test/Paperoni.RealAi.Tests` or testing the full solution also includes live scenarios.
They send test prompts and sample images to `AI_ENDPOINT` (default `http://localhost:2276`).
Set `AI_MODEL` to choose a model and `AI_API_KEY` for an explicitly configured provider.

### Frontend development

With Paperoni running on port `5080`, start Vite in a second terminal (API requests proxy to Paperoni automatically):

```bash
cd src/Paperoni.Web/Client
npm run dev
```

To run the Playwright browser tests from `src/Paperoni.Web/Client`:

```bash
npx playwright install chromium
npm test
```

## Tech stack

- **.NET 11** Worker Service and embedded ASP.NET Core web server
- **React 19, TypeScript, TanStack Query, Vite, and PDF.js** for the browser app
- **OpenCvSharp** for page edge detection, perspective warp, and image correction
- **Microsoft.Extensions.AI** + **OpenAI SDK** for vision extraction and Ask AI tool calling
- **QuestPDF** for A4 PDF generation
- **Telegram.Bot** for optional Telegram ingestion
