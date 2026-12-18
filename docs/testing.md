# Testing and Verification

## Core Automated Tests

`tests/RevitIntelligentChat.Core.Tests` (xUnit, `net10.0`), **21 tests**, run:

```powershell
dotnet test tests\RevitIntelligentChat.Core.Tests\RevitIntelligentChat.Core.Tests.csproj -c Release
```

Covered:

- tool catalog: 156 unique tool names, non-empty descriptions, valid JSON schemas, group membership, presence of read/write/authoring and inspection tools, correct read/write flags, new options (`get_family_definition` path/includeGeometry/summaryOnly; `overwrite` and `definition`/`definitionPath` for `create_family`, `overwriteParameterValues` for `load_family`/`fix_legacy_takeoff_fittings`, `dryRun` for `set_wall_joins`, connection pairs, routing rules, dimension references, sheet/schedule options, and others);
- confirmation policy: every tool whose description promises “Always confirmed with a card” must be in `RevitTools.AlwaysConfirmed`; file-writing and destructive tools (`create_project`, `create_family`, `export_families`, `fix_legacy_takeoff_fittings`, `manage_project_parameters`, `rebuild_piping_systems`, `rebuild_curtain_grids`, `rebuild_roof_curtain_grids`, `recreate_group_type_definitions`) always request a card even in “No confirmations” mode;
- read-only mode hides and refuses write tools without calling the gateway;
- confirmation card apply, user decline, `dryRun`, `NothingToDo`;
- disabled tool groups; all read tools reach the gateway by name;
- result-set publishing (`sN`), images, dataset expansion for `set_parameters` and bulk write tools;
- file policy authorization (`AuthorizeReadFileAsync`, `AuthorizeWriteFileAsync`, `AuthorizeWriteFolderAsync`), including output paths for `create_family`, `create_project`, `export_families`, `fix_legacy_takeoff_fittings`, `manage_project_parameters`, and rejection of relative template traversal (`..\outside.rft`, `sub/outside.rft`), shared template path policy (`RevitTemplatePaths.IsRooted`/`ContainsTraversalOrSeparator`/`IsUnderRoot`);
- profile and ribbon label localization (`ru`/`en`).

Last run result: **21/21 passed**.

## Build

Verified configurations: all 16 `Release` and `Debug` configurations for Revit 2020 through 2027 (`R20`–`R27`; `net48`, `net8.0-windows`, `net10.0-windows`). The R27 build is pinned to the Revit API package matching the installed Revit 2027 build (`2027.2.0`).

The review fixes in the current branch were verified by compiling all 16 configurations and running the Core test suite. They were **not re-run in a live Revit session**; live verification notes below describe earlier sessions and the API limitations observed there.

## Manual Live Verification Notes

Live sessions were performed on copies of test models; target models were opened detached/read-only and never modified or copied into the working models.

- **Revit 2022 (build 22.0.2.392)**: add-in loading, dockable panel, logging, settings, chat with the configured model, and read/write tool runs on test models. Third-party add-ins preloading Newtonsoft.Json 13.0.3 confirmed binary compatibility with the 13.0.1 compile target.
- **Revit 2020–2024 and 2027**: chat opened and `get_model_info`/read tools verified on each installed version; Revit 2027 was also exercised with a multi-discipline model (views, sheets, schedules, tags, dimensions, family creation, MEP routing/connections, links, PDF export). Revit 2025 crashed on startup on the test machine without add-ins; Revit 2026 was not installed.
- **Document operations**: `open_document` now uses `OpenAndActivateDocument` with a fallback to `OpenDocumentFile` when the document was already open or activation failed. Live runs covered Revit 2022 and 2027, but `close_document` with an active-document switch was not re-verified live in the final review round.
- **Tool groups verified live at least once**: reading/inspection, levels/grids/walls/doors/families/instances, transforms and parameter writes, views/view templates/filters/crop boxes, sheets/schedules/revisions, annotations/text/detail lines/filled regions/dimensions, stairs/railings/stairs paths, curtain grids, project parameters/shared parameters, MEP runs/fittings/connections/insulations/systems/routing, links/imports, export (PNG/PDF/DWG/DXF/IFC/gbXML). Results were verified by re-reading the model (`get_element`, `query_elements`, `list_*`, reopened model checks).

