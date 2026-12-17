# Changelog

## Unreleased

- Create, inspect, and edit RFA files from the family editor. Batch types, parameters, formulas, extrusions, and round duct connectors in one transaction.
- Set view crops and plan ranges, arrange annotations and leaders, and place or move schedules and viewports. Sheet checks now include schedule overlaps.
- List MEP run types, place fittings and takeoffs, audit network sizes and connections, and create spaces from linked rooms. Round ducts support an explicit diameter.
- Inspect and paint individual faces. Graphic overrides preserve values that are omitted.
- Select saved CAD export setups and export to additional CAD and 3D formats where supported by Revit.

## 0.1.0 — 2026-12-16

Initial release of RevitIntelligentChat.

- Revit 2020–2027 add-in (multi-targeted build `net48` / `net8.0-windows` / `net10.0-windows`) based on `NetIntelligentChat.Sources` 0.1.10.
- Dockable chat panel on the right and a "Chat with AI" button on the RevitIntelligentChat tab; fallback separate window.
- 112 tools in 8 groups: read, edit, documentation, families, analysis, MEP, links, document and files; Russian localization and system prompt.
- Confirmation cards, "Read-only" / "With confirmation" / "No confirmations" modes, `AlwaysConfirmed` for deletion, cleanup, document operations, and export.
- `sN` datasets for large selections and working with them via `set_view`, `set_transform`, `set_export`.
- All Revit API calls on the UI thread via `ExternalEvent`; one transaction per change with rollback on errors, warning collection, and result verification.
- File policy for reading families, opening/saving, and export; integration with MCP extensions and the EzRag knowledge base ("Add a knowledge base…" setting).
- Compatibility with Newtonsoft.Json 13.0.1–13.0.4 (including versions preloaded by Revit 2023–2027 and third-party add-ins) and `System.Net.Http` 4.0.0.0 for Revit 2020–2024.
- Accounted for Revit 2020–2021 API limitations (ceilings, PDF export), 2024/2025 (`ElementId`, sets, filters, worksets).
- Theme and chat language follow Revit by default ("Same as Revit"): `HostTheme` takes the Revit 2024+ theme (`UIThemeManager.CurrentTheme`; light in 2020–2023), `HostLanguage` uses `Application.Language`; the ribbon button and panel title are localized ("Chat with AI") and update when the language changes, and the theme updates when the Revit theme changes.
- 17 Core unit tests; live verification on Revit 2022: opening chat, reading the model, creating and modifying elements, views, sheets, schedules, PNG/PDF export.
- Based on the decompilation of NonicaTab PRO 4.8.0.14, added tools `select_elements`, `get_material_layers`, `inspect_view_graphics`, `copy_view_filters`, `isolate_elements`, `create_room_elevations`; verified by a live run in Revit 2022.
- Verified end-to-end chat via OpenCode Go with the `deepseek-v4.1-flash` model (DeepSeek V4.1 Flash 1214): a real `get_model_info` call by the agent and a model response; live runs were performed on Revit 2020, 2021, 2022, 2023, 2024, and 2027 (on 2027 also called `get_active_context`, `list_levels`, `list_views`, `inspect_view_graphics`, `query_elements`). Revit 2025 on the test machine crashes on startup without add-ins, Revit 2026 is not installed; the R27 build was switched to API package `2027.2.0`.
