# Paperoni guide

Start with the [browser quick start](../README.md#get-started-with-docker-compose). The examples below use the same [Compose file](../docker-compose-example.yml). After editing `compose.yaml`, run `docker compose up -d` again.

## AI setup

Choose an OpenAI-compatible model that accepts images. Paperoni sends it the first `Ai__MaxPages` photos before cropping. Crop detection runs locally with OpenCV.

### Local model

Start your model server first. In the Compose service’s `environment` section, replace the endpoint and model with the values for your server. For example, a server running on the Docker host on port 2276 might use these settings.

```yaml
Ai__Endpoint: "http://host.docker.internal:2276"
Ai__Model: "qwen-3.6-35b-a3b-q4"
```

Keep the example’s `extra_hosts` entry so the container can resolve the host address. Make sure the model server accepts connections from Docker.

### Cloud model

Replace the local AI settings under `environment` with your provider’s endpoint, model name and API key reference. This example uses OpenCode Go.

```yaml
Ai__Endpoint: "https://opencode.ai/zen/go/v1"
Ai__Model: "qwen3.6-plus"
Ai__ApiKey: "${Ai__ApiKey:?Ai__ApiKey is required}"
```

Set the key in the shell where you run Compose. Keep it out of version control.

```bash
export Ai__ApiKey="your-api-key"
docker compose up -d
```

## Install without Docker

1. Download the [latest release](https://github.com/detachmode/Paperoni/releases/latest) for Windows (x64), Linux (x64 or arm64) or macOS (x64 or arm64).
2. Install the ASP.NET Core 10 runtime and extract the release.
3. In `appsettings.json`, set `Endpoint` and `Model` under `Ai`. Add `ApiKey` if required. For a local server on the same machine, use `localhost` in the endpoint.
4. Under `AlbumProcessing`, set `MarkdownOutputPath` and `PdfOutputPath` to writable folders.
5. Run the Paperoni executable from the extracted folder and open [the browser app](http://127.0.0.1:5080).

## Telegram

To accept photos through Telegram alongside the browser app, create a bot with [BotFather](https://t.me/BotFather). In the Compose example, change `Telegram__Enabled` to `"true"` and uncomment the `Telegram__BotToken` line. Then run the following commands.

```bash
export Telegram__BotToken="your-bot-token"
docker compose up -d
```

Send photos to the bot and check the same output folders. For a native install, set `BotToken` under `Telegram` in `appsettings.json`. Without an explicit `Enabled` setting, a nonblank token enables Telegram. Set `Enabled` to `false` to disable it while keeping the token.

## Using the browser app

### Edit pages

Drop files into the chat or use the camera on a phone. You can add any number of JPEG or PNG photos, up to 30 MB each. Add an optional **AI hint** to give the model context for the summary.

The PDF includes every page. By default, the model reads the first six pages to generate the filename and Markdown note. Set `Ai__MaxPages` to change this limit. Drag important pages to the front before sending. Large albums need more memory and temporary disk space. If you use a reverse proxy, check its request size limit.

Select a thumbnail to review the detected outline. If detection is uncertain, Paperoni keeps the full photo. Drag the corners or edges to adjust the crop, choose **Reset** to restore the recommendation or **Full** to keep the whole page. Rotate pages as needed and drag thumbnails to reorder them. Choose **Send** before leaving the draft.

### Preview or redo an album

Paperoni replies in the chat. Tap the document thumbnail, **PDF** or **Markdown** to preview or download the finished files. Close the preview to return to the same post. PDF pages use the same A4 layout as the download. Older albums use the browser's PDF viewer. Markdown preview displays front matter separately and disables HTML, external images and links.

**Redo album** runs the full pipeline again and replaces the published files. Select **Redo without auto-trim** to keep the full page for that run. Other image corrections still apply. The next run uses your configured crop mode.

### Library and storage

**All** combines recent albums and published documents. Use **Library** to find documents without a retained album. Paperoni pairs PDF and Markdown files by filename and checks the note’s `pdf` front matter for renamed files. A standalone PDF or note also appears. The list uses the date at the start of the filename when available, otherwise the file’s modification date.

Document cards show the first PDF page. Paperoni reuses the worker’s rendered page when available. For older PDFs it calls Poppler’s `pdftoppm` on demand and caches the result in `.pdf-thumbnails` under the working directory. Docker includes Poppler. For native installations, put `pdftoppm` on the application’s PATH to enable these previews.

Working directory cleanup (seven days by default) removes temporary previews, source photos and processing history. Published documents remain available for viewing and download while their files stay in the configured output folders. Redo requires retained source photos.

### Network access

The UI has no login. Anyone with access can read every retained album and published document and trigger AI requests. Keep it on a trusted machine. The Compose examples bind the published port to loopback. Other containers on the same Docker network can also reach the server.

## Configuration

Use double underscores in environment variables. For example, `Ai__Endpoint` corresponds to the `Endpoint` key inside the `Ai` section of `appsettings.json`.

### Required

| Setting | Description |
|---|---|
| `Ai__Endpoint` | OpenAI-compatible endpoint URL (local or cloud) |
| `Ai__Model` | Model name for your LLM |
| `AlbumProcessing__MarkdownOutputPath` | Where to save generated Markdown files |
| `AlbumProcessing__PdfOutputPath` | Where to save generated PDFs |

### Optional

| Setting | Default | Description |
|---|---|---|
| `Telegram__Enabled` | Off unless a token is set | Set to `false` for browser-only use or `true` to require a token |
| `Telegram__BotToken` | — | Bot token from BotFather, required when Telegram is enabled |
| `Web__Port` | `5080` | Local browser port. Set to 0 to disable the UI |
| `Web__Address` | `127.0.0.1` | Set to the host's LAN IPv4 address to allow phone access on a trusted network. Overrides container binding. Anyone who can reach this address can view and submit albums over unencrypted HTTP. |
| `Web__Container` | `false` | Listen on all interfaces inside Docker. Publish only to host loopback |
| `Web__AllowedHosts` | — | Additional HTTP hostnames or IPs separated by semicolons, without ports. For LAN or Tailscale links, list the addresses the dashboard uses. Host matching provides no authentication. Restrict the published port to trusted networks. |
| `Ai__ApiKey` | — | API key (required for remote/cloud endpoints) |
| `Ai__TimeoutSeconds` | `600` | Request timeout |
| `Ai__MaxPages` | `6` | Number of pages sent to the model, starting with the first page. Must be positive. |
| `Ai__MaxRetries` | `2` | Retries on failure |
| `Ai__ScriptFilePath` | `defaultPipeline.csx` | Path to the [pipeline script](#pipeline-script) |
| `Cropping__Mode` | `Auto` | `Auto` accepts high-confidence OpenCV crops. `OpenCvOnly` uses any detected outline. `Off` keeps full pages. |
| `Cropping__HighConfidenceThreshold` | `0.75` | OpenCV score cutoff for high-confidence crops |
| `Cropping__MediumConfidenceThreshold` | `0.45` | OpenCV score cutoff for medium-confidence crops |
| `ImageProcessing__CorrectionMode` | `AutoLevels` | PDF image correction mode: `AutoLevels` or `ShadowNormalized` |
| `AlbumProcessing__TestMode` | `false` | Route all output to `TestModeOutputPath` |
| `AlbumProcessing__TestModeOutputPath` | — | Output directory in test mode |
| `AlbumProcessing__WorkingDirectoryRetentionDays` | `7` | Days to keep per-album working directories (≤0 = never clean) |
| `PaperoniWorkingDirectory` | system temp | Root for per-album working directories |
| `Diagnostics__LogPath` | working directory | Log file directory |

## Pipeline Script

The C# pipeline script (`.csx`) controls how Paperoni extracts and formats each note.

- **Schema** — the JSON structure the model must return (define your own fields)
- **Prompt** — the system prompt and extraction rules
- **Filename** — how the LLM result maps to a safe filename
- **Format** — the Markdown output (including YAML frontmatter)
- **Validate** — optional custom validation that can ask the LLM to fix a parsed response

The default script is [`src/Paperoni/defaultPipeline.csx`](../src/Paperoni/defaultPipeline.csx). To customize, copy it and point `Ai:ScriptFilePath` to your copy.
The script is reloaded on every album, so changes take effect immediately. Also check the logs on startup to see if the script has compilation errors.

### Personal pipeline example

The [personal pipeline](../examples/personalPipeline.csx) uses a German prompt and generates notes with **Zusammenfassung** and **Wichtige Fakten** sections. It reads the filenames in an `Areas` folder to build the list of areas the LLM can choose from. For example, a match for `Auto.md` adds `Auto` to both output filenames and `[[Auto]]` to the note’s `parent` field. The model can leave the area blank.

Put one note per area in `Areas`. The folder must exist when Paperoni loads the script. The prompt includes cleaned filenames from every file directly in that folder, so use names you’re comfortable sharing with your LLM provider. The script does not read the notes’ contents.

For Docker Compose, save the script beside your Compose file and add these entries to the Paperoni service’s existing `volumes` list. Adjust the host path to your vault and leave `Ai__ScriptFilePath` at its default.

```yaml
- ./personalPipeline.csx:/app/defaultPipeline.csx:ro
- ./vault/Areas:/app/Areas:ro
```

For a native install, set `Ai__ScriptFilePath` to the script’s path and place or symlink `Areas` in Paperoni’s working directory.

### Script conventions

Required script conventions:

| Convention | Type | Description |
|---|---|---|
| `Schema` | `Type` | Record type used to generate the JSON schema for the LLM response |
| `Prompt` | `string` | Instructions sent to the LLM |
| `GetFilename(T)` | `string` | Maps the parsed LLM result to the base filename for `.md` and `.pdf` output |
| `Format(T)` | `string` | Maps the parsed LLM result to the final Markdown content |

Optional script convention:

| Convention | Type | Description |
|---|---|---|
| `Validate(T)` | `void` | Throws `ValidationException` when a parsed response is invalid. Paperoni sends the validation failures back to the LLM and retries according to `Ai__MaxRetries`. |

Example of the default Markdown output:

```markdown
---
pdf: "[[2025-06-05 Auto Smith Auto Repair Invoice.pdf]]"
counterparty: Smith Auto Repair
document_type: Invoice
importance: medium
amount: 114.0
parent:
  - "[[Car]]"
tags:
  - "invoice"
  - "repair"
  - "paid"
---

# Summary
Vehicle repair invoice for oil change and filter replacement...

# Key Facts
| Item | Amount |
|------|--------|
| Oil change | 89.00 |
| Filter | 25.00 |
```

## Building from source

```bash
dotnet test test/Paperoni.Tests/Paperoni.Tests.csproj
dotnet run --project src/Paperoni
```

Install the .NET 10 SDK and Node.js 24 with npm. The .NET build runs `npm ci` when needed, checks the TypeScript sources and embeds Vite’s production output in Paperoni. Published binaries and the Docker runtime only need .NET.

### Working on the UI

Run Paperoni on the default port (5080). In another terminal, start Vite with hot reload.

```bash
cd src/Paperoni.Web/Client
npm run dev
```

Open the local URL printed by Vite. Its development server proxies API calls to Paperoni. To run the browser tests from the same directory, use `npx playwright install chromium` once, then `npm test`. The tests use a production build and mock API responses, including uploads and AI requests. Set `PAPERONI_URL` to test the assets served by a running Paperoni instance instead of Vite preview.

## Technology stack

- **.NET 10** (Worker Service)
- **React 19, TypeScript, TanStack Query and Vite** — Embedded web UI
- **Telegram.Bot** — Telegram Bot API
- **OpenCvSharp** — Image processing (document detection, warp, auto-levels, shadow normalization)
- **Microsoft.Extensions.AI** + **OpenAI client** — LLM integration
- **QuestPDF** — PDF generation
