# Changelog

## Unreleased

- Added and extended Revit modeling, documentation, MEP and project-parameter tools: `create_dimensions` (element and reference linear/angular/spot modes), `create_dimension_types`, `create_model_lines`, `create_line_styles`, `create_filled_region_types`, `set_wall_joins`, `create_stairs`/`create_railings`/`configure_railing_type`/`create_stairs_paths`, `rebuild_curtain_grids`/`rebuild_roof_curtain_grids`, `manage_host_types`, `expose_family_parameters`, `manage_project_parameters`, `export_families`, `load_family`, `create_family`, `create_project`, `manage_groups`, `manage_assemblies`, `recreate_group_type_definitions`, `manage_pipe_segments`, `create_pipe_insulations`, `rebuild_piping_systems`, `assign_piping_system_members`, `assign_piping_system_networks`, `fix_legacy_takeoff_fittings`, `align_mep_geometry`, `manage_links` transforms, plus extensions to views, view templates/filters, schedules, sheets, annotations, dimensions, roofs/floors, families and MEP tools. Catalog now has 155 tools in 8 groups.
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
