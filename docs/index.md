---
title: RevitIntelligentChat
---

# RevitIntelligentChat

RevitIntelligentChat is an AI agent chat inside Autodesk Revit: it sees the active model, searches and reads elements, changes parameters, and creates views, sheets, schedules, and engineering elements. Every change is confirmed with a card and applied in Revit transactions with result verification.

The add-in builds for **Revit 2020-2027** from a single project on top of `NetIntelligentChat.Sources` 0.3.0.

## Features

- **Dockable chat panel**: sits on the right side of Revit (falls back to a separate window if registration fails); the ribbon button is **Chat with AI** (localized as **Чат с ИИ** in Russian Revit). Chat theme and language follow Revit by default.
- **180 tools** in 8 groups through Code Mode (`search` + `execute`): model reading, editing, documentation, families, analysis, MEP, links, document and files, including project creation, project information, custom family creation (parameters, formulas, solid/void geometry, tag families), hosted placement, crop boxes, schedule formatting, placing schedules on sheets and model fidelity comparison (`compare_models`).
- **Confirmation cards and access modes**: Read-only, With confirmation (default), and No confirmations (enabled by the user in settings). Deletion, cleanup, destructive rebuilds, open/save/close, synchronization, file writes and export are always confirmed.
- **Datasets `sN`**: large selections are returned as datasets and processed via `set_view`, `set_transform`, and `set_export` without loading thousands of rows into context.
- **UI and view tools**: element selection, temporary isolation, view graphics inspection, copying filters between views, compound structure layers, and room elevation views.
- **UI thread safety**: all Revit API calls run on the Revit UI thread through `ExternalEvent`; most writes run in a single transaction (some multi-step tools use several transactions or a transaction group) with rollback on errors, collected warnings, and result verification.
- **EzRag knowledge base**: connect a RAG server in chat settings through MCP extensions (**Settings → Extensions → Add a knowledge base…**).
- **External MCP for other agents** (Code Mode `search`/`execute`): an opt-in loopback HTTP endpoint (**Settings → Extensions → External MCP**, off by default, `http://127.0.0.1:37500/mcp`) exposes the same 180 tools to external MCP clients under the chat's access mode and confirmation cards; when enabled it starts with Revit without opening the chat panel. Loopback is not authentication: any local process can call read tools while it is on (see [security.md](security.md)).
- **Tools of other add-ins**: a Revit add-in can give its own functions to the chat ([guide](addin-tools.md)). A module is off until the user switches it on.
- **Multi-version builds**: Revit 2020–2027 (`net48`, `net8.0-windows`, `net10.0-windows`) and WiX MSI installers for the current user or for all users.

## Where to go next

- [Architecture](architecture.md): components, tool flows, transactions, Newtonsoft.Json compatibility, and Revit version notes.
- [Usage](usage.md): installation (MSI and manual), first launch, access modes, EzRag knowledge base, External MCP, and troubleshooting.
- [Tool catalog](tools.md): all 180 tools with parameters and descriptions.
- [Tools of your add-in](addin-tools.md): how another Revit add-in gives its functions to the chat.
- [MCP research](mcp-research.md): survey of popular Revit MCP servers, NonicaTab PRO analysis, and covered gaps.
- [Security](security.md): threat model and safeguards.
- [Testing](testing.md): automated checks, live runs in Revit 2020–2024 and 2027, and known limitations.
- [Releases](https://github.com/mahach666/RevitIntelligentChat/releases): ready-to-install MSI packages for each supported Revit version.
- [Source on GitHub](https://github.com/mahach666/RevitIntelligentChat).

RevitIntelligentChat is not affiliated with, endorsed by, or sponsored by Autodesk. Autodesk and Revit are trademarks of Autodesk, Inc.
