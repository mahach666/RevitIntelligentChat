# Research of Revit MCP Servers and Tool Coverage

## Method

We studied open repositories of popular Revit MCP servers, their tool catalogs and schemas, as well as the official Autodesk Revit Public MCP Server documentation. For each project, we identified: transport (MCP over stdio/HTTP), integration method with Revit (.NET plugin, pyRevit Routes, external bridge), number and composition of tools, and security/confirmation principles. The collected inventories of names and schemas were used when designing the catalog.

Additionally, **NonicaTab PRO 4.8.0.14** (a closed-source product) was decompiled: the installer `NonicaTab-PRO-Installer-v4.8.0.14.exe` was obtained from `nonica.io` (a public link from the payment page) and unpacked with the standard Advanced Installer `/extract` key; the managed assemblies `Core_NonicaTabPRO_Net10.dll`, `Core_NonicaTabPRO_MCP.dll`, and `NonicaPro.dll` were decompiled with `ilspycmd` 9.1; `RevitMCPConnection.exe` is a native executable without managed metadata (analyzed by strings/resources). Details and adopted ideas are in the section below.

**Horizun Pro** and **Autodesk Revit Public MCP Server** could not be downloaded without an account: the Horizun Suite installer is only provided to accounts with a paid plan (`/api/suite/installer` → 401), and Revit 2027 MCP Server is a separate add-on from Autodesk Account (not installed on the system). The public Horizun Community 6.0.0 installer (Inno Setup 6.7) was downloaded; innoextract 1.9 supports Inno Setup only up to 6.0.5, and the Community itself is open source (Apache-2.0) and does not contain the 42 Pro tools. For these two products, only published documentation, schemas, and tool counts were used.

## Source Overview

