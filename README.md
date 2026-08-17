# BootstrapBlazor MCP Server

[![.NET](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![BootstrapBlazor](https://img.shields.io/badge/BootstrapBlazor-10.x-blue)](https://www.blazor.zone/)
[![MCP](https://img.shields.io/badge/MCP-Model%20Context%20Protocol-green)](https://modelcontextprotocol.io/)
[![Docker](https://img.shields.io/badge/Docker-Ready-blue?logo=docker)](https://www.docker.com/)
[![License](https://img.shields.io/badge/License-MIT-yellow)](LICENSE)

[中文版](README.zh-CN.md) | English

A **Model Context Protocol (MCP) Server** built on ASP.NET Core and BootstrapBlazor that provides AI assistants (such as Claude, Cursor, Dify, FastGPT, etc.) with intelligent access to the full **BootstrapBlazor component library documentation**, including API parameters and live code samples.

---

## ✨ Features

- 🔄 **Auto Git Sync** — Periodically clones/pulls the official BootstrapBlazor repository on a configurable cron schedule.
- 📄 **Doc Extraction** — Automatically extracts component API tables (via reflection + XML docs) and Razor/C# code samples into Markdown files, ready for RAG.
- 🤖 **MCP Tools** — Exposes standard MCP tools (`GetComponentList`, `SearchComponentKeyword`, `GetComponentDocs`, `AskComponentExpert`) for any MCP-compatible AI client.
- 🌐 **REST API** — Provides HTTP endpoints for non-MCP integrations (Dify, FastGPT, custom agents).
- 🧠 **Optional AI Q&A** — Integrates with any OpenAI-compatible API to answer natural-language questions about BootstrapBlazor components.
- 🖥️ **Admin UI** — A built-in Blazor management dashboard (with login protection) to configure settings, trigger syncs, and monitor status.
- 🌍 **i18n Support** — UI supports both `zh-CN` and `en-US` locales.
- 🐳 **Docker Ready** — Ships with a `Dockerfile` for one-command deployment.

---

## 🏗️ Architecture

```
┌────────────────────────────────────────────────────────┐
│                  BootstrapBlazor.McpServer              │
│                                                        │
│  ┌──────────────┐   ┌──────────────────────────────┐  │
│  │ GitSync Job  │──▶│   DocsExtractorService        │  │
│  │ (Coravel     │   │  (Reflection + XML + Razor)   │  │
│  │  Cron)       │   └────────────┬─────────────────┘  │
│  └──────────────┘                │ Markdown Files      │
│                                  ▼                     │
│  ┌──────────────────────────────────────────────────┐  │
│  │              McpService (MCP Tools)               │  │
│  │  GetComponentList | SearchComponentKeyword        │  │
│  │  GetComponentDocs | AskComponentExpert            │  │
│  └──────┬────────────────────────┬──────────────────┘  │
│         │                        │                     │
│         ▼                        ▼                     │
│  ┌─────────────┐      ┌──────────────────────┐        │
│  │  MCP / SSE  │      │  REST HTTP API        │        │
│  │  /mcp       │      │  /api/components/...  │        │
│  └─────────────┘      └──────────────────────┘        │
└────────────────────────────────────────────────────────┘
```

---

## 🚀 Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Git (installed and available in PATH)

### Run Locally

```bash
git clone https://github.com/your-org/BootstrapBlazor.McpServer.git
cd BootstrapBlazor.McpServer

# Edit appsettings.json with your configuration (see Configuration section)
dotnet run
```

The server starts at `http://localhost:5251` by default.

### Run with Docker

```bash
docker build -t bootstrapblazor-mcp .

docker run -d \
  -p 5251:5251 \
  -e GitSync__RepositoryUrl="https://gitee.com/LongbowEnterprise/BootstrapBlazor.git" \
  -e GitSync__CronSchedule="0 3 * * *" \
  -e GitSync__OutputDir="/app/data/OutputRAG" \
  -e AI__BaseUrl="https://api.openai.com/v1" \
  -e AI__ApiKey="YOUR_API_KEY" \
  -e AI__Model="gpt-4o" \
  -v /your/data/path:/app/data \
  bootstrapblazor-mcp
```

---

## ⚙️ Configuration

Edit `appsettings.json` or use environment variables (Docker-friendly):

```json
{
  "GitSync": {
    "RepositoryUrl": "https://gitee.com/LongbowEnterprise/BootstrapBlazor.git",
    "CronSchedule": "0 3 * * *",
    "LocalPath": "/app/data/BootstrapBlazorRepo",
    "OutputDir": "/app/data/OutputRAG"
  },
  "AI": {
    "BaseUrl": "https://api.openai.com/v1",
    "ApiKey": "YOUR_API_KEY_HERE",
    "Model": "gpt-4o"
  }
}
```

| Key | Description | Default |
|-----|-------------|---------|
| `GitSync:RepositoryUrl` | URL of the BootstrapBlazor source repository | Gitee mirror |
| `GitSync:CronSchedule` | Cron expression for auto-sync | `0 3 * * *` (3 AM daily) |
| `GitSync:LocalPath` | Local path to clone the repo into | `/app/data/BootstrapBlazorRepo` |
| `GitSync:OutputDir` | Output directory for generated Markdown | `/app/data/OutputRAG` |
| `AI:BaseUrl` | OpenAI-compatible API base URL | `https://api.openai.com/v1` |
| `AI:ApiKey` | API key for the AI service | — |
| `AI:Model` | Model name to use | `gpt-4o` |

---

## 🔌 MCP Integration

### Connecting from Claude Desktop

Add the following to your Claude Desktop config (`claude_desktop_config.json`):

```json
{
  "mcpServers": {
    "bootstrapblazor": {
      "url": "http://localhost:5251/mcp"
    }
  }
}
```

### Connecting from Cursor

In Cursor settings, add an MCP server pointing to `http://localhost:5251/mcp`.

### Available MCP Tools

| Tool | Description |
|------|-------------|
| `GetComponentList` | Returns a list of all available BootstrapBlazor components |
| `SearchComponentKeyword` | Searches for components matching a keyword |
| `GetComponentDocs` | Returns the raw API table + code samples for a component |
| ↳ `section` arg | Optional for `GetComponentDocs`: `api` or `samples` (case-insensitive) to return only that part; omit for the full document |
| `AskComponentExpert` | Answers a natural-language question about a component (uses AI if enabled) |

---

## 🌐 REST API

For non-MCP integrations (e.g., Dify, FastGPT):

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` | `/api/components` | List all component names |
| `GET` | `/api/components/search?keyword={kw}` | Search components by keyword |
| `GET` | `/api/components/{name}/docs` | Get raw docs for a component |
| `GET` | `/api/components/{name}/ask?q={question}` | Ask an AI-powered question |

---

## 📌 Version Pinning

Pin the documentation to the BootstrapBlazor version your project actually references. Extracted docs live in per-ref **version slots** (`OutputDir/{slot}/`, e.g. `v10.8.1/`, `main/`, each with a `manifest.json`), so multiple versions co-exist and can be queried side by side.

### Enable via `PinRef`

Set `GitSync.PinRef` in `data/config.json` (or edit it on the admin **Config** page at runtime):

```json
{
  "GitSync": {
    "RepositoryUrl": "https://gitee.com/LongbowEnterprise/BootstrapBlazor.git",
    "CronSchedule": "0 3 * * *",
    "LocalPath": "/app/data/BootstrapBlazorRepo",
    "OutputDir": "/app/data/OutputRAG",
    "PinRef": "v10.8.1"
  }
}
```

`PinRef` accepts a tag (`v10.8.1`) or a branch (`main`). When non-empty, the nightly sync and **ForceSync** extract into the pinned slot (instead of pulling the default branch into the output root), and the pinned slot becomes the **default** documentation source for all queries. Switching the pin never moves or deletes other slots.

### New MCP tools

| Tool | Description |
|------|-------------|
| `GetAvailableVersions` | List extracted version slots (slot name, BB version, commit, status, pinned flag) |
| `PinVersion` | *(state-changing)* Set `PinRef` and trigger a background extraction; returns immediately |
| `ExtractVersion` | *(state-changing)* Extract any ref into its own slot **without** changing `PinRef` |

`PinVersion` / `ExtractVersion` are fire-and-forget: they reply immediately with "Extraction started … Poll GetAvailableVersions for progress"; poll `GetAvailableVersions` until the slot status is `ready`. Extractions run **in parallel across slots**: each slot builds in its own throw-away git worktree (checked out at the slot's resolved commit, deleted right after the run — success or failure alike), while the same slot stays mutually exclusive — a request for a slot that is already extracting returns "Extraction already in progress for slot '{slot}'." Two valves cap the parallelism: all clone/fetch operations are serialized by a global lock (LibGit2Sharp is not thread-safe), and at most 2 builds run at the same time — further requests queue and then proceed, they are never rejected.

### New REST endpoints

| Method | Endpoint | Auth | Description |
|--------|----------|------|-------------|
| `GET` | `/api/versions` | public | Same data as `GetAvailableVersions` |
| `POST` | `/api/versions/pin?ref={ref}` | login | Same as `PinVersion` |
| `POST` | `/api/versions/extract?ref={ref}&force={bool}` | login | Same as `ExtractVersion`; `ref` may be omitted to re-extract the pinned version |

### Optional `version` parameter on existing tools

The four existing tools (`GetComponentList`, `SearchComponentKeyword`, `GetComponentDocs`, `AskComponentExpert`) accept an optional `version` argument:

- **Omitted** → the pinned slot (falls back to the output root while the pinned slot has not been extracted yet).
- **Provided** → resolved to that slot. Version strings are normalized — case-insensitive, optional `v` prefix, 4-part versions truncated to 3 parts — so `10.8.1`, `10.8.1.0` and `v10.8.1` all resolve to the same slot. An unknown version returns a hint listing the available slots (with a `ExtractVersion` suggestion) instead of an error.

> **Tip for MCP clients:** pass the BootstrapBlazor version your project actually references (detect it from the `PackageReference` in your `.csproj`, or the file version of `BootstrapBlazor.dll` in your `bin` output). This keeps answers aligned with your code; the pinned default is only a fallback for when the version is unknown.

### Legacy mode (zero migration)

Leave `PinRef` empty/absent and the server behaves exactly as before: clone-or-pull of the default branch, extraction into the output root, nightly cron unchanged. In legacy mode the `version` parameter is ignored and query replies carry a "(legacy mode: no PinRef configured)" note. Existing deployments need no config change.

---

## 🖥️ Admin Dashboard

Navigate to `http://localhost:5251` to access the Blazor admin UI. Log in with the credentials configured in `appsettings.json` (default: see your settings).

Features:
- View and edit server configuration
- Manually trigger Git sync
- Monitor sync status and logs
- Toggle AI integration on/off

---

## 🛠️ Tech Stack

| Layer | Technology |
|-------|------------|
| Framework | ASP.NET Core (.NET 10) |
| UI | BootstrapBlazor (Blazor Server) |
| MCP | ModelContextProtocol SDK 0.9 |
| AI Integration | Microsoft.Extensions.AI + OpenAI |
| Git Sync | LibGit2Sharp |
| Scheduling | Coravel |
| i18n | ASP.NET Core Localization |

---

## 📁 Project Structure

```
BootstrapBlazor.McpServer/
├── Components/         # Blazor UI components (Admin pages, App shell)
├── Services/
│   ├── McpService.cs           # MCP tool definitions
│   ├── DocsExtractorService.cs # Docs extraction logic (reflection + XML + Razor)
│   ├── GitSyncInvocable.cs     # Git clone/pull + trigger extraction
│   ├── AiIntegrationService.cs # OpenAI-compatible HTTP client
│   └── AppSettingsManager.cs   # Read/write appsettings.json at runtime
├── Locales/            # i18n JSON files (zh-CN, en-US)
├── Program.cs          # App startup & endpoint mapping
├── Dockerfile          # Container build definition
└── appsettings.json    # Default configuration
```

---

## 📄 License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.

---

## 🤝 Contributing

Contributions are welcome! Please open an issue or submit a pull request.
