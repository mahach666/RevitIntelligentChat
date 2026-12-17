# Testing and Verification

## Core Automated Tests

Run the Core tests (xUnit, `net10.0`):

```powershell
dotnet test tests\RevitIntelligentChat.Core.Tests\RevitIntelligentChat.Core.Tests.csproj -c Release
```

Covered:

- tool catalog: unique names, non-empty descriptions, valid JSON schemas, group membership and read/write classification;
- Read-only mode: hiding write tools and refusing without calling the gateway;
- confirmation card → apply, user decline (`Declined`), `dryRun`, `NothingToDo`;
- `AlwaysConfirmed` tools are confirmed even in No confirmations mode;
- disabled tool group;
- all read tools reaching the gateway by name;
- dataset publishing (`sN`), images, dataset expansion for `set_parameters` and bulk write tools;
- file policy checks (`AuthorizeReadFileAsync`/`AuthorizeWriteFileAsync`/`AuthorizeWriteFolderAsync`);
- geometry rules for annotation placement and MEP network size comparisons, plus gateway routing of dry runs and read-only audits;
- family file creation requires file access and a confirmation card even in No confirmations mode;
- profile and ribbon label localization (`RevitUiText.ChatTitle`/`ButtonToolTip`/`ButtonDescription`, `RevitProfile.Create(language)` title for `ru`/`en`).

Last run result: **29/29 passed**.

## Additional verification in Revit 2022

The new build was loaded into the running Revit process for direct gateway tests. Temporary geometry and views were created inside a transaction group that was rolled back. Face listing, painting and removing paint were verified by reading the face state. View graphics tests verified preservation of an existing halftone and transparency, and explicit reset.

A temporary plan was cropped to specified model coordinates; changing its view range exposed the expected test ducts and fitting; schedules were placed on a temporary sheet and the layout check detected overlapping schedules. Moving a schedule and placing an air terminal at an explicit 3D elevation were verified. Round ducts were created with their requested diameter; elbows, transitions, unions and tees were created and connected on temporary ducts. These Revit test transactions were rolled back.

The family editor gateway copied a loaded family, preserved its 12 shared parameter GUIDs, and built a 12-type diffuser RFA. In the family editor, each type was checked for panel size, physical collar diameter, nominal connector diameter, and movement of the panel by 12 mm. The saved RFA was then loaded into a separate test project, where all 12 types connected directly to round supply ducts. This exercised the gateway and the Revit API.

Exports produced PDF, DWG, DXF, PNG, DWF, DWFX, SAT, FBX, NWC, STL and IFC files in temporary folders. Export return values and primary file detection were checked, including an NWC failure that produced only a log. The current model had no DGN setup and no compatible energy analysis model, so DGN and gbXML reached Revit's failure path but were not successfully exported. OBJ and STEP require newer Revit versions and were compiled but not exercised in a live process. Export files are outside the rolled-back transaction.

## Build

Verified configurations:

- `Release R20`, `R21`, `R22`, `R23`, `R24`, `R25`, `R26`, and `R27` all compiled. The R27 build emits two existing `SYSLIB0014` warnings from `NetIntelligentChat.Sources`.
- Earlier Debug builds for R20 through R25 and R27 were deployed to `%APPDATA%\Autodesk\Revit\Addins\<year>` for live checks.
- For `R27`, the `Nice3point.Revit.Api.RevitAPI`/`RevitAPIUI` package is pinned to `2027.2.0` (matching the installed Revit 2027.2): after that, the warning `Assembly version conflict ... RevitAPI 27.4.0.0 vs preloaded 27.2.0.0` disappeared from the Revit 2027 journal, which had occurred when building against `2027.4.0`.

## Live Run in Revit 2022

