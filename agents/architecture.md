# NaSeqMen Current Architecture

> **Authoritative (`STOP`):** Must accurately reflect the implemented V2 codebase in `src/`. See [`readme_architecture.md`](../docs/readme_architecture.md) for the user-facing overview.

## Process & Hosting Model

- **Single runtime host (`NaSeqMen.Host` on `.NET 11`, `net11.0-windows`):** Runs as a Windows system tray application (`TrayHost`) with an embedded Kestrel ASP.NET Core server on `http://127.0.0.1:17980` (`--no-tray`, `--no-browser` supported for headless/CI verification).
- **Single-instance rule:** Production usage runs one tray host instance loading all active workspaces (NaFlexDeck, Codex, Antigravity, OBS, Interception). Development tests use isolated ports/workspaces.
- **Standalone operation:** `FlowEngine` executes graphs without requiring any open browser or WebView2 window.
- **Shared Web UI:** `src/NaSeqMen.Host/wwwroot` serves both the main flow editor (`index.html`) and reusable widget overlays (`overlay.html` via `GET /overlay/{nodeId}`).
- **Multi-window overlays (`OverlayWindowManager`):** Native always-on-top / auto-popup WebView2 windows sharing a single `CoreWebView2Environment` (`%LOCALAPPDATA%\NaSeqMen\WebView2`), keyed by `windowId` in `%LOCALAPPDATA%\NaSeqMen\overlay-window.json` (see `ADR_20261216_host_overlay-panel-windows`). Windows run under `HighDpiMode.PerMonitorV2`, override `OnDpiChanged` to apply Windows `SuggestedRectangle` & DPI-scaled `MinimumSize`, and store per-window `Dpi` alongside bounds so dragging across mismatched displays (e.g. FHD 100% ↔ 4K 175%) preserves visual size; `TrayMiniPanel` rebuilds when opened on a monitor with a different DPI.

## Graph & Messaging Model

- **Self-describing nodes (`INode`, `NodeBase`, `NodeTypeDescriptor`):** Nodes declare ports (`PortDefinition`, `PortDataType`), typed parameters (`ParameterDefinition`), live widget capabilities (`WidgetKind`, views), and runtime port catalogs.
- **Data types & `NaTagBus` package:**
  - Wire primitives (`TagFrame`, `TagEntry`, `TagFieldValue`, `MqttTagPath`, `AudioMeterReading`, `TagAliasTable`, `TagFrameCborCodec`, `TagDescriptor`) live in the standalone `NaTagBus` MIT NuGet package (`PackageReference Include="NaTagBus"` in `NaSeqMen.Core`).
  - `PortDataType.Tags` carries `TagFrame` batches (`TagEntry[1..N]`) with MQTT-compatible hierarchical paths (`<prefix>/<entity>`), `TagIntent` (`State` vs `Command`), `SignalQuality`, `SignalUnit`, SMPTE/ITU-R BS.775 `AudioMeterReading`, and hybrid RFC 8949 binary CBOR encoding for microcontroller bridges.
  - Consumer nodes with an empty `tag` filter bind to `frame.Entries[0]` rather than mixing sources.
- **No general retained-value store:** External telemetry is transient; only explicit exceptions documented in ADRs apply (volatile modifier snapshots in the input module, `DesktopProcessProbe` presence state, `OverlayWindowManager` window layout).
- **Built-in vs external modules:**
  - Built-in (`NaSeqMen.Nodes.Basic`, `NaSeqMen.Nodes.Controls`, `NaSeqMen.Nodes.Scripting` with Roslyn C#).
  - External plugins dynamically loaded from `<AppDir>\plugins\<PluginName>\` and `%APPDATA%\NaSeqMen\plugins\` via `PluginLoader` (`AssemblyLoadContext`, sharing `NaSeqMen.Core`, `NaTagBus`, and `NaSeqMen.Nodes.Scripting`).
- **Workspace storage (`Program.cs`):**
  1. Explicit `NASEQMEN_WORKSPACE` env var.
  2. Repo `local\workspace-v2.json` when running from source (`local/` exists next to `src/`).
  3. `<AppDir>\workspace.json` when `portable.mode` exists next to `NaSeqMen.Host.exe`.
  4. `%APPDATA%\NaSeqMen\workspace.json` otherwise.

## Key Architectural ADRs

- Desktop AI agent chat adapters (presence, PEB auto-paths, `N`/`N-1` SQLite versioning, RDS isolation): [`ADR_20261215_plugins_desktop-agent-chat-adapters`](../docs/adr/ADR_20261215_plugins_desktop-agent-chat-adapters.md)
- UI-node paradigm & multi-window `WebView2` overlays: [`ADR_20261216_host_overlay-panel-windows`](../docs/adr/ADR_20261216_host_overlay-panel-windows.md)
- `TagFrame` hierarchical tag bus & hybrid CBOR stream: [`ADR_20261217_core_tag-frames-and-cbor-stream`](../docs/adr/ADR_20261217_core_tag-frames-and-cbor-stream.md)