| Source | Type / License | Tools | What was taken into RevitIntelligentChat |
|---|---|---|---|
| [Autodesk Revit Public MCP Server](https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/revitmcp_tools.html) | Official, technical preview (Read / Write / Experimental) | 39 (`get_active_context`, `query_model`, `get_element_data`, `modify_element_parameters`, `delete_elements`, `move_elements`, `rotate_elements`, `create_section_view`, `create_sheet`, `rename_sheet`, `set_sheet_number`, `create_plan_views`, `get_views`, `get_sheets`, `get_views_on_sheets`, `create_schedule`, `get_schedule_definition`, `modify_schedule_filters/grouping/sorting`, `get_rooms`, `get_room_boundaries`, `tag_elements`, `export_ifc`, `export_gbxml`, `export_views`, `select_elements`, `show_elements`, `open_view`, `get_annotation_include_categories`, `set_annotation_include_categories`, …) | Read/Write separation, context and selection (`get_active_context`), queries (`query_elements`), element card, work with sheets/views/schedules/rooms/tags, IFC/gbXML/PDF/image export, `open_view` not as a separate tool, but via `set_view_properties`/`capture_view` |
| [Horizun Revit MCP (Community)](https://github.com/HorizunGroup/horizun-revit-mcp) | Open Apache-2.0; Pro 6.0.6 — 152 tools (closed-source) | Community: 110 (38 read-only), 573 sub-operations | Idea of strict contracts and re-reading after writing, dry-run/confirmations, model and geometry audit (planimetry, volumes, rooms, finishes), work with sheets/views/dimensions, IFC/exchange, pre-write checks; our catalog includes `get_quantities`, `model_health`, `audit_naming`, `analyze_sheet_layout`, `create_dimensions`, `manage_join`, `set_parameters`/`modify_parameters`, `manage_revisions`, `manage_groups`, `purge_unused` |
| [RevitCortex](https://github.com/LuDattilo/RevitCortex) | Open-source | 288 tool signatures (`tool-schemas.txt`) | Broad coverage of parameters/families/steel/sheets/views/import; selected operations practical for chat: `batch`-like bulk actions via datasets, sheets/views, filters, overrides, families, `manage_view_filters` |
| [BIMproxy](https://github.com/bimproxy/bimproxy-mcp) | Open-source | 154 tools: 64 Read, 78 Write, 7 View, 4 Destructive, 1 Script | Single JSON envelope, Risk-level separation, version schema, `run_tool`/`describe_tool`; in our chat — `problems`/`warnings`, `AlwaysConfirmed` for destructive, access groups, strict `read-only` checks |
| [bimwright rvt-mcp](https://github.com/bimwright/bimwright-rvt-mcp) | Open-source | 263 built-in tools in 24 toolsets (66 by default, 106 read-only) | Command profiles/toolsets, `change_element_type`, `create_*`, `tag_elements`, schedules, views, families, MEP analysis and clashes; idea of `toolsets` → 8 tool groups in settings |
| [Revit Model MCP](https://github.com/sharafutdinovdi/revit-model-mcp) | Open-source | 94 tools by default | Two-step confirm-token, read-only mode and toolset restrictions; in NetIntelligentChat this is replaced by confirmation cards and access modes; added audit and analysis similar to model-audit |
| [revit-mcp (Delures)](https://github.com/Delures/revit-mcp) | Open-source C#, Revit 2019–2027 | Set of C# tools + arbitrary C# script | Support for 2019–2027, built-in agent panel, clash detection, element creation; ours — multi-version build 2020–2027 without arbitrary code execution (safer for the model) |
| [Demolinator revit-mcp-server](https://github.com/Demolinator/revit-mcp-server) | Open-source, pyRevit Routes | 48 | Ideas for MEP/analysis/documentation/saving; our layer works without pyRevit and external HTTP ports, inside the Revit process |
| [mcp-servers-for-revit (Python)](https://github.com/mcp-servers-for-revit/mcp-server-for-revit-python) | Open-source, pyRevit Routes | 20 | Local binding, confirmation of modifying requests, loopback only; ours — NetIntelligentChat card confirmations and file policy |
| [Oakplank RevitMCP](https://github.com/oakplank/RevitMCP) | Open-source C# add-in | Read/edit/visualization tools | Standalone C# plugin and local bridge without background services; ours — a single plugin and built-in chat |
| [Nonica AI Connector for Revit](https://github.com/NonicaTeam/AI-Connector-for-Revit) | Closed-source, NonicaTab PRO 4.8.0.14 | 65 tools in the Revit part (`ExtEventWithResponse.cs`) + server-side report/wrapper tools | Decompiled; ideas taken and implemented: `select_elements`, `get_material_layers`, `inspect_view_graphics`, `copy_view_filters`, `isolate_elements`, `create_room_elevations`; see the "NonicaTab PRO Decompilation" section |
| PilotIntelligentChat / NetIntelligentChat / EzRag | Open Apache-2.0 | Shared chat, MCP extensions, RAG server | Foundation of the interface, agent, settings, confirmations, datasets, MCP client, and knowledge base |

## NonicaTab PRO 4.8.0.14 Decompilation

What was found in the closed-source product (analysis results are stored locally outside the project repository):

- **Revit tools (65 handlers)** in `Core_NonicaTabPRO_Net10.DYNrunner.ExtEventWithResponse.select_and_call_tool`: reading context/view/selection/categories/elements/parameters/families/materials/geometry/warnings/worksets/filters/overrides/sheets/schedules, writing parameters/move/rotate/copy/delete/isolate/selection/overrides/filters/revisions, creating levels/grids/views/sheets/schedules/tags/text/sections/room views, PDF and CAD export. The MCP host additionally has server-side report tools (`show_report`, `save_report`, `get_report_spec`) and wrappers (`create_tools_invoker`, `create_tool_names_explorer`, `create_tool_arguments_explorer`).
- **`start_read_workflow`** — a chain of read calls in one MCP call: steps with `tool`, `args`, `id`, `return`; references `$stepN`/`$id` to results of previous steps; substitution of ID sets (subsets); skipping dependent steps on error/empty result; compact `Summary`/`Describe` and output trimming; model instruction "chain the next get_* calls in start_read_workflow". A very strong idea for saving tokens and rounds.
- **Subset IDs** — read results store ID sets under negative session IDs (`<= -9000000`) that can be passed instead of long lists; subsets live in memory until Revit closes.
- **TOON** (`ToonWriter`/`ToonReader`) — a compact tabular text format (analogous to Token-Oriented Object Notation) to reduce the cost of tool responses; used together with `start_read_workflow`.
- **Link document** — `get_document_switched` switches the working context to a linked document via `RevitLinkInstance`; writing to a linked document is prohibited. Allows reading a link model without manual export.
- **Graphics and filters** — four read tools: element/category overrides on a view (accounting for the view template and `NonControlledTemplateParameterIds`), ordered applied filters (`ParameterFilterElement` and `SelectionFilterElement`), filter overrides/visibility/enabled state, `PassesFilter` check for a list of elements; `set_copy_view_filters` copies filters with overrides between views.
- **Room views** — `create_room_elevationviews`: for a room, an elevation marker is created, North/West/South/East views named after the room, with scale, a check that the point is inside the room (boundary traversal for a non-convex/offset room), selection of a marker type with `MaximumViewCount == 4`, and CropBox extended to the room height.
- **Geometry and structures** — `get_boundary_lines` (Room/Floor/Wall outlines, including Solid edges for non-curtain walls), `get_material_layers_from_types` (CompoundStructure layers: material, thickness, function), `get_size_in_mb_of_families` (temporary family save via `EditFamily/SaveAs` and measuring the `.rfa` size).
- **Additional properties and parameters** — access to .NET element properties via reflection (`get_all_additional_properties_from_elementid`, `get_additional_properties_for_all_elementids`, `set_additional_property_for_all_elements`), bulk parameter comparisons (`get_parameters_values_for_element_ids` with `compareOperator`/`compareValues`), per-element `SubTransaction` writes, re-reading and grouping `IdsPerValue`/`IdsValueReadOnly`/`IdsValueNotChanged` (unlike a simple "applied", unchanged values are explicitly listed).
- **UI tools** — element selection (`set_user_selection_in_revit`, link support via `Reference.CreateLinkReference`) and temporary isolation (`IsolateElementsTemporary`, reset `DisableTemporaryViewMode`).
- **Other** — `create_referenceplanes`, creating legends/drafting views, reports with an HTML viewer (`ui/report-viewer.html`), automatic setup of Claude Desktop/Cursor/VS Code (`.mcp.json`, `settings.local.json`), a license flag to disable editing tools (`message_editing_tools`).

### What of This Was Implemented in RevitIntelligentChat

6 tools were added, replicating the most useful Nonica capabilities within the NetIntelligentChat architecture:

- `select_elements` (read) — selecting elements in the Revit window and clearing the selection.
- `get_material_layers` (read) — layers of compound structures (sN table).
- `inspect_view_graphics` (read) — view template, category/element/filter overrides, ordered filters, filter pass check; in 2021+ versions `GetOrderedFilters`/`GetIsFilterEnabled` are used, in 2020 — `GetFilters` and the `enabled=true` flag.
- `copy_view_filters` (write) — copying view filters with overrides, visibility, and enabled state.
- `isolate_elements` (write) — temporary isolation/reset (`TemporaryHideIsolate`).
- `create_room_elevations` (write) — interior room elevations in 4 directions; unlike Nonica, it does not depend on the presence of a marker type with `MaximumViewCount == 4`: for each direction, a separate marker with index 0 is created, rotated around Z (verified on a template where the only marker type has `MaximumViewCount == 1`).

Not ported (yet): `start_read_workflow` and subsets (partially covered by `datasets`), TOON, switching to a linked document, reflection access to arbitrary .NET properties (potentially unstable and unsafe), HTML reports and `EditFamily` family size measurement, `create_referenceplanes`.

## Gaps Closed in Our Catalog

The analysis showed that popular MCP servers are strong in different areas but often leave gaps:

1. **Geometry and units** — many return feet/inches or raw API values. In RevitIntelligentChat, the tool boundary is in **mm**, areas in **m²**, volumes in **m³**, angles in degrees; parameters are written in project display units.
2. **Localization and dependence on Revit language** — parameter resolution by `BuiltInParameter`, shared parameter GUID, and aliases; categories — by `OST_*`, English and localized names; prompt and UI in Russian/English.
3. **Bulk operations** — instead of thousands of elements in context, `sN` datasets with `set_view`/`set_transform`/`set_export` are used; write tools accept `set` as the element source.
4. **Model delivery and documentation** — added creation/duplication of sheets and schedules, sheet layout analysis, view templates, filters, graphics overrides, color by parameter, tags, dimensions, notes, revisions, viewports, alignment.
5. **Quality checks** — `model_health`, `audit_families`, `audit_naming`, `find_duplicates`, `find_untagged`, `parameter_fill_check`, `clash_detection`, `get_quantities`, `analyze_sheet_layout`, `model_statistics`.
6. **MEP and coordination** — reading systems and connectors, network analysis, finding MEP issues, creating ducts/pipes/trays, connecting, spaces; Revit/CAD links, shared coordinates, import cleanup.
7. **Document and files** — open/save/synchronize, export PDF/DWG/DXF/IFC/gbXML/images (version-aware), purge unused, worksets (RFC/deletion from 2025).
8. **Security and predictability** — NetIntelligentChat modes, confirmation cards with specific rows, `AlwaysConfirmed` for destructive and file operations, transactional apply with rollback/verification (multi-step tools may use several transactions), collecting `warnings`, re-reading the result, file policy, no arbitrary code/Python execution (unlike Horizun `execute_python` and Delures code execution).
9. **2020–2027 compatibility** — conditional compilation and workarounds for known API limitations (Room/SpatialElement, `Floor.Create`/`Ceiling.Create`, `IndependentTag`, PDF export, ParameterFilterRuleFactory, ElementId API, Newtonsoft.Json 13.0.1–13.0.3).

## Final Catalog

156 tools in 8 groups (full list - [tools.md](tools.md)):

- `read` - context, model, elements, parameters, categories, levels, grids, views, templates, sheets, schedules, materials, rooms/areas/spaces, warnings, worksets, phases, project, keynotes, revisions, view capture, element selection, compound structure layers.
- `edit` - parameters, modification, transformations, deletion, type change, creation of levels/grids/walls/floors/ceilings/roofs/rooms/families/materials/groups/joins, material assignment, phases.
- `documentation` - views, duplication, templates, view properties and crop boxes, visibility, filters, graphics inspection, filter copying, overrides, coloring, temporary isolation, tags, notes, lines, regions, dimensions, room views, revisions, sheets, viewports, view and schedule placement, schedules and schedule formatting.
- `families` - list, card, load, create family, types, audit.
- `analysis` - statistics, health, parameter fill, duplicates, naming, untagged elements, quantities, clashes, geometry, distances, sheet analysis.
- `mep` - systems, connectors, network analysis, issues, run creation, connection, routing preferences view/edit (rules, criteria, preferred junction, type duplication), spaces.
- `links` - link list, link management, shared coordinates, CAD import deletion.
- `documents` - create project, project information, open, save, save as, close, synchronize, export, purge, worksets.

## Sources

- Autodesk Revit Public MCP Server — Tools and Language Support: https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/revitmcp_tools.html
- HorizunGroup/horizun-revit-mcp: https://github.com/HorizunGroup/horizun-revit-mcp (`docs/TOOLS.md`, `README.md`)
- LuDattilo/RevitCortex: https://github.com/LuDattilo/RevitCortex (`tool-schemas.txt`)
- bimproxy-mcp: https://github.com/bimproxy/bimproxy-mcp (`docs/tools.md`)
- bimwright/rvt-mcp: https://github.com/bimwright/bimwright-rvt-mcp (`docs/tools.md`)
- sharafutdinovdi/revit-model-mcp: https://github.com/sharafutdinovdi/revit-model-mcp (`docs/tools.md`, `tool-manifest.json`)
- Delures/revit-mcp: https://github.com/Delures/revit-mcp
- Demolinator/revit-mcp-server: https://github.com/Demolinator/revit-mcp-server
- mcp-servers-for-revit: https://github.com/mcp-servers-for-revit
- oakplank/RevitMCP: https://github.com/oakplank/RevitMCP
- NonicaTeam/AI-Connector-for-Revit: https://github.com/NonicaTeam/AI-Connector-for-Revit (README, `.mcpb`, public documentation); NonicaTab PRO 4.8.0.14 installer: `https://nonica.io/pro_download_web` (redirect to `wp-content/uploads/2026/11/NonicaTab-PRO-Installer-v4.8.0.14.exe`), decompiled assemblies are stored locally outside the project repository
- PilotOpenTools/PilotIntelligentChat, NetIntelligentChat, EzRag: https://github.com/PilotOpenTools/PilotIntelligentChat, https://github.com/mahach666/NetIntelligentChat, https://github.com/mahach666/EzRag