Environment: Windows, Revit 2022 build `22.0.2.392`, a copy of the test model `test_angled_wall.rvt` in `%LOCALAPPDATA%\Temp\opencode\ric-test\`. In the Revit process, the third-party add-in `AnlaxDev` loaded Newtonsoft.Json 13.0.3 (assembly identity `13.0.0.0`), which confirmed that the build works against 13.0.1.

Verified manually and via UI Automation:

- add-in load, appearance of the "RevitIntelligentChat" tab/panel and the "Chat with AI" button;
- opening the dockable panel, displaying the chat, writing `host-started` to `logs\chat-YYYYMMDD.log`, creating the `%LOCALAPPDATA%\RevitIntelligentChat` directory;
- a temporary diagnostic run of tools through `RevitGateway` (removed from the repository after verification) on a copy of the model;
- final build without the diagnostic hook: the chat panel opens, the log contains `host-started`, and `startup-failure.txt` is not created.

### What Passed in the Live Run

Reading (real calls, no errors): `get_model_info`, `get_active_context`, `list_documents`, `list_categories`, `list_levels`, `list_grids`, `list_views`, `list_view_templates`, `list_sheets` (with and without `includeContent`), `list_schedules`, `list_materials`, `list_rooms` (room/area/space), `list_links`, `shared_coordinates`, `list_view_filters`, `list_phases`, `get_project_info`, `list_keynotes`, `list_warnings`, `list_worksets` (not workshared — correct message), `list_revisions`, `list_families`, `get_family_details`, `model_statistics`, `model_health`, `audit_families`, `audit_naming`, `analyze_sheet_layout`, `find_untagged`, `find_duplicates`, `get_quantities`, `list_mep_systems`, `find_mep_issues`, `list_schedulable_fields`, `query_elements`, `get_element`, `get_element_relations`, `get_geometry`, `get_parameters`, `parameter_fill_check`, `clash_detection`, `capture_view`, `get_room_boundaries`, `get_sheet_content`, `get_schedule_definition`, `get_schedule_data`.

Writing (real applications on a copy of the model): `create_levels`, `create_grids`, `create_walls`, `set_parameters`, `modify_parameters`, `transform_elements`, `set_element_phase`, `create_material`, `load_family` (column family, wall tag, title block), `create_family_instances`, `manage_family_types` (duplicate/rename), `change_element_type`, `create_dimensions`, `create_floors`, `create_ceilings`, `create_rooms`, `create_spaces`, `tag_elements` (walls and rooms), `create_text_notes`, `create_detail_lines`, `set_view_properties`, `override_graphics`, `color_by_parameter`, `create_filled_regions`, `create_view_template`, `apply_view_template` (apply/remove), `duplicate_view`, `manage_view_visibility` (hide/show categories), `manage_view_filters` (create/remove/delete), `create_view` (Section), `manage_revisions` (create/add_to_sheets), `create_sheets`, `update_sheets`, `place_views_on_sheet`, `align_viewports`, `duplicate_sheets`, `create_schedule`, `modify_schedule`, `duplicate_schedule`, `delete_schedule`, `manage_groups` (create/ungroup), `delete_cad_imports` (correct "nothing to delete"), `delete_elements`, `purge_unused`, `export_document` (PNG and PDF), `manage_join` (correct handling of a Revit refusal for non-contacting walls).

Expected refusals (verified as clear messages, not as hidden failures): `assign_material` for walls and columns (material is set by layers/family, the `MATERIAL_ID_PARAM` parameter is read-only), `get_mep_connectors` without `elementIds`.

### Defects Found and Fixed During the Live Run

- **Newtonsoft.Json 13.0.4 vs 13.0.1–13.0.3**: `MissingMethodException` on `JToken.ToString(Formatting)` due to preloaded 13.0.3. Switched to compiling against 13.0.1 and a compatibility extension `NewtonsoftCompat.cs`.
- `list_views`: `InvalidOperationException` for views without a discipline — access to `Discipline`/`Scale`/`DetailLevel` is wrapped in safe helpers.
- `list_rooms`, `get_model_info`: `OfClass(typeof(Room))` throws — switched to `OfClass(typeof(SpatialElement))` + LINQ and `OfCategory(OST_Rooms)`.
- `tag_elements`: `OfClass(typeof(RoomTagType))` threw and rolled back the transaction; rooms are tagged via `NewRoomTag`, and the type is changed with `ChangeTypeId`. Collecting tags on the view was switched to `SpatialElementTag`.
- `create_material`: `JValue(null)` was cast to `int` — nullable fields are added to the payload only when a value exists, and `JTokenType.Null` is checked during apply.
- `create_dimensions`: a face with a normal parallel to the plan plane was selected, causing references to become invalid on regeneration; now long vertical faces are selected via `Options.View`, and the dimension line is offset perpendicular to the direction between elements. After the fix, `set_view_properties` (changing scale/detail level/crop) passes when a dimension is present.
- `purge_unused`: batch `doc.Delete` failed on one undeletable type; deletion is now done one by one with `problems` and `deletedIds`.
- `create_walls`: the default type was chosen alphabetically and turned out to be a curtain wall; now `WallKind.Basic` is used by default.
- `place_views_on_sheet`: different calls placed views in the same cell; the starting slot now accounts for already placed viewports.
- `duplicate_sheets` / `create_sheets`: conflict of sheet number with Revit auto-numbering and copying of built-in sheet parameters (`SHEET_NUMBER`, etc.) from the title block; built-in parameters are not copied, the same number is not assigned repeatedly, and internal schedules (revisions/keynotes) are not transferred.
- `change_element_type`: `Element.ChangeTypeId` returns `InvalidElementId` both on success and on failure; the result is verified by re-reading the type; the family target type is activated.
- `get_element_relations`: `GetDependentElements` included the element itself — excluded.

### Live Run of Tools Based on the NonicaTab PRO Decompilation

On a copy of `test_angled_wall.rvt` (Revit 2022), via a temporary diagnostic run (removed from the repository after verification), the following were performed:

- `get_material_layers` — wall layer row (type 1850, layer 0, `Structure`, thickness 200 mm);
- `select_elements` — 2 elements selected, then the selection was cleared (`cleared=true`), state confirmed via `get_active_context`;
- `inspect_view_graphics` — overrides for the `Walls` category and elements, lists of filters and their overrides (the `filterTest`/`PassesFilter` branch was not requested in the live run);
- `copy_view_filters` — a filter with an override (`#22AA88`, transparency 25, halftone) was copied to a duplicated view (`added=1`), presence verified via `inspect_view_graphics`;
- `isolate_elements` — temporary isolation and reset;
- `create_room_elevations` — 4 room elevation views `North`, `West`, `South`, `East` were created with room-based names (after the fix: in the original template, the only elevation marker type has `MaximumViewCount == 1`, so indices 1–3 were rejected; now, for each direction, a separate marker with index 0 is created, rotated around Z, and its `CreateElevation` is called with index 0).

