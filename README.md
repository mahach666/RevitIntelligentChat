# RevitIntelligentChat

An AI agent for Autodesk Revit as a dockable panel: it sees the active model, searches and reads elements, changes parameters, and creates views, sheets, schedules, and engineering elements. Every change is shown in a confirmation card and executed in a single Revit transaction with result verification.

The shared chat comes from `NetIntelligentChat.Sources` `0.1.13`, while the Revit layer (tools, Revit API gateway, profile, and localization) is implemented in this repository. Knowledge base integration is supported through NetIntelligentChat MCP extensions (EzRag).

[![CI](https://github.com/mahach666/RevitIntelligentChat/actions/workflows/ci.yml/badge.svg)](https://github.com/mahach666/RevitIntelligentChat/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mahach666/RevitIntelligentChat)](https://github.com/mahach666/RevitIntelligentChat/releases)
[![Docs](https://github.com/mahach666/RevitIntelligentChat/actions/workflows/docs.yml/badge.svg)](https://mahach666.github.io/RevitIntelligentChat/)

Documentation: https://mahach666.github.io/RevitIntelligentChat/

## Features

- Dockable panel on the right in Revit (falls back to a separate window if registration fails), a **Chat with AI** button on the **RevitIntelligentChat** tab. Chat theme and language follow Revit by default.
- **175 tools** in 8 groups: model reading, editing, documentation, families, analysis, MEP, links, document and files, exposed through Code Mode (`search` and `execute`) so only two tool definitions reach the model. Full catalog: [docs/tools.md](docs/tools.md).
- **Project setup, site and full-fidelity authoring**: `set_project_units`, phase filters (`manage_phases`), project base/survey point and sites (`manage_project_location`), complete view-template lifecycle (`create_view_template` from explicit settings, `manage_view_templates`), patterns/object styles/materials with render appearances (`manage_patterns`, `manage_graphics_styles`, `create_material`, `manage_appearance_assets`), color fill schemes and legends, title blocks (`create_title_block`), selective `purge_unused` (types, materials, patterns, templates, filters; views and schedules only as explicit opt-in targets), topography/building pads/room separation lines/room repair (subtransaction rollback and parameter copy), extrusion roofs, curtain mullions, open railing paths and stairs types; schedules include note blocks (`scheduleType=noteBlock`) and rendering views (`kind=Rendering`).
- **Project and family authoring**: create projects from Revit templates (`create_project`), set project information/title block fields (`set_project_info`), create custom families from any family template with parameters, formulas and solid/void geometry (`create_family`, including tag families for Planting/Property Line categories via the generic tag template), duplicate/update type parameter values (`manage_family_types values`), place hosted families by `hostId`, control view crop boxes and dimension axes, format schedules (column widths, text styles, grid lines, itemization) and place schedules on sheets (`place_schedules_on_sheet`).
- **Fidelity audit**: `compare_models` compares the active target document with another open source model (project information/units/points, phases, levels, materials, family and system element types with instance counts, category counts, views/templates, sheets and their composition, schedules, rooms, warning counts) and returns a difference dataset (`section`, `change`, `key`, `field`, `source`, `target`) plus per-section counts for section-by-section verification.
- Access modes from NetIntelligentChat: "Read-only", "With confirmation" (default on first launch), "No confirmations" (enabled by the user in settings). Deletion, cleanup, destructive rebuilds, open/save/close, synchronization, file writes and export are always confirmed.
- **Code Mode for the 175-tool catalog**: the agent and external MCP clients see only `search` (discover tool names, summaries, TypeScript-like signatures and schemas) and `execute` (run a JavaScript async arrow function in a local Jint sandbox calling `await tools.<name>(args)`). Tool calls stay serialized and go through the same access mode, confirmation cards, file policy, result sets and logging; writes still need confirmation.
- **External MCP for other agents**: an opt-in loopback HTTP endpoint (**Settings > Extensions > External MCP**, off by default, `http://127.0.0.1:37500/mcp`) exposes `search` and `execute` over the same tools under the chat's access mode and confirmation cards; when switched on, it starts with Revit without opening the chat panel. Loopback is not authentication: any local process can call read tools while it is on (see [docs/security.md](docs/security.md)).
- Large selections are returned as `sN` datasets: the model works with them via `set_view`, `set_transform`, `set_export`, without loading thousands of rows into context.
- Element selection in the Revit window, temporary isolation, view graphics inspection (category/element/filter overrides and filter pass checks), copying filters between views, compound structure layers, and creation of interior room elevation views (North/West/South/East).
- All Revit API operations run on the Revit UI thread via `ExternalEvent`.
- The EzRag knowledge base is connected in chat settings: **Settings → Extensions → Add a knowledge base…** (`localhost:8765` address and the key from the Connect tab of the EzRag server).
- Multi-language build for Revit 2020–2027 from a single project.

## Repository Structure

| Path | Purpose |
|---|---|
| `src/RevitIntelligentChat.Core` | Core without Revit API: definition of 175 tools, schemas, groups, profile, system prompt, Russian localization, `IRevitGateway` contract |
| `src/RevitIntelligentChat.Plugin` | Revit add-in: entry point, ribbon, panel, chat hosting, UI thread dispatcher, `RevitGateway` implementation |
| `tests/RevitIntelligentChat.Core.Tests` | 39 unit tests for Core (xUnit, `net10.0`) |
| `docs/` | Architecture, usage, security, testing, MCP research, and tool catalog |

## Build

Requires .NET SDK 10 or later (for `net10.0`), .NET 8 for `net8.0-windows` targets, and .NET Framework 4.8 for `net48` (installed with Revit or Visual Studio Build Tools).

Configurations: `Release R20`, `R21`, `R22`, `R23`, `R24`, `R25`, `R26`, `R27` (and corresponding `Debug …`). Plain `Debug`/`Release` without a year build for Revit 2025.

```powershell
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Release R22"
dotnet test tests\RevitIntelligentChat.Core.Tests\RevitIntelligentChat.Core.Tests.csproj -c Release
```

Output: `src\RevitIntelligentChat.Plugin\bin\<Debug|Release>\<year>\` — `RevitIntelligentChat.dll`, `.pdb`, `.addin`, `bridge\` (bridge for external engines). For `net8.0`/`net10.0`, `deps.json`/`runtimeconfig.json` sit alongside.

A Debug build is automatically installed into the user profile:
`%APPDATA%\Autodesk\Revit\Addins\<year>\RevitIntelligentChat.addin` and `...\<year>\RevitIntelligentChat\`. A Release build only writes files to `bin\Release\<year>\`; to install, copy the `.addin` to the root of `Addins\<year>` (it references the path `RevitIntelligentChat\RevitIntelligentChat.dll`), and copy the DLL, PDB, and `bridge\` to `Addins\<year>\RevitIntelligentChat\`.

### MSI installer (WiX)

Each Revit version has its own per-user MSI package built with WiX Toolset (the WiX SDK and UI extension are restored from NuGet; no separate WiX installation is needed). Build the plugin Release configuration first, then the installer:

```powershell
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Release R22"
dotnet build installer\RevitIntelligentChat.Installer.wixproj -c Release -p:RevitYear=2022 -p:ProductVersion=0.2.0
```

Output: `installer\bin\x64\Release\RevitIntelligentChat-<version>-R22.msi`. The MSI installs for the current user without administrator rights into `%APPDATA%\Autodesk\Revit\Addins\<year>` (the `.addin` manifest and the `RevitIntelligentChat` folder with the DLL, PDB, `bridge\` and, for Revit 2025+, `deps.json`/`runtimeconfig.json`). Silent install and uninstall:

```powershell
msiexec /i RevitIntelligentChat-0.2.0-R22.msi /qn
msiexec /x RevitIntelligentChat-0.2.0-R22.msi /qn
```

Ready-to-install MSI files are attached to [GitHub Releases](https://github.com/mahach666/RevitIntelligentChat/releases).

## CI/CD and Documentation Site

- `.github/workflows/ci.yml` — runs the Core tests and builds the plugin and MSI for every Revit version (2020–2027) on pushes and pull requests.
- `.github/workflows/release.yml` — triggered by `v*` tags or manually; builds all eight MSI packages and publishes a GitHub Release with them.
- `.github/workflows/docs.yml` — builds `docs/` with DocFX (`docfx.json`, `.config/dotnet-tools.json`) and deploys it to GitHub Pages: **https://mahach666.github.io/RevitIntelligentChat/**.

## Quick Start

1. Download the MSI for the required Revit version from [Releases](https://github.com/mahach666/RevitIntelligentChat/releases) and install it (or build and install the add-in from source).
2. Launch Revit, open a model, and click **RevitIntelligentChat → Chat with AI**. The panel opens on the right.
3. In chat settings, select a provider and model (OpenAI-compatible API, OpenRouter, a local gateway, etc.) and specify the key.
4. For a first look, ask: "What's in the model?", "Show the parameters of the selection", "Check model health".
5. To work with codes and regulations, start EzRag and add it: **Settings → Extensions → Add a knowledge base…** (address `localhost:8765`, key from the **Connect** tab of EzRag).
6. To let an external MCP agent use the same Revit tools, open **Settings → Extensions → External MCP**, tick **Enable the external MCP server**, set the port (default 37500) and click **Save**; connect the agent to `http://127.0.0.1:37500/mcp` (Streamable HTTP). When enabled, the endpoint starts with Revit before the chat panel is opened; see [docs/usage.md](docs/usage.md#external-mcp).

Details: [docs/usage.md](docs/usage.md).

## Documentation

- [Architecture](https://mahach666.github.io/RevitIntelligentChat/architecture.html) — architecture, flows, transactions, compatibility with Newtonsoft.Json and Revit versions.
- [Usage](https://mahach666.github.io/RevitIntelligentChat/usage.html) — installation, setup, operating modes, EzRag knowledge base, troubleshooting.
- [Tool catalog](https://mahach666.github.io/RevitIntelligentChat/tools.html) - reference for all 175 tools with parameters and descriptions.
- [MCP research](https://mahach666.github.io/RevitIntelligentChat/mcp-research.html) — overview of popular Revit MCP servers, decompilation results of NonicaTab PRO, what was borrowed from them, and which gaps were closed.
- [Security](https://mahach666.github.io/RevitIntelligentChat/security.html) — threat model and safeguards.
- [Testing](https://mahach666.github.io/RevitIntelligentChat/testing.html) — what and how it was tested, including live runs in Revit 2020–2024 and 2027.
- [CHANGELOG.md](CHANGELOG.md) — change history.

## License

Apache-2.0 (specified in `Directory.Build.props`).
