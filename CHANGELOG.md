# Changelog

## 0.11.3 - 2026-12-31

- The chat stays open and keeps its conversation when another document becomes active. Before, every switch, also one made by the agent when it opened or created a file, ended the answer and started an empty chat.
- When you switch to another document during a task, the agent has to look at it before it can read or change anything, because element ids of one document can mean other elements in another. A document outside the list of allowed models stays closed to it, also when it is open in the background: `list_documents`, `compare_models`, `export_families` and `close_document` no longer find it. External MCP clients are checked separately from the chat.
- After a saved chat is opened again, the agent knows what was said in it, also with an external program such as Claude or OpenCode. It gets the text of the chat with your next message. Results of tools are not saved, so it reads the data again when it needs it. The same happens after the program was restarted.
- `open_document` and `close_document` return `activeDocument`, the document the tools work in from then on.
- Updated NetIntelligentChat to 0.5.0.

## 0.11.2 - 2026-12-25

- `tag_elements` with `categories` tags only elements on the level of the plan. Before, windows of the floor below could be tagged on the plan above. Skipped elements are listed by level, and the new `levels` tags elements of other levels, for example of a split level on the same plan.
- `create_walls` accepts `topLevel` with `topOffset` for a top constraint and `locationLine` for the line of the wall that `start` and `end` describe.
- `place_schedules_on_sheet` without `point` uses the real size of the schedule and does not cover viewports or other schedules. A schedule that has no free place is no longer put past the edge of the sheet; it is reported with its size.
- `purge_unused` has two new targets, `systemTypes` for unused wall, floor, roof and ceiling types and `parameters` for unused shared parameters. Both must be named explicitly and are not part of `all`.
- The instructions for the agent no longer name tools that do not exist (`create_revisions`, `export_schedule`, `set_keynote`), and tell it to recreate a family from its definition instead of simple boxes.

## 0.11.1 - 2026-12-25

- `arrange_annotations` uses the real size of each tag. Before, every tag counted as 4 mm high, so a tag of two lines, for example the name and number of a space, could be put on top of its neighbour, and short tags took more room than they need. The preview takes a few seconds longer when tags have leaders.
- The confirmation card of `arrange_annotations` shows rounded moves, `19 mm` and not `19.000000000000004 mm`.

## 0.11.0 - 2026-12-25

- Added opt-in `autoLayout` to `tag_elements` for previewing and placing horizontal tags with free leaders on one view.
- Added always-confirmed `arrange_annotations` to reposition existing tag heads and adjustable linear dimension text in supported views. Preview estimates conflicts with labels, leaders and model geometry; dimension references and defining lines are checked before commit. A tag is not moved onto its own symbol, the elbow of its leader moves with it, and the preview names visible categories that are not checked. Results require visual inspection.
- `create_mep_runs` applies the requested round duct diameter, validates duct shape and sizes, and rolls back ducts whose explicit sizes cannot be verified. `get_mep_connectors` now returns dimensionless direction components instead of millimetre-scaled components; origin and dimensions remain in mm.
- A sign-in in the browser that an agent program such as Gemini CLI opens on the first message waits five minutes. Before, it was ended after 60 seconds.
- **Stop** and Esc work while an agent program is starting or waiting for its sign-in.
- GitHub Copilot CLI is no longer listed as installed when only the `copilot` launcher of VS Code is on the computer.
- When an agent program or an MCP server crashes, the message shows the reason and not only the technical lines below it.
- Confirmation cards no longer show a colour square in front of element ids of six or eight digits. Colours keep theirs; a colour of decimal digits only is written with its alpha, `#FF000000` for black. The card of `manage_graphics_styles` now shows its colours too.
- `capture_view` and `export_document` show the current state of a view or sheet. After some edits, for example a move of a space or room tag, Revit used to return the earlier picture, and PNG, PDF, DXF and DWF files kept the old position.
- Updated NetIntelligentChat to 0.4.2.
- `create_dimensions` measures round ducts, pipes and conduits to the centre line. Before, the value was wrong and became 0 when the dimension was changed. Without `axis`, parallel walls, grids, ducts, pipes, conduits and cable trays are measured across. An element that is not square to the dimension is now reported; before, Revit showed a wrong value for it.