- **Family definition recreation (Revit 2022)**: `get_family_definition` -> `create_family` (definition mode) was exercised against the ADSK family library (`D:\IOExtend-samples\RvtIO\ADSK_?????????`, 1191 `.rfa` files). First a 107-family cross-category sample covering all 75 categories plus rare features passed **107/107**. Then the full library run completed **1191/1191 created, reopened and re-read successfully** (`D:\WorkSpace\ADSKFamilyAnalog\Reports\all_results_final.jsonl`); after targeted fixes the 392 affected families were re-run **392/392 OK** and the remaining ElementId-value cases **9/9 OK** (merged final result: 1191/1191 OK). Advanced targeted checks passed for profile families with unbound circles, 3D selected-path sweeps (hidden helper curves committed in a separate transaction), swept blends with profile symbols, reversed revolution angles/extrusion offsets, nested/profile family depth, connector plane helper faces, and category-parameter placeholder families (doors/windows/entourage/generic annotation).
  Known API limits observed in the full run: legacy filled/masking regions cannot be created in model family documents (`FilledRegion.Create` requires a `FilledRegionType` that model family templates do not expose; 139 -> 47 recreated in annotation templates that carry a type), annotation label text elements (`TextElementType`/Tag Label) have no public creation API (the template placeholder is kept; 953 -> 346 text elements), dimension constraints and groups/arrays are not recreated (no stable family-document creation API for these references), template-inherent elements/text notes/reference planes/dimensions cannot be deleted in a new family document (they are reused/left in place where possible), `size_lookup` formulas cannot be set through `FamilyManager.SetFormula` (their per-type values are preserved; 5183 source formulas), detail curves in 3D families cannot be created (83 warnings), legacy Structural Rebar category (`-2009000`) is rejected by `FamilyCategoryId` from every installed template (40 families recreated as Generic Models), and a few disconnected/multi-loop nested extrusions, curves below Revit tolerance, and geometry joins report per-element problems while the family is still saved. Connectors and nested instances matched the source totals exactly (1660/1660 and 2668/2668).

### Manual Smoke-Test Checklist (Revit 2022+)

Run each group on a scratch copy and check that results report `applied`/created ids without unexpected `problems`, and that reopened model counts match the validated dump:

- views/templates/filters: `create_view`, `set_view_properties`, `manage_view_filters`, `create_schedule`, `modify_schedule`, `place_schedules_on_sheet`, `create_sheets`;
- annotations/dimensions: `create_text_notes`, `create_detail_lines`, `create_filled_regions`, `create_filled_region_types`, `create_line_styles`, `tag_elements`, `manage_revisions`, `create_dimensions` (element, reference linear/angular/spot modes), `create_dimension_types`, `create_model_lines`, `create_family_instances`;
- stairs/railings/curtains: `create_stairs`, `create_railings`, `configure_railing_type`, `create_stairs_paths`, `rebuild_curtain_grids`, `rebuild_roof_curtain_grids`;
- families/project parameters: `create_family` (including `overwrite` refusal/confirmation), `load_family` (with and without `overwriteParameterValues`), `manage_family_types`, `expose_family_parameters`, `manage_project_parameters`, `export_families`;
- walls/links/MEP: `create_walls` with `join=false`, `set_wall_joins` (dryRun, invalid `ends` rejected, non-walls in `skipped`), `manage_links` transforms, `fix_legacy_takeoff_fittings` (existing-file refusal/`overwrite`), `align_mep_geometry`, `rebuild_piping_systems`, `assign_piping_system_members`, `assign_piping_system_networks`, `manage_pipe_segments`, `create_pipe_insulations`.

### Known Revit API Limitations Observed

- Revit 2022 has no public API to create Legend views; DraftingView approximates them. Radial, diameter and arc-length dimensions are only available on `FamilyItemFactory`, not project views.
- Revit 2022 cannot create masking-region filled regions through `FilledRegion.Create` and exposes no formula/percentage setters for schedule calculated fields.
- Workset deletion is available only from Revit 2025 (`DeleteWorksetSettings`).
- Formula-driven family parameters (for example legacy takeoff length/projection) are reported read-only while their values match; BuiltInCategory/parameter values still need verification against the installed Revit API for cross-version builds.
- `StairsPath.Create` rejects Fixed Up Direction types and rejects non-zero up-text offsets while up text is hidden; same-level stairs use a temporary higher level and restore the top level after the edit scope commits.
- Curtain grid line deletion requires the type layout to be set to None first; roof/curtain grid rebuilds report delete failures in `problems`.
- Document warnings posted before a transaction can persist after cleanup; the default transaction warning scope deletes only warnings observed in the current transaction.
- Worksharing/model checks (read-only document, family document, checkout status) are still reported through the underlying Revit exception text; a central pre-write check is a planned follow-up.
- Long-running operations on the UI thread do not yet support cooperative cancellation; `Cancel` stops waiting but the apply finishes at the transaction boundary.

## Cleanup

Temporary diagnostic hooks, `Design\DiagRunner.cs`, `Models\scratch_*.rvt` and temporary copied runners must be removed before finishing a live verification session; `Entry\OpenChatCommand.cs` is restored from the saved original copy.
