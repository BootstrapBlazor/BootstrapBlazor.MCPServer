# BootstrapBlazor MCP Server

[![.NET](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![BootstrapBlazor](https://img.shields.io/badge/BootstrapBlazor-10.x-blue)](https://www.blazor.zone/)
[![MCP](https://img.shields.io/badge/MCP-模型上下文协议-green)](https://modelcontextprotocol.io/)
[![Docker](https://img.shields.io/badge/Docker-就绪-blue?logo=docker)](https://www.docker.com/)
[![License](https://img.shields.io/badge/许可证-MIT-yellow)](LICENSE)

中文版 | [English](README.md)

一个基于 ASP.NET Core 与 BootstrapBlazor 构建的 **模型上下文协议（MCP）服务器**，为 AI 助手（如 Claude、Cursor、Dify、FastGPT 等）提供对 **BootstrapBlazor 组件库完整文档** 的智能访问能力，包括 API 参数表和代码示例。

---

## ✨ 功能特性

- 🔄 **自动 Git 同步** — 按配置的 Cron 表达式定时克隆/拉取官方 BootstrapBlazor 仓库。
- 📄 **文档提取** — 通过反射 + XML 文档注释自动提取组件 API 参数表，并将 Razor/C# 代码示例转换为 Markdown 文件，供 RAG 使用。
- 🤖 **MCP 工具** — 暴露标准 MCP 工具（`GetComponentList`、`SearchComponentKeyword`、`GetComponentDocs`、`AskComponentExpert`），兼容任何支持 MCP 的 AI 客户端。
- 🌐 **REST API** — 提供 HTTP 接口，适用于 Dify、FastGPT 等非 MCP 集成场景。
- 🧠 **可选 AI 问答** — 集成任意 OpenAI 兼容 API，以自然语言回答 BootstrapBlazor 组件相关问题。
- 🖥️ **管理后台** — 内置受登录保护的 Blazor 管理界面，可配置参数、手动触发同步、查看运行状态。
- 🌍 **多语言支持** — 管理 UI 支持 `zh-CN` 与 `en-US` 两种语言。
- 🐳 **Docker 就绪** — 附带 `Dockerfile`，支持一键容器化部署。

---

## 🏗️ 架构图

```
┌────────────────────────────────────────────────────────┐
│                  BootstrapBlazor.McpServer              │
│                                                        │
│  ┌──────────────┐   ┌──────────────────────────────┐  │
│  │  Git 同步任务│──▶│   DocsExtractorService        │  │
│  │ (Coravel     │   │ （反射 + XML + Razor 解析）    │  │
│  │  定时任务)   │   └────────────┬─────────────────┘  │
│  └──────────────┘                │ Markdown 文件       │
│                                  ▼                     │
│  ┌──────────────────────────────────────────────────┐  │
│  │             McpService（MCP 工具集）               │  │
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

## 🚀 快速开始

### 环境要求

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Git（已安装并配置到 PATH）

### 本地运行

```bash
git clone https://github.com/your-org/BootstrapBlazor.McpServer.git
cd BootstrapBlazor.McpServer

# 根据实际情况修改 appsettings.json（参见配置说明）
dotnet run
```

服务默认启动在 `http://localhost:5251`。

### Docker 运行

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

## ⚙️ 配置说明

编辑 `appsettings.json` 或通过环境变量配置（推荐 Docker 场景）：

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

| 配置项 | 说明 | 默认值 |
|--------|------|--------|
| `GitSync:RepositoryUrl` | BootstrapBlazor 源码仓库地址 | Gitee 镜像地址 |
| `GitSync:CronSchedule` | 自动同步的 Cron 表达式 | `0 3 * * *`（每天凌晨 3 点） |
| `GitSync:LocalPath` | 本地克隆仓库的路径 | `/app/data/BootstrapBlazorRepo` |
| `GitSync:OutputDir` | 生成的 Markdown 文件输出目录 | `/app/data/OutputRAG` |
| `AI:BaseUrl` | OpenAI 兼容 API 的 Base URL | `https://api.openai.com/v1` |
| `AI:ApiKey` | AI 服务的 API Key | — |
| `AI:Model` | 使用的模型名称 | `gpt-4o` |

---

## 🔌 MCP 接入方式

### 接入 Claude Desktop

在 Claude Desktop 配置文件 `claude_desktop_config.json` 中添加：

```json
{
  "mcpServers": {
    "bootstrapblazor": {
      "url": "http://localhost:5251/mcp"
    }
  }
}
```

### 接入 Cursor

在 Cursor 设置中，添加一个 MCP Server，地址指向 `http://localhost:5251/mcp`。

### 可用 MCP 工具

| 工具名 | 描述 |
|--------|------|
| `GetComponentList` | 获取所有可用 BootstrapBlazor 组件列表 |
| `SearchComponentKeyword` | 按关键词搜索匹配的组件 |
| `GetComponentDocs` | 获取指定组件的 API 参数表和代码示例原文 |
| ↳ `section` 参数 | `GetComponentDocs` 可选：`api` 或 `samples`（大小写不敏感）只返回对应分段；不传返回全量文档 |
| `AskComponentExpert` | 以自然语言向组件专家提问（若启用 AI 则调用 AI 回答） |

---

## 🌐 REST API

适用于 Dify、FastGPT 等非 MCP 集成场景：

| 方法 | 接口地址 | 说明 |
|------|----------|------|
| `GET` | `/api/components` | 获取所有组件名称列表 |
| `GET` | `/api/components/search?keyword={关键词}` | 按关键词搜索组件 |
| `GET` | `/api/components/{组件名}/docs` | 获取指定组件的原始文档 |
| `GET` | `/api/components/{组件名}/ask?q={问题}` | 对指定组件进行 AI 问答 |

---

## 📌 多版本钉住（Version Pinning）

将文档口径钉在你项目实际引用的 BootstrapBlazor 版本上。提取产物按 ref 组织为**版本槽**（`OutputDir/{槽名}/`，如 `v10.8.1/`、`main/`，每个槽附 `manifest.json`），多版本并存、可随时对照查询。

### 通过 `PinRef` 开启

在 `data/config.json` 中设置 `GitSync.PinRef`（也可在管理页 **Config** 页运行时修改）：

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

`PinRef` 可填 tag（`v10.8.1`）或分支（`main`）。非空时：每夜同步与 **ForceSync** 均提取进钉住槽（不再拉默认分支到输出根目录），且钉住槽成为所有查询的**缺省**文档源。切换钉住不会移动或删除任何其他槽。

### 新增 MCP 工具

| 工具名 | 描述 |
|--------|------|
| `GetAvailableVersions` | 列出已提取的版本槽（槽名 / BB 版本 / commit / 状态 / 是否钉住） |
| `PinVersion` | 【状态变更操作】写入 `PinRef` 并触发后台提取，立即返回 |
| `ExtractVersion` | 【状态变更操作】为任意 ref 建独立槽，**不改动** `PinRef` |

`PinVersion` / `ExtractVersion` 均为 fire-and-forget：立即返回「Extraction started … Poll GetAvailableVersions for progress」，轮询 `GetAvailableVersions` 至槽状态为 `ready` 即可。提取**按槽并行**：每个槽在自己的临时 git worktree 中构建（检出于该槽解析出的 commit，运行后即删——成败都删），同槽仍互斥——对正在提取的槽再次发起请求返回「Extraction already in progress for slot '{slot}'.」。并行由两道闸约束：所有 clone/fetch 操作经全局锁串行（LibGit2Sharp 非线程安全）；同时最多 2 个 build 在跑——后续请求排队等待后继续，不会被拒绝。

### 新增 REST 端点

| 方法 | 接口地址 | 鉴权 | 说明 |
|------|----------|------|------|
| `GET` | `/api/versions` | 公开 | 与 `GetAvailableVersions` 同数据 |
| `POST` | `/api/versions/pin?ref={ref}` | 需登录 | 与 `PinVersion` 相同 |
| `POST` | `/api/versions/extract?ref={ref}&force={bool}` | 需登录 | 与 `ExtractVersion` 相同；`ref` 可省略表示重提取钉住版 |

### 既有工具的可选 `version` 参数

四个既有工具（`GetComponentList`、`SearchComponentKeyword`、`GetComponentDocs`、`AskComponentExpert`）均接受可选 `version` 参数：

- **不传** → 钉住槽（钉住槽尚未提取完成时回退输出根目录产物）。
- **传** → 解析到对应槽。版本串会做归一化——大小写不敏感、`v` 前缀可选、四段版本号截断为三段——`10.8.1`、`10.8.1.0`、`v10.8.1` 等价命中同一槽。版本未命中时返回附可用槽清单的提示文案（并建议用 `ExtractVersion` 先提取），不抛错。

> **给 MCP 客户端的建议：** 请传入当前项目实际引用的 BootstrapBlazor 版本（从 `.csproj` 的 `PackageReference` 探测，或读 `bin` 产物中 `BootstrapBlazor.dll` 的文件版本），使回答与你的代码版本对齐；钉住缺省仅作为版本未知时的兜底。

### 遗产模式（零迁移）

`PinRef` 留空/缺失时，服务行为与旧版完全一致：默认分支 clone-or-pull、提取到输出根目录、每夜 cron 不变。遗产模式下 `version` 参数被忽略，查询回复附带「(legacy mode: no PinRef configured)」注记。既有部署零配置改动即可平滑升级。

---

## 🖥️ 管理后台

访问 `http://localhost:5251` 进入 Blazor 管理界面，使用 `appsettings.json` 中配置的账号密码登录。

功能包括：
- 查看与修改服务器配置
- 手动触发 Git 同步
- 监控同步状态和日志
- 开启/关闭 AI 集成

---

## 🛠️ 技术栈

| 层级 | 技术 |
|------|------|
| 框架 | ASP.NET Core (.NET 10) |
| UI | BootstrapBlazor（Blazor Server） |
| MCP | ModelContextProtocol SDK 0.9 |
| AI 集成 | Microsoft.Extensions.AI + OpenAI |
| Git 同步 | LibGit2Sharp |
| 定时任务 | Coravel |
| 国际化 | ASP.NET Core Localization |

---

## 📁 项目结构

```
BootstrapBlazor.McpServer/
├── Components/         # Blazor UI 组件（管理页面、App Shell）
├── Services/
│   ├── McpService.cs           # MCP 工具定义
│   ├── DocsExtractorService.cs # 文档提取逻辑（反射 + XML + Razor 解析）
│   ├── GitSyncInvocable.cs     # Git 克隆/拉取 + 触发文档提取
│   ├── AiIntegrationService.cs # OpenAI 兼容 HTTP 客户端
│   └── AppSettingsManager.cs   # 运行时读写 appsettings.json
├── Locales/            # 国际化 JSON 文件（zh-CN、en-US）
├── Program.cs          # 应用启动与端点注册
├── Dockerfile          # 容器构建定义
└── appsettings.json    # 默认配置文件
```

---

## 📄 许可证

本项目采用 MIT 许可证。详情请见 [LICENSE](LICENSE)。

---

## 🤝 贡献指南

欢迎提交 Issue 或 Pull Request 参与贡献！