## 0.10.0 - 2026-12-24

- Create or copy an RFA without reloading it into a project with `create_family_document`. Inspect the active family with `inspect_family_document` and apply ordered, confirmed changes in one transaction with `edit_family_document`; save separately. Supports types, parameters, formulas, materials, extrusions and round duct connectors.
- Added `get_plan_view_range` to inspect plan range references and offsets, and `move_sheet_items` to move existing viewports and schedules to explicit sheet coordinates with preview and read-back.
- `override_graphics` preserves unspecified direct overrides; use `reset=true` to clear direct overrides on selected targets.
- `analyze_sheet_layout` detects schedule overlaps and outside-sheet placement and reports missing bounds instead of assuming an A3 sheet.
- An export right after a PNG export or `capture_view` waits until Revit finishes its background calculation of color fills. Revit used to refuse it with a message, and the tool reported a failure.

## 0.9.0 - 2026-12-24

- One button under the input field opens a window with the provider, the model and the reasoning effort: the providers and the agent programs found on the computer on the left, the models on the right, the effort below, a search over all models above. Nothing changes until a model is picked. Another provider goes on with the conversation, another agent program starts a new chat, and the window says so before the choice.
- A second click on the button of a list under the input field closes the list. Before, it opened again.
- After a choice of a model or an access mode the cursor is in the input field.
- Another agent program chosen for a conversation opened from the chat list starts a new chat. Before, it went on without the earlier messages, although they were on the screen.
- In Revit 2020-2023, IFC export is refused when the IFC category table was made for another Revit language, and the message says how to create a new one. Such an export used to report success for a file without walls and other building elements.
- Added `list_paintable_faces` and `paint_faces` to inspect, apply and remove paint on explicit element faces.
- Added `list_mep_types` for run and system types and `check_mep_network_sizes` to review duct/pipe size changes, branches, connector mismatches and coverage limits.
- Added `create_mep_fittings` for explicit free connectors (including takeoffs) and `create_spaces_from_linked_rooms` for selected linked rooms with explicit host level/phase. Both require confirmation and recheck inputs before writing.
- Updated NetIntelligentChat to 0.4.0.

## 0.8.0 - 2026-12-24

- Added DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ and STEP to `export_document`. Use `list_export_setups` to discover saved DWG, DXF and DGN setups in a project and `dryRun` to preview the export.
- IFC, gbXML, DWF and DWFx now roll back temporary model changes. Failed exports report any new or changed output files detected on disk.
- Export preview rejects unprintable views for formats that require printing. IFC and gbXML reject view and sheet IDs. STL requires Revit 2021.1 or later.
- A PNG export keeps a base name with dots, such as `Plan 1.2`. Revit used to cut it at the last dot.
- Fixed the gbXML export in Revit 2027. Revit refused it without an open transaction.
- Codex and other agent programs installed by npm start when the `PATH` of the computer is longer than 8191 characters. Windows ignored such a `PATH`, and the program did not find Node.js. The chat now leaves missing and repeated folders out of a long `PATH` for the programs it starts; the `PATH` of the computer is not changed.
- The error messages of Windows about an agent program are readable when Windows is not in English.
- Updated NetIntelligentChat to 0.3.1.

## 0.7.0 - 2026-12-23

- With an external engine such as Claude, the model and the reasoning effort are chosen under the input field. The choice applies to the next answer and is remembered for each engine.
- The usage limits of the account are shown under the input field: the one that ends first on the button, all of them in its panel. This works with Claude under a subscription and with engines that report their quota.
- **Settings → Updates** also checks the program of the selected engine. After a confirmation it updates `claude` and the programs the chat installed itself; for other programs it only tells about a new version. Automatic checks stay off by default.
- Other Revit add-ins can give their tools to the chat. The new package `RevitIntelligentChat.Contracts` adds a few source files to the add-in: `ReadRevit` and `WriteRevit` declare a tool, `ChatToolSources.Register` offers it. The chat runs the tools in a valid Revit API context. A change is confirmed with a card and is one entry in the Undo list. See the [guide](docs/addin-tools.md) and `samples/WallTools`.
- A new module is off until the user switches it on in **Settings → Access**. The chat says once that a new module offers its tools.
- Dates in the arguments of a tool arrive as they were written. They used to be converted to the local time zone.
- Updated NetIntelligentChat to 0.3.0.

