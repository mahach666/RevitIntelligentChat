---
title: RevitIntelligentChat
---

# RevitIntelligentChat

AI agent chat inside Autodesk Revit: it sees the active model, searches and reads elements, changes parameters and creates views, sheets, schedules and engineering elements. Every change is confirmed with a card and applied in a single Revit transaction with result verification.

The add-in builds for **Revit 2020–2027** from a single project on top of `NetIntelligentChat.Sources` 0.1.10.

## Documentation

- [Overview and quick start](architecture.md) — architecture, flows, transactions, Newtonsoft.Json and Revit version compatibility.
- [Usage](usage.md) — installation, configuration, access modes, EzRag knowledge base and troubleshooting.
- [Tool catalog](tools.md) — all 112 tools grouped by domain with parameters and descriptions.
- [MCP research](mcp-research.md) — survey of popular Revit MCP servers, NonicaTab PRO analysis and covered gaps.
- [Security](security.md) — threat model and safeguards.
- [Testing](testing.md) — automated checks, live runs and known limitations.

## Downloads

Ready-to-install MSI packages for each supported Revit version are published on the [GitHub Releases page](https://github.com/mahach666/RevitIntelligentChat/releases). The source code is available in the [repository](https://github.com/mahach666/RevitIntelligentChat).
