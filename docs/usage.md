# Usage

## Build and Installation

Project configurations correspond to the Revit year: `R20` … `R27`. Plain `Debug`/`Release` build for Revit 2025.

```powershell
# Release build for Revit 2022
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Release R22"

# Debug build is installed immediately to %APPDATA%\Autodesk\Revit\Addins\2022\
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Debug R22"
```

### MSI Installation

Download the MSI for the required Revit version from [GitHub Releases](https://github.com/mahach666/RevitIntelligentChat/releases), or build it from source:

```powershell
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Release R22"
dotnet build installer\RevitIntelligentChat.Installer.wixproj -c Release -p:RevitYear=2022 -p:ProductVersion=0.11.1
msiexec /i installer\bin\x64\Release\RevitIntelligentChat-0.11.1-R22.msi
```

There are two packages for each Revit version:

- `RevitIntelligentChat-0.11.1-R22.msi` installs for the current user without administrator rights into `%APPDATA%\Autodesk\Revit\Addins\<year>`.
- `RevitIntelligentChat-0.11.1-R22-AllUsers.msi` installs for all users and needs administrator rights. It uses `%ProgramData%\Autodesk\Revit\Addins\<year>`, and `%ProgramFiles%\Autodesk\Revit\Addins\2027` for Revit 2027, which no longer reads the ProgramData folder. To build it, add `-p:InstallScope=machine`.

Install one of them. If both are installed, Revit loads the copy of the current user, so remove that copy in **Apps & features** when you switch to the all-users package. The all-users package has "(all users)" in its name there. Each package can also be removed with `msiexec /x` and its file name. Packages for different Revit years have separate UpgradeCodes and can be installed side by side.

Manual installation of a Release build for the required version `NN`:

1. Copy `src\RevitIntelligentChat.Plugin\bin\Release\<year>\RevitIntelligentChat.addin` to `%APPDATA%\Autodesk\Revit\Addins\<NN>\`.
2. Copy `RevitIntelligentChat.dll`, `RevitIntelligentChat.pdb`, the `bridge\` folder (and `deps.json`/`runtimeconfig.json` for `net8.0`/`net10.0`) to `%APPDATA%\Autodesk\Revit\Addins\<NN>\RevitIntelligentChat\`.
3. Launch Revit. A **RevitIntelligentChat** tab with a **Chat with AI** button appears on the ribbon.

The `.addin` manifest references `RevitIntelligentChat\RevitIntelligentChat.dll`; `revit.exe` must have permission to read that folder. If Revit shows a warning about an unsigned add-in, allow it to load (for local debugging the add-in is unsigned).

## First Launch

1. Open a model and click **Chat with AI**.
2. The dockable panel opens on the right (if panel registration fails, a separate window opens). Theme and language default to "Same as Revit": dark theme if enabled in Revit 2024+, and the Revit UI language; the language can be changed in **Settings → General**, and the ribbon button and tooltip labels update accordingly.
3. In chat settings (gear icon), select a provider and model:
   - OpenAI-compatible API (OpenAI, OpenRouter, OpenCode Go/Zen, custom gateway, local model) — key and, if needed, base URL;
   - or browser sign-in via OpenRouter;
   - or an agent program installed on this computer. The chat finds the installed ones and offers them on the first screen and in the settings. **Claude** works through the installed `claude` program and the sign-in made in it: run `claude auth login` once, no API key is needed. The usage limits of the account are under the input field, as far as the program reports them.

   Later the provider or the agent program, the model and the reasoning effort are chosen with one button under the input field. Another provider goes on with the conversation, another agent program starts a new chat.
4. Keys and history are stored in `%LOCALAPPDATA%\RevitIntelligentChat\` and encrypted with the current user's DPAPI.

On first launch, chat opens in **With confirmation** mode: write tools are visible to the model, but each change shows a card.

## Access Modes

Toggle below the input field (cycles, `Shift+Tab`):

| Mode | What the model can do |
|---|---|
| Read-only | Read tools only; write tools are hidden and rejected even if the model calls them |
| With confirmation | All groups; every change requires card confirmation |
| No confirmations | No cards for regular changes; can only be enabled by the user in **Settings → General** and is not remembered between sessions. Deletion, cleanup, destructive rebuilds, open/save/close, synchronization, file writes and export are always confirmed |

The confirmation card shows what will change and to what extent (for example, the list of elements, before/after values, sheets, and export paths). Declining returns a message to the model that the operation was rejected.

After the Revit transaction is applied, it can be undone with the usual `Ctrl+Z`. Most tools apply in one transaction; multi-step tools (for example family, MEP and group workflows) may use several transactions or a transaction group, so undo may require several `Ctrl+Z` steps. Write plans are bound to the document they were prepared for and are refused if the active document changed.

## Tool Groups

In settings, the **Access** tab, you can enable or disable 8 groups: `read`, `edit`, `documentation`, `families`, `analysis`, `mep`, `links`, `documents`. A disabled group is not shown to the model and its calls are rejected. Catalog of all tools — [tools.md](tools.md).

## Project Setup and Full-Fidelity Tools

For full model recreation, inspect the source with read tools first (`get_project_info`, `list_phases`, `list_view_templates`, `list_materials`, `list_schedules`, `get_family_definition`, `get_geometry`, `analyze_sheet_layout`, `model_health`), then apply explicit values rather than defaults:

- project: `set_project_units` (always confirmed), `set_project_info`, `manage_project_location` (moves/rotates base points, site data; always confirmed because moving the base point changes all coordinates), `manage_phases` (phase filters; phase rename/create/delete/reorder is API-limited; always confirmed), `manage_worksets`, `purge_unused` with `targets` for template leftovers (`all` = types, materials, fillPatterns, linePatterns, viewTemplates, filters; list views/schedules explicitly to purge unplaced views or schedules — key schedules are always skipped; list `systemTypes` for unused wall, floor, roof and ceiling types and `parameters` for unused shared parameters, which opens every loaded family and can take minutes; the card previews up to 25 names per target and the result reports all deleted/cascade-deleted ids);
- views/sheets: `create_view` (all kinds including `Rendering` from an image), `create_view_template` with explicit `view` settings, `manage_view_templates`, `apply_view_template`, `set_view_properties` (scale/detail/discipline/phase/phase filter/crop/ranges), visibility/filter tools, `create_sheets`, `place_views_on_sheet`, `place_schedules_on_sheet`, `analyze_sheet_layout`, `create_title_block` (A0-A4 templates; A1 = 841x594 mm) and `create_schedule` including `noteBlock` schedules;
- graphics/assets: `manage_patterns` (always confirmed; changing the target of a fill pattern recreates it atomically only when it has no references — materials, filled region types, color fill schemes, parameters and view overrides are reported and left unchanged otherwise), `manage_graphics_styles` (always confirmed), `create_material` (class/description/URL/graphics/render appearance), `manage_appearance_assets` (always confirmed), `manage_color_fill_schemes`, `list_color_fill_schemes`, `list_appearance_assets`;
- model: `create_topography` (duplicate points skipped; linear-time validation), `create_building_pads`, `create_room_separation_lines`, `repair_rooms` (copies room parameters, regenerates before checking placement and keeps the old room if the replacement cannot be placed), `create_roofs` (`kind=extrusion` with an open vertical profile), `rebuild_curtain_grids` + `manage_curtain_mullions` (replaceExisting rolls back and restores existing mullions if fewer replacements are created) + `get_curtain_grid`, `manage_stairs_types` (always confirmed) + `create_stairs` (specify railing type and run base elevations/landings), `create_railings` (`kind=path` open by default, `closed=true` for a loop), `create_family` with definition mode or category/placement template inference (including tag families for Planting/Property Line categories), `manage_family_types` (duplicate/rename/update/delete types; `values` sets type parameter values).

For verification, open the source model as a second document (or keep both open) and call `compare_models` (active target vs `otherDocument` source). It compares project information/units/points, phases, levels, materials, family and system element types with instance counts, category counts, views/templates, sheets and composition, schedules, rooms and warnings, and returns a difference dataset (`section`, `change`, `key`, `field`, `source`, `target`) plus per-section counts. Sections whose read failed are marked `compared=false` with `errors` and are not treated as matching; numeric values are rounded for display. Work through the dataset section by section; use `analyze_sheet_layout`, `get_schedule_data`, `model_health`, `list_warnings` and `capture_view` for the remaining checks.

Revit API limitations encountered on this path are listed in [testing.md](testing.md#known-revit-api-limitations-observed) (phase create/delete/reorder/rename, design option creation, color fill scheme creation from scratch, printer-bound print settings, material keywords).

## `sN` Datasets

Read tools that return many rows (lists of elements, categories, views, sheets, schedules, checks, clashes, quantities) publish the result to a dataset `s1`, `s2`, … The response to the model includes columns, the row count, and the first 25 rows. The model then works with the dataset using the `datasets` module tools:

- `set_view` reads a page and selects columns.
- `set_transform` filters, sorts, groups, combines sets or derives columns.
- In the built-in chat, `set_export` writes CSV, XLSX or JSON to an allowed folder after confirmation.

Code Mode keeps positional `rows` and adds named `items` when headings are unique and nonempty. Pass `nextOffset` to `set_view` until it is null. Keep decimal-string identifiers unchanged to preserve 64-bit precision.

In chat, sets belong to the conversation. In External MCP, finish all operations on a set in the same `execute` call. Each new call starts with an empty store. For example, this script groups all returned elements while sending only the first page of counts to the client.

```js
const q = await tools.query_elements({limit: 5000});
const groups = await tools.set_transform({
  set: q.set,
  steps: [{group: {by: ['category'], aggs: [{op: 'count', as: 'n'}]}}]
});
return {elements: q.total, categories: groups.total, firstPage: groups.items};
```

Write tools accept `set: "s1"` instead of `elementIds`:
- for bulk tools (`delete_elements`, `set_parameters`, etc.), the `id` column is used;
- for `set_parameters` — the `elementId`/`id`, `parameter`, `value` columns (and `clear`).

## Automatic tag layout

Ask the chat to preview horizontal tags for selected ducts on the active plan. Choose the loaded tag type that displays the required fields. For Code Mode, replace the example IDs with IDs from the current project.

```javascript
async () => await tools.tag_elements({
  autoLayout: true, viewId: 101, elementIds: [201, 202],
  tagTypeId: 301, dryRun: true
})
```

Review the proposed head positions in model millimetres and skipped IDs. Repeat without `dryRun` to use the normal write and confirmation policy. The tool rechecks the plan before creating tags in one transaction. A changed plan requires a new preview. Check the result with `capture_view`.

- Select 1–24 visible local elements on one plan or locked orthographic 3D view. Choose one loaded IndependentTag type that supports free leaders. Omit `categories`, `tags`, `tagTypeName` and `onlyUntagged`. The default view is the active view.
- Existing visible tags on that view are preserved. The tool reports skipped hosts and individual creation or positioning failures in `problems`. Only successfully placed tags appear in the result. It does not select representative duct runs or edit model parameters.
- A temporary transaction measures the family without its leader after regeneration, then rolls back. Layout uses paper millimetres, the view scale and the family insertion offset. It checks the full label against the rectangular crop, selected hosts, common structural and MEP obstacles and visible annotations. Leaders may cross model geometry or leave a note that contains the anchor. The label still has to clear the note.
- On diagonal plans the trial may also measure a copy in a temporary axis-aligned plan. Ambiguous measurements fall back to enclosing boxes. Inspect linked models, symbols and the final leader shapes visually. Split and nonrectangular plan crops are unsupported. Straight model elements use measured oriented bounds for supported planar/cylindrical solid geometry; unsupported shapes retain their enclosing boxes. The preview reports both counts. Position search has a separate four-second limit, independent of Revit scan/measurement and trial placement (each bounded to 60 seconds between API calls). Large views and long searches stop with an error. Use smaller selections or a detail view.
- With `autoLayout` omitted, the existing placement modes and project-wide duplicate check work as before.

## Files and Folders

Tools that read and write files (`load_family`, `export_document`, `save_document_as`, `open_document`) validate the path through the NetIntelligentChat file policy. If the folder is not allowed, the chat shows a card with options "Allow for this chat", "Always allow", or "Decline". Folder and permission settings are in **Settings → Access → Files**: you can allow reading any folder without questions (writing still requires an allowed folder and confirmation).

### Document export

Use `export_document` with a writable folder and a base name without an extension. Supported formats are PDF, DWG, DXF, DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ, STEP, IFC, gbXML and PNG (`format: "image"`). Use `list_export_setups` in a project to find saved CAD settings. Family documents do not provide these settings.

Preview with `dryRun: true`. For an actual export, the chat always asks for confirmation. IFC and gbXML export the model and reject view or sheet IDs. NWC requires the installed exporter. DGN requires a saved setup with a V8 seed file. gbXML requires an energy model in the project. See the [tool catalog](tools.md) for view and version requirements.

The result lists new or changed non-empty primary files, including separate view drawings written with DWG and DGN sheets. When several views are exported, Revit adds the view name to the base name and replaces its dots with hyphens. If Revit reports a partial failure, the error lists detected output paths. Check those files before retrying. Revit rolls back temporary model changes for IFC, gbXML, DWF and DWFx. Files on disk remain.

Revit calculates color fills in the background after it draws a view for the first time, for example for a PNG or `capture_view`, and refuses most exports meanwhile. The chat waits for up to about two minutes for the calculation to finish and then exports. IFC and PNG do not wait.

## EzRag Knowledge Base

EzRag is a local RAG server with MCP over HTTP. The chat supports it as a standard MCP extension and can connect it in a couple of steps.

1. Start EzRag (Docker Compose or `dotnet tool`). By default, the web UI and MCP are available at `http://localhost:8765`, the MCP path is `/mcp`. The access key is shown on the **Connect** tab (on first open).
2. Upload documents in the web UI and click **Index**.
3. In the Revit chat, open **Settings → Extensions → Add a knowledge base…**.
4. Specify the address `localhost:8765` (can be `http://host:8765` or the full `…/mcp`) and the access key. The **Check** button tests the connection and lists the tools.
5. Click **Add** — an MCP server named `ezrag` is created (`ezrag2` if the name is taken), the key is stored in an encrypted `Authorization: Bearer …` header, the "knowledge base" flag is enabled, and the confirmation mode is set to "no questions only for read-only tools".

Once connected, the knowledge base becomes the preferred source: the system prompt requires searching documents first and citing the file and page; if the server exposes `get_rules`, organization rules are loaded into the prompt once at connection time.

Available EzRag tools (with the server prefix, e.g. `ezrag_`): search, read file, list files, get a page/drawing image, and `get_rules`. Images are returned to the model as images. For details, see the EzRag and NetIntelligentChat documentation (`docs/extensibility.md`).

## External MCP

The chat can expose the same Revit tools to other MCP agents (desktop assistants, command-line agents, scripts) through its own MCP server. It is **off by default**.

1. Open **Settings → Extensions → External MCP**.
2. Tick **Enable the external MCP server**, set the port (1024-65535, default 37500) and click **Save**. The status line shows the live endpoint or the reason the server could not start (for example, the port is busy).
3. Connect the external MCP client to `http://127.0.0.1:37500/mcp` (Streamable HTTP). The server name is `revit`, and `tools/list` returns only the Code Mode tools `search` and `execute` (marked read-only when the wrapped catalog has no write tools). `search` takes an async arrow function using `search(query)`/`describe(name)`; `execute` takes an async arrow function calling `await tools.<name>(args)` for the available tools discovered through `search`.

- When the setting is saved and enabled, the endpoint starts together with Revit, before the chat panel is opened. The endpoint works on the active Revit document. Opening the chat panel for the first time after startup (or after switching to another document) recreates the host and briefly restarts the endpoint on the same port, so an external client has to reconnect.
- Calls go through the same tool provider as the chat: in **Read-only** mode write tools are hidden and refused; in **With confirmation** mode a write call opens the confirmation card in the chat panel and the write runs only after you confirm; destructive and file tools keep their always-confirm rule. Tool groups disabled in **Access** are not available either.
- The endpoint listens on `127.0.0.1` only and refuses foreign `Host` headers and browser cross-origin requests, but **loopback is not authentication**: while it is on, any local process (and any other user on a shared Windows session) can call the read tools, and write tools too if the chat is in **No confirmations** mode. Keep the switch off unless you use an external agent (see [security.md](security.md)).
- Limits: at most 16 connections at once (the rest get a best-effort 503), one tool call runs at a time (a queued call waits up to 5 seconds and then gets JSON-RPC error `-32002` "busy"), and the endpoint is stateless (GET /mcp returns 405; `tools.listChanged` is `false`). Stopping the server (clearing the setting, changing the port or closing Revit) cancels a pending call and its confirmation card.

## Revit Version Limitations

- **Revit 2020–2021**: `create_ceilings` returns a clear error (the API of these versions has no `Ceiling.Create` with a profile); `create_floors` works via `NewFloor`. PDF export requires Revit 2022+. STL export requires Revit 2021.1+, OBJ requires 2023+, and STEP requires 2025+.
- **Revit 2020–2023**: Revit finds categories for IFC export by their names in the current language. If the table `exportlayers-ifc-IAI.txt` was made in another language, `export_document` refuses the export. Rename the file, then open **File > Export > Options > IFC Options** and click **Standard** and **OK** to create a new one.
- **Revit 2020–2024**: deleting worksets via `manage_worksets` is supported only from Revit 2025.
- **Revit 2023–2025** can preload Newtonsoft.Json 13.0.1. The add-in targets 13.0.3 and uses the [compatibility shim](architecture.md#newtonsoftjson-compatibility).
- **Revit 2027**: uses `net10.0-windows` and API package `2027.2.0`; live startup was verified on Revit 2027.2 (27.2.0.39) — chat opens, the agent calls tools, and the log has no assembly version conflicts.

## Troubleshooting

- **No tab/button**: check that the `.addin` is in the root of `%APPDATA%\Autodesk\Revit\Addins\<year>\` and the DLL is in the `RevitIntelligentChat\` subfolder. Revit journal: `%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <year>\Journals\journal.*.txt` (search for `RevitIntelligentChat`, `API_ERROR`).
- **Chat does not start**: see `%LOCALAPPDATA%\RevitIntelligentChat\startup-failure.txt` and `logs\chat-YYYYMMDD.log`.
- **`MissingMethodException` in Newtonsoft.Json**. Check the version loaded by Revit and whether the plugin DLL was replaced by an old build.
- **`Assembly version conflict` for System.Net.Http in the journal**: the warning relates to other add-ins (Revit and third-party plugins); our add-in builds against 4.0.0.0 and does not create this conflict.
- **Settings/history are not reset**: delete `%LOCALAPPDATA%\RevitIntelligentChat\` with Revit closed (secrets will need to be re-entered afterwards).