## 0.6.1 - 2026-12-23

- The installer that an update from the chat downloaded is deleted at the next start of Revit after the installation. Installers left by earlier updates are deleted too.
- The steps of an answer name the Revit tools a script calls (**Script: list_levels, create_levels**) or what the agent looks for (**Tool search: walls**). With Claude they showed only `execute` and `search`.
- With Claude as the agent, a change you declined is shown as declined and not as an error.
- Updated NetIntelligentChat to 0.1.20.

## 0.6.0 - 2026-12-23

- Added Claude as an agent: the chat works through the `claude` program installed on the computer and the sign-in made in it, without an API key. Claude gets only the Revit tools of the chat, with the same access mode and confirmation cards.
- The chat finds the agent programs installed on the computer and offers them on the first screen and in the settings.
- One button shows and hides the chat list. It keeps its icon and place.
- Reworked the settings window: shorter texts, clearer layout, rare fields folded.
- Fixed the template list in the settings, which stayed empty after a template was chosen.
- Updated NetIntelligentChat to 0.1.19.

## 0.5.0 - 2026-12-22

- Fixed `MissingMethodException: Unsafe.IsNullRef` on Revit 2020–2024 when another add-in supplies an older `System.Runtime.CompilerServices.Unsafe`: every Code Mode call failed. The embedded libraries now have their own assembly names and cannot be replaced by versions from Revit or other add-ins.
- Fixed upgrades that could leave out nic-bridge.exe when the new add-in bundles an older bridge.
- Added opt-in GitHub release checks for MSI installations. The add-in verifies the installer for the active Revit year and waits for Revit to exit before starting Windows Installer.
- Added a second MSI for every Revit version, `-AllUsers`, which installs the add-in for all users of the computer and needs administrator rights. The MSI without this suffix still installs for the current user without them.
- Fixed the black chat pane when Revit restores it at startup. The pane now shows a hint in the Revit theme, and the chat opens there once a model is active.
- The settings window no longer blocks Revit and cannot be minimized out of sight.
- Added a button that hides the chat list in a narrow pane.
- Added an icon to the ribbon button.
- Updated NetIntelligentChat to 0.1.18.

## 0.4.0 - 2026-12-22

- Attach files to the built-in chat using the paperclip, drag and drop or Ctrl+V. Use **Paste file paths…** for long paths and lists.
- Select PDF pages, extract text and use Windows OCR for scans. Check recognized dimensions against the original drawing.
- Set a goal with `/goal`, pause or resume it, and run up to five turns at a time.
- Optionally connect DeskDive through MCP. Desktop access is off by default and each call requires confirmation.
- Updated NetIntelligentChat to 0.1.16. These features work with the built-in agent and a model API key without an external ACP agent.

## 0.3.1 - 2026-12-22

- Updated Snappier from 1.1.6 to 1.3.3 in the core and Revit add-in to resolve NuGet warning NU1903.

- Updated NetIntelligentChat to 0.1.15. Code Mode supports cancellable `sleep` and `waitFor` in chat, ACP and external MCP. Shared packages now handle exact integer IDs and confirmation card layout and status, removing both Revit build patches.

## 0.3.0 - 2026-12-20

- Bound pending writes to the exact open Revit document and refreshed the chat context after a document change. Closing and reopening a model invalidates earlier plans.
- Fixed Revit queue cancellation and shutdown handling. Confirmation cards scroll into view and restore the input hint after the last decision.

- Updated NetIntelligentChat to 0.1.14. The built-in agent discovers Revit tools and enabled modules through one Code Mode catalog. External MCP has a separate set store per script.
- Added in-memory Parquet for large result sets, projected reads for write plans, named page items and continuation offsets.
- Preserved wide identifiers across JavaScript, filtering and aggregation. Retained confirmation card scrolling and status recovery.

## 0.2.0 - 2026-12-20

