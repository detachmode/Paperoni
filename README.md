<h1 align="center">
  <img src="src/Paperoni/icon.svg" width="96" height="96" alt="">
  <br>
  Paperoni
</h1>

<p align="center">
  <a href="https://github.com/detachmode/Paperoni/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/detachmode/Paperoni/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://github.com/detachmode/Paperoni/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/detachmode/Paperoni"></a>
  <a href="https://github.com/detachmode/Paperoni/releases"><img alt="Release downloads" src="https://img.shields.io/github/downloads/detachmode/Paperoni/total"></a>
  <a href="https://github.com/detachmode/Paperoni/pkgs/container/paperoni"><img alt="Docker image on GHCR" src="https://img.shields.io/badge/Docker-GHCR-2496ED?logo=docker&amp;logoColor=white"></a>
  <a href="#building-from-source"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white"></a>
</p>

Upload photos in your browser or send them to the Telegram bot. Paperoni generates a Markdown note and an A4 PDF for each album.

## Review albums in the browser

Open [Paperoni](http://127.0.0.1:5080) on the machine running the app. The chat opens at the newest album. Scroll up to read older posts or choose **Latest** to return to the bottom.

Use **Add photos**, drop files onto the chat or tap the camera button on a phone. Add up to 20 JPEG or PNG images and keep the request under 30 MB. The caption and draft thumbnails stay at the bottom while you scroll.

Tap a thumbnail to open the editor. Paperoni uses **Lines** for local OpenCV edge detection. If the boundary is uncertain or the crop would stretch the page too far, the editor keeps the full photo. You can still select a suggested outline or adjust the corners manually. Drag the corners or focus one and use the arrow keys. The reset button restores the detected outline and the crop button toggles cropping on that page. The arrows move the page in the filmstrip. Tap **Done** to return to your draft. Drafts stay in the current tab until you submit or reload.

In **Scan settings**, choose **Keep full pages** to bypass all crops for this run. Tap **Send** to generate the PDF and Markdown. Cropping affects the PDF. The AI reads the original images.

Paperoni replies in the chat. Tap the document thumbnail, **PDF** or **Markdown** to preview or download the finished files. Close the preview to return to the same post. PDF pages use the same A4 layout as the download. Older albums use the browser's PDF viewer. Markdown preview displays front matter separately and disables HTML, external images and links.

**Redo album** runs the full pipeline again and replaces the published files. Select **Redo without auto-trim** to keep the full page for that run. Other image corrections still apply. The next run uses your configured crop mode.

**All** combines recent albums and published documents. Use **Library** to find documents without a retained album. Paperoni pairs PDF and Markdown files by filename and checks the note’s `pdf` front matter for renamed files. A standalone PDF or note also appears. The list uses the date at the start of the filename when available, otherwise the file’s modification date.

Document cards show the first PDF page. Paperoni reuses the worker’s rendered page when available. For older PDFs it calls Poppler’s `pdftoppm` on demand and caches the result in `.pdf-thumbnails` under the working directory. Docker includes Poppler. For native installations, put `pdftoppm` on the application’s PATH to enable these previews.

Working directory cleanup (seven days by default) removes temporary previews, source photos and processing history. Published documents remain available for viewing and download while their files stay in the configured output folders. Redo requires retained source photos.

The UI has no login. Anyone with access can read every retained album and published document and trigger AI requests. Keep it on a trusted machine. The Compose examples bind the published port to loopback. Other containers on the same Docker network can also reach the server.

For browser-only use, replace the `Telegram__BotToken` line in Compose with `Telegram__Enabled: "false"`.

## What it does

1. You upload photos of documents such as receipts, invoices and contracts
2. Paperoni processes the images (perspective correction, grayscale, configurable contrast/shadow correction)
3. An LLM extracts structured data: title, date, counterparty, tags, category, importance, and a Markdown summary
4. A formatted Markdown file and an A4 PDF are saved to your output directory (like an Obsidian a vault)

The output format is fully customizable via a C# script — see [Pipeline Script](#pipeline-script).

## Quick start (Docker Compose)

Copy the Docker Compose file below into a `docker-compose.yml` and configure your LLM provider and Telegram bot token.

### Local LLM (e.g. llama.cpp, Ollama)

```yaml
services:
  paperoni:
    image: ghcr.io/detachmode/paperoni:latest
    restart: on-failure:3
    ports:
      - "127.0.0.1:5080:5080"
    environment:
      Web__Container: "true"
      Telegram__BotToken: "${Telegram__BotToken:?Telegram__BotToken is required}"
      Ai__Endpoint: "http://host.docker.internal:2276"
      Ai__Model: "qwen-3.6-35b-a3b-q4"
      ImageProcessing__CorrectionMode: "AutoLevels"
      AlbumProcessing__MarkdownOutputPath: /output/markdown
      AlbumProcessing__PdfOutputPath: /output/pdf
      PaperoniWorkingDirectory: /data
    extra_hosts:
      - host.docker.internal:host-gateway
    volumes:
      - ./workingDir:/data
      - ./output/markdown:/output/markdown
      - ./output/pdf:/output/pdf
```

```bash
export Telegram__BotToken="your-bot-token"  # get one from @BotFather
docker compose up -d
```

### Cloud LLM (example here with: OpenCode Go)

```yaml
services:
  paperoni:
    image: ghcr.io/detachmode/paperoni:latest
    restart: on-failure:3
    ports:
      - "127.0.0.1:5080:5080"
    environment:
      Web__Container: "true"
      Telegram__BotToken: "${Telegram__BotToken:?Telegram__BotToken is required}"
      Ai__Endpoint: "https://opencode.ai/zen/go/v1"
      Ai__Model: "qwen3.6-plus"
      Ai__ApiKey: "${Ai__ApiKey:?Ai__ApiKey is required}"
      ImageProcessing__CorrectionMode: "AutoLevels"
      AlbumProcessing__MarkdownOutputPath: /output/markdown
      AlbumProcessing__PdfOutputPath: /output/pdf
      PaperoniWorkingDirectory: /data
    volumes:
      - ./workingDir:/data
      - ./output/markdown:/output/markdown
      - ./output/pdf:/output/pdf
```

```bash
export Telegram__BotToken="your-bot-token"  # get one from @BotFather
export Ai__ApiKey="sk-..."
docker compose up -d
```

Send photos to the bot and check your `output/` folder.

## QuickStart (without docker)

Download binaries at [GitHub Releases](https://github.com/detachmode/paperoni/releases) for Windows (x64), Linux (x64, arm64), and macOS (x64, arm64).

Install the ASP.NET Core 10 runtime and configure `appsettings.json`.
- set Telegram BotToken or set Telegram Enabled to false
- set the Markdown and PDF output paths
- set AI model and endpoint

## Configuration

All settings are configured via environment variables or `appsettings.json`. Use double underscores (`__`) for env vars (e.g., `Ai__Endpoint`).

### Required

| Setting | Description |
|---|---|
| `Telegram__BotToken` | Telegram bot token when Telegram is enabled |
| `Ai__Endpoint` | OpenAI-compatible endpoint URL (local or cloud) |
| `Ai__Model` | Model name for your LLM |
| `AlbumProcessing__MarkdownOutputPath` | Where to save generated Markdown files |
| `AlbumProcessing__PdfOutputPath` | Where to save generated PDFs |

### Optional

| Setting | Default | Description |
|---|---|---|
| `Telegram__Enabled` | `true` | Set to false for browser-only use |
| `Web__Port` | `5080` | Local browser port. Set to 0 to disable the UI |
| `Web__Address` | `127.0.0.1` | Set to the host's LAN IPv4 address to allow phone access on a trusted network. Overrides container binding. Anyone who can reach this address can view and submit albums over unencrypted HTTP. |
| `Web__Container` | `false` | Listen on all interfaces inside Docker. Publish only to host loopback |
| `Web__AllowedHosts` | — | Additional HTTP hostnames or IPs separated by semicolons, without ports. For LAN or Tailscale links, list the addresses the dashboard uses. Host matching provides no authentication. Restrict the published port to trusted networks. |
| `Ai__ApiKey` | — | API key (required for remote/cloud endpoints) |
| `Ai__TimeoutSeconds` | `600` | Request timeout |
| `Ai__MaxRetries` | `2` | Retries on failure |
| `Ai__ScriptFilePath` | `defaultPipeline.csx` | Path to the [pipeline script](#pipeline-script) |
| `Cropping__Mode` | `Auto` | Cropping mode: `Off`, `OpenCvOnly`, `Auto`, or `ForceLlm` |
| `Cropping__HighConfidenceThreshold` | `0.75` | OpenCV score cutoff for high-confidence crops |
| `Cropping__MediumConfidenceThreshold` | `0.45` | OpenCV score cutoff for medium-confidence crops |
| `Cropping__LlmTimeoutSeconds` | `120` | LLM crop timeout per Photo |
| `Cropping__LlmMaxConcurrency` | `1` | Maximum concurrent LLM crop calls |
| `Cropping__LlmMaxDimension` | `1024` | Maximum long side sent to the LLM crop detector |
| `ImageProcessing__CorrectionMode` | `AutoLevels` | PDF image correction mode: `AutoLevels` or `ShadowNormalized` |
| `AlbumProcessing__TestMode` | `false` | Route all output to `TestModeOutputPath` |
| `AlbumProcessing__TestModeOutputPath` | — | Output directory in test mode |
| `AlbumProcessing__WorkingDirectoryRetentionDays` | `7` | Days to keep per-album working directories (≤0 = never clean) |
| `PaperoniWorkingDirectory` | system temp | Root for per-album working directories |
| `Diagnostics__LogPath` | working directory | Log file directory |

### NeuralWatt crop selection

With `Ai__Endpoint=https://api.neuralwatt.com/v1` and `Ai__ApiKey` configured, **AI edges** works even when local detection finds no usable outline. After confirmation, Paperoni sends one reduced JPEG of the current page (up to 768 pixels on the long side) to NeuralWatt. This preview includes document content and the request can incur charges.

Enable **Scan settings → Automatic AI edges** to send reduced previews automatically for current and newly added pages, including camera captures and reopened albums. This setting starts off and is saved in the current browser. Paperoni shows the local result first and runs up to two AI requests at a time. A successful result updates untouched pages. Manual edits, preset selections and **Full** take priority. Use **Reset** for the local crop or **AI edges** to reuse the saved AI crop.

Turning off automatic detection stops pending requests and restores the local crop on automatically cropped pages. **Keep full pages** suspends detection for the album. Sending an album uses the crops available at that moment.

Paperoni asks `bison-1` for eight coordinate choices through the [Decisions API](https://portal.neuralwatt.com/docs/api/systemone). Each corner has an x and y value from 0 to 1 in steps of 0.01, measured from the top left. The editor refines the outline using nearby contrast and lets you adjust the result. Review the edges before tapping **Done**. This only affects the current page and leaves `Ai__Model` and automatic processing unchanged.

## Pipeline Script

Processing behaviour is defined by a C# script (`.csx`). The script controls:

- **Schema** — the JSON structure the LLM need to respond with (define your own fields)
- **Prompt** — the system prompt and extraction rules
- **Filename** — how the LLM result maps to a safe filename
- **Format** — the Markdown output (including YAML frontmatter)
- **Validate** — optional custom validation that can ask the LLM to fix a parsed response

The default script is [`src/Paperoni/defaultPipeline.csx`](./src/Paperoni/defaultPipeline.csx). To customize, copy it and point `Ai:ScriptFilePath` to your copy.
The script is reloaded on every album, so changes take effect immediately. Also check the logs on startup to see if the script has compilation errors.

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
cd src/Paperoni/Web
npm run dev
```

Open the local URL printed by Vite. Its development server proxies API calls to Paperoni. To run the browser tests from the same directory, use `npx playwright install chromium` once, then `npm test`. The tests use a production build and mock API responses, including uploads and AI requests. Set `PAPERONI_URL` to test the assets served by a running Paperoni instance instead of Vite preview.

## Tech

- **.NET 10** (Worker Service)
- **React 19, TypeScript, TanStack Query and Vite** — Embedded web UI
- **Telegram.Bot** — Telegram Bot API
- **OpenCvSharp** — Image processing (document detection, warp, auto-levels, shadow normalization)
- **Microsoft.Extensions.AI** + **OpenAI client** — LLM integration
- **QuestPDF** — PDF generation
