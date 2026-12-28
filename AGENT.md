# AGENT.md

Guidance for coding agents working in the Paperoni repository.

See [`CONTEXT.md`](CONTEXT.md) for domain terminology and [`README.md`](README.md) for setup and configuration details.

## Target Audience

Paperoni is built for **self-hosters and single-user setups** (e.g., a home server, NAS, Docker container, or personal machine on loopback, LAN, or Tailscale).

- **Do not overengineer.** Avoid adding multi-tenancy, authentication/RBAC layers, external databases, message brokers, distributed caches, or enterprise abstractions.
- **Prefer plain files and simple primitives.** Published documents are plain `.pdf` and `.md` files on disk, and per-album state lives in temporary working directories. Keep the system easy to run, inspect, and debug.

## Key Architecture Decisions

### 1. Small Memory Footprint

The long-lived process should stay lightweight while idle and under normal use.

- Heavy album processing (Roslyn `.csx` script compilation/execution, OpenAI vision extraction, OpenCV correction, QuestPDF generation) runs in a short-lived `Paperoni.Worker` console process spawned per album (and for startup script validation) so the OS reclaims 100% of JIT code, Roslyn metadata, and native memory when each job finishes.
- The long-lived `Paperoni` daemon does not reference Roslyn, QuestPDF, or `Paperoni.Worker`, keeping idle RAM minimal.
- Container runtime uses workstation GC (`DOTNET_gcServer=0`), `DOTNET_GCConserveMemory=9`, and `MALLOC_ARENA_MAX=2` to limit glibc native arena retention.
- Avoid unbounded in-memory caches or retaining large image buffers across albums.

### 2. Fast Startup Time for the Web App

The web app should open and become interactive immediately, including on mobile devices.

- The React/TypeScript frontend (`src/Paperoni.Web/Client`) is bundled by Vite and embedded directly into the .NET binary as static assets.
- Keep the frontend dependency tree minimal (currently React, React DOM, and TanStack Query). Avoid adding heavy UI libraries, large polyfills, or unnecessary client packages.
- Avoid blocking work on server startup or heavy initial fetches before the UI can render.

### 3. Keep Things in the Client for Fast UX

Handle interactive, latency-sensitive UX in the browser instead of adding server round-trips.

- Perform camera capture, document edge detection, corner/crop adjustments, page rotation, thumbnail reordering, and interactive previews client-side (`src/Paperoni.Web/Client/src/features/studio/` and `viewer/`).
- Use TanStack Query for client-side caching and responsive UI state.
- Reserve the backend for file storage/publishing, final high-quality image and A4 PDF processing, LLM calls, and optional Telegram ingestion.

## Coding Guidelines

### No `InternalsVisibleTo`

- **Never use `InternalsVisibleTo`.** Tests must exercise modules exclusively through their public API.
- **Design for testability at module boundaries.** If a behavior cannot be tested through a module's public surface, refine the module's public API (such as an interface, entrypoint, or DI extension method) or test it at the owning boundary (such as HTTP endpoints) rather than exposing internals.
- **Keep the public surface minimal.** Do not mindlessly make implementation details (`*Endpoints`, validators, request DTOs, internal runners, or helpers) `public` just to unit-test them; keep them `internal` and verify their behavior through the public API.

## Repository Overview

- `src/Paperoni` — Lightweight daemon entrypoint, host wiring, `WorkerProcessSpawner`, configuration, and `defaultPipeline.csx`.
- `src/Paperoni.Worker` — Short-lived worker console app for `.csx` script validation, AI extraction, PDF generation, and publishing.
- `src/Paperoni.Albums` — Lightweight shared library for album storage, status, working directory cleanup, published library catalog, `AlbumProcessor` queue consumer, and `pdftoppm` PDF thumbnails.
- `src/Paperoni.Web` — Embedded ASP.NET Core HTTP server (`Features/`) and React/Vite frontend (`Client/`).
- `src/Paperoni.Ai` — OpenAI-compatible vision extraction, `.csx` pipeline script execution, and Ask AI chat.
- `src/Paperoni.ImageProcessing` — OpenCV document detection, cropping, correction, and photo thumbnails.
- `src/Paperoni.Pdf` — QuestPDF A4 PDF generation and first-page PDF thumbnail rendering.
- `src/Paperoni.Telegram` — Optional Telegram bot ingestion and progress replies.
- `src/Paperoni.Contract` & `src/Paperoni.Diagnostics` — Shared contracts, tracing, and logging.

## Verification

- Unit tests: `dotnet test test/Paperoni.Tests/Paperoni.Tests.csproj`
- Integration tests: `dotnet test test/Paperoni.IntegrationTests` (filter with `--filter Category=web` or `--filter Category=daemon`)
- Frontend build & tests (from `src/Paperoni.Web/Client`): `npm run build` / `npm test`