- Issue #5 batch 3 (full-fidelity verification and family/type authoring, live-verified on Revit 2022): catalog now has **175 tools** in 8 groups.
  - Added `compare_models` (read): compares the active target document with another open project document (`otherDocument`, default the only other open project document) across project info/units/points/sites, phase names/order, levels, materials (class/color/transparency/shininess/smoothness/description/URL/appearance asset/patterns), family types with instance counts, category instance counts, views/view templates (type/scale/detail/discipline/template/phase/phase filter), sheets (title block, placed views, schedules), schedules (fields/field names/key/template), rooms (name/level/placed/area/perimeter) and warnings (counts by text). Optional `sections` filter and `maxRows` cap; returns a difference dataset (`section`, `change`, `key`, `field`, `source`, `target`) plus per-section source/target counts. The system prompt now directs agents to verify reconstructions with `compare_models`.
  - `manage_family_types`: added `action=update` and `values` object to set type parameter values after `duplicate`/`rename` or for `update` (validated in prepare; returns `valuesApplied`/problems); always confirmed.
  - `create_family`: tag categories without a dedicated family template (Planting Tags `OST_PlantingTags`, Property Line Segment Tags `OST_SitePropertyLineSegmentTags`, Property Line Tags `OST_SitePropertyTags`) now resolve to the generic tag template for `ViewBased` and basic mode applies the requested category to the family, so the loaded tag types work with `tag_elements`.

- Issue #5 batch 3 review fixes (live-verified on Revit 2022, 39 Core tests pass):
  - `compare_models`: section read failures are no longer swallowed — they are recorded in `sectionStats[section].errors` and `extra.errors`, and the section is marked `compared=false` / `notComparedSections` instead of being reported as matching; duplicate snapshot keys no longer use ElementIds (views include `[ViewType]`, collisions get `name #2` suffixes); `families` now includes system element types (walls, floors, roofs, stairs, pipes, etc.) alongside family types, all with instance counts; source selection ignores linked and family documents (explicit `otherDocument` included); instance/category counts are collected in one pass; `maxRows` is capped (max 20000) and `maxRows` returned; material color reads check `Color.IsValid`; cancellation is checked throughout.
  - Extracted the pure diff engine to Core (`RevitFidelityDiff`) with unit tests for missing/extra/changed, zero-difference stats, maxRows clamping/counting, section resolution (`all`, case, unknown), `compared=false` errors and unique key suffixes (39 Core tests total).
  - `manage_family_types`: the confirmation card previews parameter values (truncated, up to 10 entries); `rename` to the current name with `values` applies the values; `newName` is rejected for `update`/`delete`; failed values are reported as `not applied`; when no value can be applied the change is rolled back, and `strict=true` rolls back on any value failure. Always-confirmed behavior now also covers `manage_family_types` in "No confirmations" mode.
  - `create_family`: category reassignment in basic mode is limited to the three tag-fallback categories (no arbitrary reassignment), also applies when an explicit template is given for those categories, and a failed category assignment is reported in warnings instead of failing the operation silently.
  - `docs/testing.md` documents the `compare_models` rounding/section-error behavior.

