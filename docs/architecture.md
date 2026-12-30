# Architecture

## Overview

```
Revit (UI thread)
  RevitApp (OnStartup) ──► DockablePane panel + ribbon "Chat with AI"
        │
  OpenChatCommand ──► RevitChatHost.EnsureStarted(uiApp)
        │                    │
        │                    ├─ ChatHostBuilder(RevitProfile.Create(), Dispatcher)
        │                    ├─ RevitChatSurface (panel / window)
        │                    ├─ RevitCodeModeToolProvider(RevitTools, 188 tools)
        │                    ├─ StandardModules + ExternalEnginesModule
        │                    └─ RevitGateway ──► RevitApiExecutor (ExternalEvent)
        │
  ChatView (NetIntelligentChat.Wpf) ◄─► ChatHost / agent (background thread)
                                             │
                                       RevitTools.CallAsync
                                             │ ReadAsync /
                                             │ PrepareWriteAsync / ApplyWriteAsync
                                       RevitGateway (Revit UI thread)
                                             │
                                       Revit API (Document, Transaction)
```

## Projects

### `RevitIntelligentChat.Core` (`netstandard2.0`)

Does not reference the Revit API or WPF. Tests use the Core and Parquet 0.5.0 packages. The add-in compiles the matching Sources package.

- `Revit/RevitTools*.cs` — definition and handling of 188 tools (`IMcpToolProvider`, `IToolCatalog`), split across partial files: `Read`, `Edit`, `Stairs`, `Parameters`, `Documentation`, `Families`, `Analysis`, `Mep`, `Links`, `Documents`, `Project`.
- `RevitCodeModeToolProvider` opens a separate Code Mode session per external call. For the built-in agent, `RevitCodeModeModule` contributes the underlying Revit tools and configures conversation storage. `ChatHostBuilder.UseCodeMode()` then wraps the full catalog once. Both channels expose `search` and `execute`. Jint serializes calls through `RevitTools.CallAsync` with the usual access mode, confirmation cards, file policy, result sets and logging. Whole tool results up to 2 million characters can enter a script, and oversized results produce explicit errors. JSON integers outside JavaScript's safe number range arrive as decimal strings. An uncaught declined tool call reports the original refusal.
- `Revit/RevitModels.cs` — `RevitReadResult`, `RevitWritePlan`, `RevitTable`, `RevitImage`, `RevitToolException`, `ToolFailure`.
- `Revit/IRevitGateway.cs` — contract with the add-in: `ReadAsync`, `PrepareWriteAsync`, `ApplyWriteAsync`.
- `Revit/RevitSchema.cs` — JSON schema helpers (`ToolArgs.Schema`, `Str`, `Int`, `Enum`, `Obj`, `Strs`, `Ids`, `Point`, `Vector`, `Array`).
- `Revit/RevitToolGroups.cs` — 8 groups with enable flags in settings ("Access").
- `Revit/RevitProfile.cs`, `RevitPrompt.cs`, `RevitRussian.cs`, `RevitDefaults.cs` — chat profile, system prompt, Russian translations, first-run settings (`ReadWrite` — "With confirmation").

The Revit profile sets `ProvidesExternalCodeMode` so OpenCode calls `revit_execute` directly. A second JavaScript interpreter could otherwise evaluate an arrow function and return `null` without calling Revit.

Inside `execute`, use `await sleep(500)` for short pauses or `await waitFor(async () => (await tools.list_levels({})).total > 6, {interval:1000, timeout:30000})` for reads. The minimum interval is 250 ms. One pause may last up to 30 seconds, with 60 seconds of delays per script. Polling never holds the Revit work queue between calls. The external HTTP endpoint serializes whole scripts, so a second tool call may receive `-32002` after five seconds. Avoid waiting for a write from that same endpoint.

### `RevitIntelligentChat.Plugin`

Multi-target project: `net48` (R20–R24), `net8.0-windows` (R25–R26), `net10.0-windows` (R27). Compiled into a single assembly `RevitIntelligentChat.dll`:

- `Core` sources;
- `NetIntelligentChat.Sources` sources (core, WPF chat, modules);
- Revit add-in code.

External build dependencies:

