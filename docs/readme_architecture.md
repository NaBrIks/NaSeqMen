# NaSeqMen Architecture

[Русский](readme_architecture.ru.md)

This guide describes the current V2 self-describing node-flow architecture implemented in `src/`. Historical V1 alpha specifications are archived under [`docs/plans/`](plans/PLAN_20261115_core_alpha-implementation.md).

## Core Principles

- **Universal product, zero hardware lock-in:** Core engine, web editor, and modules never hardcode specific VID/PIDs, channel names, or personal layouts. Devices, tag paths, and bindings live solely in user configuration (`workspace.json`).
- **One tray host instance (`NaSeqMen.Host`, `.NET 11`):** Runs in the Windows system tray and exposes the embedded ASP.NET Core loopback HTTP/SSE API, Model Context Protocol (`/mcp`), Web UI, and `OverlayWindowManager` on `http://127.0.0.1:17980`. `FlowEngine` executes autonomously even with zero UI clients open.
- **No general retained-value store:** Telemetry streams transiently through the graph. Only strictly bounded explicit exceptions exist (in-memory held-modifier snapshot — [`readme_input_state.md`](readme_input_state.md); plugin process presence caches — [`ADR_20261215_plugins_desktop-agent-chat-adapters.md`](adr/ADR_20261215_plugins_desktop-agent-chat-adapters.md); overlay window geometry — [`ADR_20261216_host_overlay-panel-windows.md`](adr/ADR_20261216_host_overlay-panel-windows.md)).

## System Overview

```mermaid
flowchart TB
    Browser["Browser / Desktop Shortcuts (http://127.0.0.1:17980)"] <-->|"HTTP + SSE"| Host
    Overlays["WebView2 Overlay Windows (OverlayWindowManager)"] <-->|"GET /overlay/{nodeId} + /api/events"| Host
    Mcp["External Agents (/mcp)"] <-->|"Streamable HTTP MCP"| Host
    Host["NaSeqMen.Host (Tray + ASP.NET Core .NET 11)"] --> Engine["NaSeqMen.Engine (FlowEngine, NodeRegistry, PluginLoader)"]
    Engine --> Core["NaSeqMen.Core (INode, FlowMessage) + NaTagBus (NuGet)"]
    Engine --> BuiltIn["Built-in Modules (Basic, Controls, Scripting/Roslyn)"]
    Engine --> Plugins["plugins/* (Interception, OBS, Windows, NaFlexDeck, Codex, Antigravity)"]
```

## Self-Describing Graph & `NaTagBus`

- **Self-describing nodes (`INode`, `NodeBase`, `NodeTypeDescriptor`):** Every node publishes typed input/output ports (`PortDefinition`), parameter schemas (`ParameterDefinition`), live widget capabilities, and dynamic option catalogs (`TagDescriptor`).
- **Typed `TagFrame` stream (`NaTagBus`, [`ADR_20261217_core_tag-frames-and-cbor-stream`](adr/ADR_20261217_core_tag-frames-and-cbor-stream.md)):**
  - Wire primitives and the hybrid CBOR codec (`TagFrame`, `TagDescriptor`, `MqttTagPath`, `AudioMeterReading`, `TagFrameCborCodec`) live in the standalone MIT `NaTagBus` library (`.NET` NuGet + `C++17` ESP-IDF/CMake) shared across `NaSeqMen` and embedded controllers.
- **UI-node paradigm (`ADR_20261216_host_overlay-panel-windows`):**
  - Interactive widget nodes (`controls.vu-meter`, `controls.slider`, `controls.button`, `desktop.chat-panel`, `obs.status`, `controls.overlay-panel`) render identically inside canvas nodes, standalone `/overlay/{nodeId}` browser views, CSS Grid composite panels, and native `WebView2` overlay windows sharing a single `CoreWebView2Environment`.

## Module & Plugin Isolation

Built-in nodes (`NaSeqMen.Nodes.Basic`, `NaSeqMen.Nodes.Controls`, `NaSeqMen.Nodes.Scripting`) ship with Core/Host, while external integrations live in standalone `.csproj` assemblies loaded dynamically from `<AppDir>\plugins\<PluginName>\` and `%APPDATA%\NaSeqMen\plugins\` via `PluginLoader` (`AssemblyLoadContext` sharing `NaSeqMen.Core`, `NaTagBus`, and `NaSeqMen.Nodes.Scripting`).
