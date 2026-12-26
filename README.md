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
  <a href="docs/guide.md#building-from-source"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white"></a>
</p>

Paperoni turns photos of receipts, invoices and other documents into **an A4 PDF and a Markdown note**. Drop the pages of one document into the browser chat. Paperoni straightens the pages and uses AI to summarize the document and extract details like dates, amounts and tags.

## Get started with Docker Compose

You'll need Docker Compose and an OpenAI-compatible AI model that can read images. You can use a local model or a cloud provider. Telegram is optional.

1. Save [docker-compose-example.yml](docker-compose-example.yml) as `compose.yaml` in an empty folder.
2. Set `Ai__Endpoint` and `Ai__Model` to match your model. For a cloud provider, [add your API key](docs/guide.md#cloud-model).
3. In that folder, run `docker compose up -d`.
4. Open [Paperoni](http://127.0.0.1:5080) on the same computer.

**Privacy:** Paperoni sends the original photos to your configured AI provider. The web app has no login, so keep it on a trusted machine.

## Scan your first document

1. Drop up to 20 JPEG or PNG photos into the chat (30 MB total).
2. Drag the thumbnails into page order. Select a page to adjust its crop or rotation.
3. Choose **Send**, then open the finished document to preview or download the PDF and note.

The Compose setup saves your files in `./output/pdf` and `./output/markdown`. Use **Ask AI** to ask questions across your scanned documents.

## More help

- [Set up a local or cloud model](docs/guide.md#ai-setup) · [Install without Docker](docs/guide.md#install-without-docker) · [Enable Telegram](docs/guide.md#telegram)
- [Edit and manage documents](docs/guide.md#using-the-browser-app) · [Configure Paperoni](docs/guide.md#configuration)
- [Customize the Markdown output](docs/guide.md#pipeline-script) · [Build from source](docs/guide.md#building-from-source)