### End-to-End Chat via OpenCode Go

Provider `OpenCode Go` (`https://opencode.ai/zen/go/v1`), key stored in `%LOCALAPPDATA%\RevitIntelligentChat\settings.json` in `protected:<DPAPI>` format; model — only `deepseek-v4.1-flash` (`DeepSeek V4.1 Flash 1214`), and only this model is specified in `Models` and `LastModel`/`ModelId`.

In Revit 2022, on a copy of `test_angled_wall.rvt`, chat was opened via UI Automation and the request was sent: "Briefly: what model is open? Call the get_model_info tool and state the file name and the Revit version." Per `logs\chat-YYYYMMDD.log`: round 1 — `model-request` with `deepseek-v4.1-flash`, `toolCalls=1`, `finish=tool_calls`; then `tool-call get_model_info` (`error=false`); round 2 — `model-request` with `answerChars=277`, `finish=stop`. The model called the tool and returned an answer.

### Live Runs on Other Revit Versions

The same model and the same end-to-end chat verified the installed versions (Debug builds deployed to `%APPDATA%\Autodesk\Revit\Addins\<year>`):

| Revit | Build | Model | Result |
|---|---|---|---|
| 2020 | 20.2.1.1 (`net48`) | `Test_2020.rvt` | chat opened, `get_model_info` (`error=false`), answer `answerChars=399` |
| 2021 | 21.1.21.45 (`net48`) | `Test_2020.rvt` | chat opened, `get_model_info` (`error=false`), answer `answerChars=326` |
| 2022 | 22.0.2.392 (`net48`) | `test_angled_wall.rvt` | two runs, answers `answerChars=277` and `352` |
| 2023 | 23.1.10.4 (`net48`) | `test_angled_wall.rvt` | chat opened, `get_model_info` (`error=false`), answer `answerChars=376` |
| 2024 | 24.1.10.25 (`net48`) | `test_angled_wall.rvt` | chat opened, `get_model_info` (`error=false`), answer `answerChars=322` |
| 2027 | 27.2.0.39 (`net10.0-windows`) | `test_angled_wall.rvt` | chat opened; `get_model_info` (`error=false`, `answerChars=328`); then in the same chat the agent called `get_active_context`, `list_levels`, `list_views`, `inspect_view_graphics`, `query_elements` — all `error=false`, answer `answerChars=1174` |