- Issue #5 batch 2 (full-fidelity recreation tools, live-verified on Revit 2022): catalog now has **174 tools** in 8 groups.
  - Project setup/cleanup: `set_project_units` (unit names/formats/rounding across Revit 2020-2027), `manage_phases` (phase filter create/update/delete with presentations and view usage; phase rename reports the Revit read-only API limitation), `manage_project_location` (move/rotate project base point, move/survey point, clipped state, acquire coordinates, update SiteLocation), `purge_unused` targets for unused types, materials, fill patterns, line patterns, view templates, views, filters and schedules (per-element deletion isolation; types preserve non-FamilyInstance/parameter type references), `manage_view_templates` (duplicate with parameter inheritance, rename, delete), `create_title_block` (A0-A4/NewSize metric title block templates, save/load; sheets adopt the size), `create_view_template` from explicit view settings, `create_view` Rendering (`ImageView` from `imagePath`) with phase/phaseFilter/discipline, `set_view_properties` phaseFilter.
  - Graphics/materials: `manage_patterns` (line and fill patterns create/update), `manage_graphics_styles` (object styles category weights/colors/line patterns and material surface/cut patterns/colors), extended `create_material` (materialClass/keywords/url/patterns/colors/useRenderAppearanceForShading and appearance asset assign/duplicate; fixed dropped fields), `manage_appearance_assets` + `list_appearance_assets` (duplicate/assign/update via `AppearanceAssetEditScope`), `manage_color_fill_schemes` + `list_color_fill_schemes` (duplicate/update/delete/apply/ColorFillLegend; entries update matching values and rows in use follow Revit rules).
  - Site/rooms: `create_topography` (TopographySurface 2020-2023, Toposolid 2024+), `create_building_pads`, `create_room_separation_lines`, `repair_rooms` (base name/number preserved, boundary diagnostics), `create_rooms` now returns placed/baseName/area/perimeter/loop closure and problems for unplaced rooms.
  - Model elements: `create_roofs kind=extrusion` from an open vertical-plane profile polyline (exact source bbox verified), `manage_curtain_mullions` + `get_curtain_grid` (add/retype/remove mullions on wall/roof curtain grids), `create_railings kind=path` open polyline support (`closed` option) and stairs railing replacement, `manage_stairs_types` (duplicate/update/rename/delete real StairsTypes with riser/tread/run width/run/landing/support/notch parameters), `create_stairs` resolves valid StairsTypes robustly, rejects unusable legacy ElementType copies, replaces auto railings by type, returns actual risers/treads/run widths/elevations; `create_schedule scheduleType=noteBlock` and note block detection in `list_schedules`; `create_family` template inference from `category`/`placementType` (tags/annotations/detail items/title blocks).
  - Defects: `get_schedule_data` fallback fills string cells (Door/Window/Room schedule values verified), `create_material` no longer drops materialClass/url/keywords/patterns, `ResolveLinePattern` uses the given segments (with Dot length 0 normalization), `manage_view_templates`/viewport scheduling fixes from batch 1 retained.

- Issue #5 batch 2 review fixes (live-verified on Revit 2022, all 16 builds and 31 Core tests pass):
  - `purge_unused`: `targets: ["all"]` now covers only safe defaults (types, materials, fillPatterns, linePatterns, viewTemplates, filters); views and schedules are explicit opt-in targets, key schedules are skipped. Fill/line pattern reference checks include color fill scheme entries and view category/element overrides; unused type detection includes railing baluster/post families and rail profiles. On Revit 2024+ `Document.GetUnusedElements` is used for types/materials/patterns/view templates. The plan lists every candidate (no six-example truncation) and apply reports cascade-deleted elements with labels.
  - Transactions: `repair_rooms` runs each replacement in a `SubTransaction` (rolls back and keeps the existing room when placement fails), copies writable room parameters (department, occupancy, limits/offsets, custom values) and attempts phase preservation; `manage_curtain_mullions` add/replace runs per item in a `SubTransaction` and restores existing mullions when no replacement is created; `manage_patterns` fill-pattern target changes delete and recreate atomically with rollback; `manage_color_fill_schemes update` honors `replaceEntries=false` by preserving unlisted entries and states removal semantics on the card.
  - Tool schemas/descriptions: `manage_project_location` exposes `siteId`, `siteName`, `latitudeDeg`, `longitudeDeg`, `timeZone`, `placeName`; `manage_phases` presentations use `DontShow`/`ShowByCategory`/`ShowOverriden`; corrupted placeholder characters fixed in plan/error strings and descriptions; `manage_project_location`, `manage_stairs_types` and `manage_phases` are always confirmed; `create_topography` uses near-linear deduplication and non-collinearity checks and skips duplicate points.
  - Tests: new `Catalog_AllToolSchemasAreWellFormed` and review-fix catalog assertions (31 tests total).