- `Nice3point.Revit.Api.RevitAPI` and `RevitAPIUI` pinned versions for each year (`PrivateAssets=all`, not copied to output);
- `Newtonsoft.Json` `13.0.3` — compile-time only; the DLL is embedded as resource `RevitIntelligentChat.Libs.Newtonsoft.Json.dll`;
- `ProtectedData` (on `net8.0`/`net10.0` copied by NuGet and also embedded into resources by the `EmbedLibraries` target);
- `NetIntelligentChat.Sources` `0.5.0` (with `Jint` 4.18.2 and its `Acornima` dependency for Code Mode, plus their `System.*` dependencies); the `NicCopyBridge` target puts `nic-bridge.exe` and its config into `bridge\`. The `EmbedLibraries` target embeds `Jint.dll`, `Acornima.dll` and the other copied DLLs as `RevitIntelligentChat.Libs.*` resources. On `net48` they are renamed first, see [Library Isolation](#library-isolation-on-net-framework).
- NetIntelligentChat 0.5.0 handles card layout and status directly. A new decision card scrolls into view after the panel layout, including on first open. When the last card closes, the footer leaves its waiting state unless another activity has already changed it. `RevitProfile` sets `HashNumbersAreIds`: `#392205` in a card is an element id and gets no colour square. Write a colour into a card line through `CardColor`, which gives black as `#FF000000`.