Environment specifics:
- **Revit 2025** (`25.1.0.44`) is installed but crashes on startup on this machine (`ExceptionCode=0xe06d7363` after `loadAllDB`, journal `journal.0720.txt`) even with a completely cleaned user add-ins folder and without `RevitIntelligentChat` — this is a base installation issue, not the add-in; a live run on 2025 was not performed.
- **Revit 2026** is not installed: `C:\Program Files\Autodesk\Revit 2026` and registry entries are absent (only a leftover `%APPDATA%\Autodesk\Revit\Addins\2026` folder from other add-ins exists). The `Release R26` build compiles, but a live run on 2026 is impossible. The `net8.0-windows` target (R25/R26) was not verified live on this machine due to the 2025 crash.
- On Revit 2027, the ribbon panel is visible (screenshot), but UI Automation does not expose `RibbonPanel` child buttons, so in the test script the "Chat with AI" button was clicked by panel coordinates after activating the window.

### Default Theme and Language (Same as Revit)

- **Revit 2027** (27.2.0.39), launched with `/language ENU`, settings `Language=auto`, `Theme=auto`: the journal shows `language {setting:"auto", host:"en-US", system:"en-US", used:"en"}`, `host-theme {dark:true}`; the dockable panel title is `Chat with AI`; the chat UI is dark and English (panel screenshot: "Reasoning").
- **Revit 2022** (22.0.2.392), launched with `/language RUS`, settings `auto`: `language {setting:"auto", host:"ru-RU", system:"ru-RU", used:"ru"}`, `host-theme {dark:false}`; the ribbon button is "Chat with AI" (UI Automation), the chat UI is light (panel screenshot), although the Windows theme is dark (`AppsUseLightTheme=0`) — the theme follows Revit, not Windows.
- **Revit 2022**, launched with `/language ENU`, saved `Language=ru`: after opening the chat, the ribbon button became "Chat with AI" (`RevitChatHost.ApplyLanguage` after host build and `Loc.Changed`); the dockable panel title remains the one registered at startup (`Chat with AI`), because Revit does not allow renaming an already registered panel.
- A `host-theme` line (`{dark: true|false}`) was added to the journal — the result of `RevitTheme.PrefersDark()`.

## What Was Not Tested

- Connecting live EzRag and running `get_rules` in Revit (verified against NetIntelligentChat documentation; the EzRag server was not started).
- Live run on Revit 2025 (crashes on startup without add-ins) and Revit 2026 (not installed); the `net8.0-windows` target was verified only by compilation.
- Work with workshared models (`sync_with_central`, `manage_worksets`), links (`manage_links`), MEP creation (`create_mep_runs`, `connect_mep_elements`), structural members (`create_structural_members`), document operations (`open_document`, `save_document`, `save_document_as`, `close_document`), and the success scenario of `assign_material`/`manage_join`.
- Individual branches: `manage_revisions` remove_from_sheets, `manage_family_types` delete, `manage_view_filters` apply, `manage_view_visibility` by elements/worksets/filters, other `create_view` types, `create_floors` with openings, `manage_join` for intersecting elements.
- Closed-source products: NonicaTab PRO 4.8.0.14 downloaded and decompiled (see [mcp-research.md](mcp-research.md)); Horizun Pro 6.0.6/6.0.7 and Autodesk Revit Public MCP Server were not obtained — the Horizun Suite installer requires a paid account (`/api/suite/installer` → 401), and the Autodesk MCP is an add-on from Autodesk Account (not installed on the system). The public Horizun Community 6.0.0 (Inno Setup 6.7) was downloaded but not unpacked: innoextract 1.9 supports Inno Setup only up to 6.0.5, and the Community source is open and does not contain the Pro tools.