- Issue #5 batch 2 follow-up review fixes (live-verified on Revit 2022, all 16 builds and 32 Core tests pass):
  - `repair_rooms` calls `doc.Regenerate()` inside the subtransaction before reading `Area`/boundaries for the placed check; `manage_curtain_mullions replaceExisting` rolls back when fewer replacements are created than existed (partial creation counts as failure and restores existing mullions).
  - `manage_patterns` refuses fill-pattern target changes when the pattern is referenced by materials, filled region types, color fill schemes, parameters or view filter/category/element overrides, reporting the references; unreferenced target changes recreate atomically with a card warning; `manage_patterns` is always confirmed.
  - `purge_unused`: view override references for fill and line patterns are collected in one scan instead of separate passes; Revit 2024+ uses `Document.GetUnusedElements` directly per target; the plan card previews up to 25 names per target plus "… and N more" (full ids remain in payload/result).
  - `manage_graphics_styles`, `set_project_units` and `manage_appearance_assets` are always confirmed. Pure decision helpers (`RevitToolLogic`: entry preservation, mullion/room rollback decisions) are covered by Core tests (32 total).

- Agent tool discipline and first defect batch: strengthened the system prompt and 12 tool descriptions (inspect before writes, no silent placeholders, explicit fidelity options, post-write verification; key guardrails tested); fixed `create_view` east/west Section/Detail view bases, `create_dimensions` for grid/level/reference-plane references, `tag_elements` global `onlyUntagged` duplicate prevention, size-aware auto placement with overlap/outside-sheet warnings for views and schedules, and `analyze_sheet_layout` `outsideSheet` reporting.
- Updated the shared chat to `NetIntelligentChat.Sources` 0.1.13 and enabled **Code Mode** for the 156-tool catalog: `RevitChatHost` wraps `RevitTools` in `CodeModeToolProvider`, so the built-in agent and External MCP clients see only `search` and `execute`. `search` discovers tools, summaries, TypeScript-like signatures and input schemas; `execute` runs a JavaScript async arrow function in a Jint sandbox calling `await tools.<name>(args)` with serialized upstream calls, cancellation/awaiting of un-awaited calls, preserved access mode/confirmation cards/file policy/result sets/logging and compact JSON results. `NetIntelligentChat.Sources` 0.1.13 brings Jint 4.18.2 and Acornima; the plugin embeds `Jint.dll`, `Acornima.dll` and their `System.*` dependencies through `EmbedLibraries` so the deployed add-in stays a single `RevitIntelligentChat.dll`. Live-verified on Revit 2022 over External MCP (`tools/list` -> `search`/`execute`; `search` found `list_levels`; `execute` returned the model info and 6 levels, using the embedded Jint/Acornima).