The `.addin` manifest is generated by the `WriteAddinManifest` target, and the Debug build is copied to `%APPDATA%\Autodesk\Revit\Addins\<year>\` by the `DeployAddin` target (manifest to the root of `Addins\<year>`, files to the `RevitIntelligentChat\` subfolder).

#### Entry Point and Hosting

`InstallScope` selects the MSI: `user` (default, `%APPDATA%`, no elevation) or `machine` (all users, elevation). They have separate UpgradeCodes, because Windows Installer does not upgrade across scopes. The all-users package uses the folder that Revit reads: `%ProgramData%` up to Revit 2026, `%ProgramFiles%\Autodesk\Revit\Addins` from Revit 2027. `Core/Updates/RevitInstall.cs` holds the package names and folders for the add-in and the updater, which picks the package of the scope the running add-in was installed with.

Both MSI packages set [REINSTALLMODE=dmus](https://learn.microsoft.com/en-us/windows/win32/msi/reinstallmode) before costing when they detect an upgrade and no explicit mode was supplied. A newer add-in can bundle an older private `nic-bridge.exe`. Without this setting Windows Installer can skip the replacement and then remove the existing executable with the previous product. The updater passes the same mode to support already published installers.

An update from the chat is staged in `%LOCALAPPDATA%\RevitIntelligentChat\Updates\<year>\<id>`: the installer and the updater program, which runs from there until Windows Installer ends. `Core/Updates/RevitUpdateFiles.cs` deletes these folders once per Revit session. It deletes the program first: Windows refuses while the program runs, so the folder of a waiting update stays. A named mutex keeps the cleanup of one Revit away from a folder that another one is still filling.

Revit may restore the docked pane before the ribbon command runs. Visibility queues a single request. The next Idling callback with a document attaches the chat if the pane is still visible and empty. Until then `RevitPaneView` shows a background and a hint, because WPF paints an empty pane black. The settings window uses the Revit main window handle as its native owner and does not block Revit; the chat is covered until it closes.

- `Entry/RevitApp.cs`, `Entry/RevitRibbon.cs` — `IExternalApplication`; on startup installs the `AssemblyResolve` handler (`EmbeddedLibraries.Install`), registers the dockable panel `RevitPaneProvider` (GUID `2E9A8F41-5C7D-4B6E-9F10-7A3D4C8E1B62`, right side, min. 420×400, hidden by default), and builds the ribbon: a "RevitIntelligentChat" tab/panel with a "Chat with AI" button (labels from `RevitUiText`, updated when the chat language changes). When `settings.json` has `ExternalMcp.Enabled = true`, startup resolves `UIApplication` from the non-public field of `UIControlledApplication` (`m_uiapplication`, looked up by field type without depending on the name) and calls `RevitChatHost.EnsureStarted(uiApp)`, so the loopback MCP endpoint starts before the chat panel is opened. Startup errors are written to `%LOCALAPPDATA%\RevitIntelligentChat\startup-failure.txt` and do not crash Revit.
- `Entry/OpenChatCommand.cs` — `IExternalCommand`; calls `RevitChatHost.EnsureStarted(uiApp)` and `host.OpenChat()`.
- `Hosting/RevitChatHost.cs` builds one shared host per Revit session. On Revit's `Idling` callback it passes the active document to `ChatHost.SetContext`, which changes the header; the conversation and the running agent go on. A host made for External MCP before a document was open is replaced once, when the first document opens, unless the chat has been shown by then. The host uses `RevitCodeModeToolProvider` for external clients, the standard chat modules, Revit theme and language, and the external engines module when enabled at build time.
- `Hosting/DocumentGate.cs` lets the agent work only in the document it knows, because ids and sets of one document can hit other elements in another. A switch made by the agent's own call does not stop it. After a switch made by the user every call is refused until `get_active_context` has shown the new document. If the user disabled the group of that tool, one refusal that names the document is enough. Documents outside the list of allowed models are refused as well. Tools that find another open document by its name (`list_documents`, `compare_models`, `export_families`, `close_document`) skip those as well. `RevitGateway` and `RevitModuleCalls` share the gate of the chat; it is tested without Revit. Clients of External MCP have a gateway and a gate of their own, so a document they looked at is still unknown to the chat's agent. All these clients share that one gate, because External MCP is stateless.
- `Hosting/RevitChatSurface.cs` — `IChatSurface`: inserts the WPF chat view into `RevitPaneProvider.Root` and shows the panel; if the panel is unavailable, creates a separate 520×760 window owned by the main Revit window.
- `Hosting/RevitModuleCalls.cs` runs the tools of other add-ins ([guide](addin-tools.md)) through the same queue, see [Tools of other add-ins](#tools-of-other-add-ins). `Hosting/ModuleCallGate.cs` holds their order and nesting and is tested without Revit.
- `Hosting/RevitApiExecutor.cs` schedules the queue through a UI-dispatched `ExternalEvent`. A denied or failed raise fails the affected queued calls. Cancellation removes waiting calls. A running call reports its actual outcome once the Revit operation returns. Shutdown faults pending calls and disposes the event.

#### Revit Layer (`Revit/RevitGateway*.cs`)

`RevitGateway` implements `IRevitGateway`; the `Dispatch` files map tool names to read and write handlers, split by domain:

- `Model.cs` — model info, views, sheets, schedules, materials, rooms/areas/spaces, phases, revisions, project info, worksets;
- `Elements.cs` — element search and card, parameters, geometry, relations, clashes, distances;
- `Edit.cs` — parameters, transformations, deletion, type change, creation of levels/grids/walls/floors/ceilings/rooms/families/materials/groups/joins;
- `Docs.Views.cs`, `Docs.Annotations.cs`, `Docs.Sheets.cs` — views, templates, filters, overrides, tags, notes, dimensions, revisions, sheets, viewports, schedules;
- `Graphics.cs` — element selection in the window, compound structure layers, view graphics inspection and filter checks, filter copying, temporary isolation, interior room elevation views;
- `FamiliesMepLinks.cs` — family loading and types, MEP systems and connectors, links and shared coordinates;
- `Documents.cs` — open/save/close/synchronize, saved CAD setup discovery, export (PDF, DWG, DXF, DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ, STEP, IFC, gbXML, PNG), purge unused, worksets;
- `ProjectSetup.cs`, `Site.cs`, `RoofCurtain.cs`, `StairsTypes.cs`, `TitleBlocks.cs`, `PatternsStyles.cs`, `Appearance.cs`, `ColorFill.cs`, `Purge.cs`, `Fidelity.cs` - project units/phases/location, view templates, topography/pads/room boundaries/rooms, extrusion roofs, curtain grids/mullions, stairs types, title blocks, patterns/object styles, appearance assets, color fill schemes, selective purge, model fidelity comparison (`compare_models`);
- `Qa.cs` — statistics, model health, parameter fill, duplicates, naming, untagged elements, sheet analysis, family audit;
- `RevitHelpers.cs` — units, JSON arguments, categories, parameters, types, formatting.

## Flows and Transactions

1. The agent calls a tool from a background thread.
2. `RevitTools` checks the group and write mode, then calls the gateway.
3. `RevitGateway` queues the work in `RevitApiExecutor`; the `ExternalEvent` executes it on the Revit UI thread.
4. **Read**: `ReadAsync` returns `RevitReadResult` (`Json`, `Table`, `Extra`, `Images`).
5. **Write** (`WriteAsync` in Core):
   - `PrepareWriteAsync` validates arguments against the document, resolves names to `ElementId`, builds card rows and `Payload`. The model is not modified; `dryRun=true` stops here.
   - `ConfirmationRequest` is shown to the user (except `AlwaysConfirmed` tools, which always ask with a card: `delete_elements`, `delete_cad_imports`, `purge_unused`, `delete_schedule`, `save_document`, `save_document_as`, `open_document`, `close_document`, `sync_with_central`, `export_document`).
   - `ApplyWriteAsync` verifies the exact open document captured during preparation before applying the payload. Closing or reopening that document invalidates the plan. Switching active documents also invalidates ordinary write plans. `close_document` can target a specific open document and checks that document before closing it. An export that Revit refuses during a background calculation is repeated in later external events until `Document.IsBackgroundCalculationInProgress` is false.
6. `InTransaction` in `RevitGateway.WriteCore.cs`: `RevitFailureCollector` deletes warnings (they are returned in `warnings`), rolls back the transaction on error; errors are formatted as `ToolFailure("Revit did not apply the change: …")`, and IDs of offending elements are added to the message. After writing, many tools re-read values (for example, `set_parameters` returns `verified`).
7. Exceptions roll back the transaction; tool errors are returned to the model as an error result rather than hidden.

Datasets (`sN`) are published in Core after receiving the `RevitTable` from the gateway: `DataSetScope` is an `AsyncLocal` that does not survive crossing `ExternalEvent`, so publishing is performed in the caller thread context (`DataSetPublisher.Publish`).

For tables with at least 1,024 rows and unique, nonempty headings, `RevitParquetPages` stores compressed bytes in memory. Smaller or ambiguous tables retain positional rows. Page reads and supported filters and groups project columns. Batch writes read the required columns one group at a time. Sorting the full input or exporting can still materialize it. NetIntelligentChat preserves exact Int64 comparisons in filters, sorting, minimum and maximum. Code Mode passes wide integer IDs to JavaScript as decimal strings.

The built-in store lasts for one conversation and is emptied when the agent goes on in another document (`IRevitGateway.DocumentChanges`), because its sets hold element ids. External MCP creates a fresh store for each script and exposes set viewing, transformation and removal within it. File import and export through the dataset module remain exclusive to chat. External clients must consume a query result inside the same `execute` call.

### Tools of other add-ins

NetIntelligentChat finds the registered modules, asks the user for permission and shows the cards. `RevitModuleCalls` implements its `IHostCallExecutor`:

1. The action gets `object[] { UIApplication, Document }`. The active document has to be the one the agent knows (`DocumentGate`), and for a change the one the card was prepared for.
2. A write runs in a `TransactionGroup` named "module: tool", which `Assimilate` turns into one Undo entry. An exception rolls the group back. A reading tool and the preparation of a card always end with a rollback; an empty group costs less than 0.1 ms and leaves no trace.
3. `FailuresProcessing` is handled only during the call and only for the document that was active at its start: warnings are removed, errors roll the transaction back, both are reported to the model. Without it Revit would show a dialog.
4. A transaction left open makes `IsModifiable` true after the action. A **group** left open is worse: `Assimilate` still returns `Committed`, and Revit discards everything when the event handler returns. So the queue ends the pass after such work (`endsPass`), and the next external event checks whether `DocumentChanged` reported `TransactionGroupRolledBack` for the group of the chat. Only then the result goes to the model.
5. Work asked for from inside running work runs at once in the same group. From another thread it is refused, because Revit would wait for itself.

The option `no-transaction-group` leaves the group out for calls that Revit refuses inside one. External engines get the modules through `RevitCodeModeToolProvider.With`; the provider of External MCP stays without them.

## Units and Name Resolution

- Lengths and coordinates in arguments and responses — **mm**, areas — **m²**, volumes — **m³**, angles — **degrees**.
- Revit parameter values are read and written via string values (`GetValueString`/`SetValueString`), i.e. in project display units.
- A parameter is looked up by name, `BuiltInParameter` (for example, `ALL_MODEL_MARK`), shared parameter GUID, or alias; resolution does not depend on the Revit UI language.
- A category accepts `OST_*`, an English name (`Walls`, `Doors`), aliases, or a localized name.

## Newtonsoft.Json Compatibility

Revit and third-party add-ins load different versions of Newtonsoft.Json into the process with the same assembly identity `13.0.0.0`:

| Revit | Newtonsoft.Json file | File version |
|---|---|---|
| 2020 | `Newtonsoft.Json.dll` | 9.0.1 |
| 2021–2022 | `Newtonsoft.Json.dll` | 11.0.2 |
| 2023–2025 | `Newtonsoft.Json.dll` | 13.0.1 |
| 2027 | `Newtonsoft.Json.dll` | 13.0.3 |

In 13.0.1–13.0.3, the `JToken.ToString(Formatting)` overload is missing (it was restored only in 13.0.4). If compiled against 13.0.4, calls from `NetIntelligentChat.Sources` fail with `MissingMethodException` on Revit 2023–2027 or when Newtonsoft 13.0.1–13.0.3 is loaded by other add-ins.

Solution:

- the project compiles against **Newtonsoft.Json 13.0.3**;
- `Hosting/NewtonsoftCompat.cs` adds an internal extension method `ToString(this JToken, Formatting)` to the `Newtonsoft.Json.Linq` scope, forwarding the call to `ToString(Formatting, JsonConverter[])`, which exists in all 13.x versions; when compiling against 13.0.4, the built-in method wins;
- `EmbeddedLibraries` loads the embedded resource `RevitIntelligentChat.Libs.Newtonsoft.Json.dll` if the environment did not provide a suitable assembly (Revit 2020–2022, etc.).

For `net48`, the project also builds against `System.Net.Http` 4.0.0.0 from .NET Framework (target `UseFrameworkSystemNetHttp`), otherwise Revit logs `Assembly version conflict` (Revit keeps 4.0.0.0 in the process, while the `net48` reference assembly is 4.2.0.0).

## Library Isolation on .NET Framework

Revit 2020–2024 runs all add-ins in one AppDomain and ships `System.Runtime.CompilerServices.Unsafe` 4.0.x, which has no `IsNullRef`. Jint and Acornima need 6.0. `AssemblyResolve` handlers run in registration order and the first answer wins, so an add-in that resolves by simple name could give Jint the old assembly. Every Code Mode call then failed with `MissingMethodException`.

For `net48`, `src/Build/IsolateLibraries.targets` renames each copy-local library to `RevitIntelligentChat.<name>` after reference resolution and before compilation. It uses Mono.Cecil to update references between the libraries and removes their strong names. The add-in compiles against the renamed copies, and `EmbeddedLibraries` loads them. The build fails if a library is mixed-mode or exposes internals to another renamed library. `Newtonsoft.Json` keeps its public name.

`tests/RevitIntelligentChat.Isolation.Tests` runs the Release R22 add-in on .NET Framework with an old `Unsafe` and a competing resolver, and exercises Jint, Parquet and PdfPig.

## Revit Version Compatibility

Conditional symbols: `REVIT2020` … `REVIT2027`, `REVIT2021_OR_LATER` … `REVIT2027_OR_LATER`.

- `Floor.Create` and `Ceiling.Create` with profiles are available starting with Revit 2022; on 2020/2021, floors are created via `Document.Create.NewFloor`, and ceiling creation returns a clear `ToolFailure` error.
- `IndependentTag.GetTaggedLocalElementIds` is used from 2022; on 2020/2021 — `TaggedLocalElementId`.
- Deleting worksets via `DeleteWorksetSettings` — only from Revit 2025.
- PDF export (`ExportPDF`) — from Revit 2022.
- `ParameterFilterRuleFactory`: string rule overloads without `caseSensitive` — from Revit 2023; on 2020–2022 the three-argument form is used.
- `ElementId`: `.Value` for `REVIT2024_OR_LATER` and above, `.IntegerValue` for 2020–2023.
- `SpatialElement` collectors: `Room`, `Area`, `Space`, `SpatialElementTag` cannot be passed to `OfClass` directly (Revit throws "not in Revit's native object model"); `OfClass(typeof(SpatialElement))`/`SpatialElementTag` is used with LINQ filtering.

## Localization and Data

- By default, chat theme and language are "same as Revit": `HostTheme` (`RevitTheme.PrefersDark`) reads `UIThemeManager.CurrentTheme` on Revit 2024+ (on 2020–2023 the UI is light), `HostLanguage` (`RevitLanguage.Current`) uses `Application.Language` (`ru-RU`, `en-US`, …); if unavailable, the Windows language/theme is used. The user can choose language and theme explicitly in settings; `Loc.Changed` updates the chat title and ribbon button/tooltip labels (`RevitUiText`: Russian for `ru`, English otherwise). Russian profile texts are registered via `Loc.Register(LanguageCodes.Russian, RevitRussian.Entries)`.
- Data directory: `%LOCALAPPDATA%\RevitIntelligentChat\` (`settings.json`, encrypted secrets and history, `logs`, `instructions`, `commands`, `workspace`). Secrets and history are encrypted with the current user's DPAPI via NetIntelligentChat.
- Chat startup log: `%LOCALAPPDATA%\RevitIntelligentChat\logs\chat-YYYYMMDD.log`; add-in startup errors — `%LOCALAPPDATA%\RevitIntelligentChat\startup-failure.txt`.