- Updated the shared chat to `NetIntelligentChat.Sources` 0.1.12: **External MCP** (**Settings → Extensions → External MCP**, loopback HTTP `http://127.0.0.1:37500/mcp` by default, off by default) exposes the same 156 tools to external MCP agents under the chat's access mode and confirmation cards. When the saved setting is enabled, the add-in creates the chat host at startup (resolving `UIApplication` from `UIControlledApplication`) so agents can connect before the chat panel is opened; live-verified on Revit 2022 with startup, handshake, tools/list and read calls (`get_model_info`, `list_views`).
- Added `get_family_definition` (read-only `.rfa` to declarative JSON: parameters, types, reference planes, curves, forms, connectors, nested/profile families, filled regions, texts) and definition-driven recreation in `create_family` (`definition`/`definitionPath`), including template inference, nested/profile families, connectors and type values by name.
- Family definition workflow hardening: bounded extraction with nested-family caching, per-request timeout/cancellation, section and serialized-size caps with truncation reasons/counts, inline definition validation (1.5 MB) and `.json` definition file validation (8 MB), `complete`/`status`/`problemCount`/`warningCount`/`strict` result reporting, locale-independent template lookup with fallback warnings, failure notes instead of silent catches, temporary file cleanup on all paths, and a version-independent sketch-curve filter for Revit 2020-2021. Verified against a 1191-family library on Revit 2022 (details and known family-API limits in `docs/testing.md`).
- Added and extended Revit modeling, documentation, MEP and project-parameter tools: `create_dimensions` (element and reference linear/angular/spot modes), `create_dimension_types`, `create_model_lines`, `create_line_styles`, `create_filled_region_types`, `set_wall_joins`, `create_stairs`/`create_railings`/`configure_railing_type`/`create_stairs_paths`, `rebuild_curtain_grids`/`rebuild_roof_curtain_grids`, `manage_host_types`, `expose_family_parameters`, `manage_project_parameters`, `export_families`, `load_family`, `create_family`, `create_project`, `manage_groups`, `manage_assemblies`, `recreate_group_type_definitions`, `manage_pipe_segments`, `create_pipe_insulations`, `rebuild_piping_systems`, `assign_piping_system_members`, `assign_piping_system_networks`, `fix_legacy_takeoff_fittings`, `align_mep_geometry`, `manage_links` transforms, plus extensions to views, view templates/filters, schedules, sheets, annotations, dimensions, roofs/floors, families and MEP tools. Catalog now has 174 tools in 8 groups.
- Confirmation policy: `AlwaysConfirmed` now also covers file-writing and destructive tools (`create_project`, `create_family`, `export_families`, `fix_legacy_takeoff_fittings`, `manage_project_parameters`, `rebuild_piping_systems`, `rebuild_curtain_grids`, `rebuild_roof_curtain_grids`, `recreate_group_type_definitions`); misleading “always confirmed” wording was removed from tools that can still be auto-approved in “No confirmations” mode.
- Write plans are bound to the document they were prepared for; applying a plan after the active document changed is refused with a clear error (including `close_document`, which now targets the resolved document).
- Safer transactions: body exceptions roll back instead of committing (`orient`/`mirror`/`connect_mep_by_proximity`); `create_stairs` no longer cancels a committed scope and reports the stairs id on late errors; `create_dimensions` reference-mode items use a `TransactionGroup`; `recreate_group_type_definitions` replaces definitions atomically in a `TransactionGroup`; `assign_piping_system_networks` returns skipped boundary components and deletes only empty/component-only stray systems, reporting deleted ids.
- File policy and arguments: `create_family` supports `overwrite` and states overwrites in the plan; `fix_legacy_takeoff_fittings` supports `overwrite` (default false) and states existing-file overwrites; `load_family`/`fix_legacy_takeoff_fittings` expose `overwriteParameterValues` (default false); relative template traversal (`..`, directory separators) is rejected in Core and the plugin; `set_wall_joins` rejects invalid end indices, reports non-walls in `skipped` and supports `dryRun`; `manage_project_parameters` schema/messages match its bind/unbind behavior; `open_document` falls back to the already-open document/open-file path with combined errors.
- Documentation: replaced live-run logs with an anonymized testing summary, smoke-test checklist and known Revit API limitations; updated tool catalog, security notes and transaction/confirmation wording.

## 0.1.0 — 2026-12-16

Initial release of RevitIntelligentChat.

- Revit 2020–2027 add-in (multi-targeted build `net48` / `net8.0-windows` / `net10.0-windows`) based on `NetIntelligentChat.Sources` 0.1.10.
- Dockable chat panel on the right and a "Chat with AI" button on the RevitIntelligentChat tab; fallback separate window.
- Core tool catalog in 8 groups: read, edit, documentation, families, analysis, MEP, links, document and files; Russian localization and system prompt.
- Confirmation cards, "Read-only" / "With confirmation" / "No confirmations" modes, `AlwaysConfirmed` for deletion, cleanup, document operations, file writes and export.
- `sN` datasets for large selections and working with them via `set_view`, `set_transform`, `set_export`.
- All Revit API calls on the UI thread via `ExternalEvent`; write tools use Revit transactions with rollback on errors, warning collection, and result verification. Some tools use more than one transaction or a transaction group (for example multi-step family, MEP and group workflows), so undo may require more than one `Ctrl+Z`.
- File policy for reading families, opening/saving, templates and export; integration with MCP extensions and the EzRag knowledge base ("Add a knowledge base…" setting).
- Compatibility with Newtonsoft.Json 13.0.1–13.0.4 (including versions preloaded by Revit 2023–2027 and third-party add-ins) and `System.Net.Http` 4.0.0.0 for Revit 2020–2024.
- Accounted for Revit 2020–2021 API limitations (ceilings, PDF export), 2024/2025 (`ElementId`, sets, filters, worksets).
- Theme and chat language follow Revit by default ("Same as Revit"): ribbon button and panel title are localized and update when the language changes; the theme follows the Revit theme.
- Live verification notes and known API limitations are in `docs/testing.md`.
