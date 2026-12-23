# Changelog

## 0.2.0

Major feature release introducing floating WebView2 overlays, the **`NaTagBus`** tag bus with bidirectional OBS v5 sync, desktop AI chat integration (including the universal **`desktop.chat-agent`** protocol), **`NaFlexDeck`** connection hardening, and a unified canonical workspace path.

### What's Changed

- **Floating WebView2 Overlays & Tray Mini-Panel (`NaSeqMen.Host` / `NaSeqMen.Nodes.Controls`):**
  - Added multi-window `Overlay Panel` (`controls.overlay-panel`) with URI view parameters, editable CSS Grid layout (teardrop gap insert pins, outer empty-track delete, Chrome-style track editor supporting all standard CSS units), and `PerMonitorV2` DPI scaling.
  - Updated the system tray icon to open the editor on double-click and show a hover-stable visual mini-panel on single-click with bring-to-front + ON/OFF switches.
  - Added square non-event `PortDataType.Ui` sockets (`__ui`), separated topbar global settings, and added a draggable corner-snapping canvas zoom HUD.
- **`NaTagBus` & Bidirectional OBS v5 Sync (`NaSeqMen.Core` / `NaSeqMen.Nodes.Obs` / `NaSeqMen.Nodes.Controls`):**
  - Switched `NaSeqMen.Core` to the standalone `NaTagBus` package with hierarchical MQTT-style tags and hybrid CBOR codec (`TagFrame`).
  - Wired bidirectional OBS Studio v5 synchronization across `Virtual Slider`, `Virtual Button`, and a 3-zone dB `VU Meter` with a target setpoint port, outside pointer, and universal source autocomplete.
- **Desktop AI Chat Ecosystem (`NaSeqMen.Nodes.Codex` / `NaSeqMen.Nodes.Antigravity`):**
  - Added proactive process presence detection, N/N-1 SQLite schema versioning, Unity-style hot-reloadable C# `rulesScript`, and MCP configuration tools for `Codex Chats` and `Antigravity Chats`.
  - Added the universal **`External Chat Agent`** node (`desktop.chat-agent`, `schemaVersion: 1`) over WebSocket/HTTP with optional `runtime.json` discovery, Bearer auth, `?activeOnly=true`, `open`/`stop` commands, and dynamic multi-source support across `Desktop Chat Inbox`, `Chat Panel Monitor`, and the web widget.
  - Added the virtual **`Chat Panel Monitor`** (`desktop.chat-panel`) widget for live 4-state chat tracking alongside hardware decks.
- **`NaFlexDeck` Panel Reliability (`NaSeqMen.Nodes.NaFlexDeck` / `NaSeqMen.Host`):**
  - Renamed `NaSDeck` references to `NaFlexDeck`.
  - Added WebSocket `KeepAliveInterval = 15s` / `KeepAliveTimeout = 10s`, graceful `CloseOutputAsync` before `Abort()`, `POST /api/host/shutdown`, `maxNotifications` cap (default `80`) with coalescing and deduplication, suppressed offline passive error spam, and added explicit `503 -> naflexdeck.busy` status.
- **Unified Canonical Data Path & Documentation:**
  - Removed implicit `..\..\local\workspace-v2.json` auto-capture from `Program.cs`. Resolution is now strictly `NASEQMEN_WORKSPACE` → `<AppDir>\workspace.json` (`portable.mode`) → `%APPDATA%\NaSeqMen\workspace.json`.
  - Aligned documentation across the repository with the NaBrIks bilingual EN/RU standard and expanded automated test coverage to **56 tests**.

## 0.1.1

System-wide USB/device hot-plug detection and automatic **Interception** recovery without redeploying flows.

### What's Changed

- **System-Wide Filtered Hot-Plug Monitor (`NaSeqMen.Core` / `NaSeqMen.Engine`):**
  - Added `IDeviceChangeMonitor`, `DeviceChangeCategory`, `DeviceChangeEvent`, and `NodeContext.DeviceMonitor` so any core module or plugin can subscribe only to relevant hardware interface changes (`Hid`, `Keyboard`, `Mouse`, `SerialPort`, `UsbDevice`, `Audio`) with built-in per-subscription debouncing.
  - Implemented `WindowsDeviceChangeMonitor` with targeted Win32 `RegisterDeviceNotificationW` device-interface GUID subscriptions instead of noisy generic `DBT_DEVNODES_CHANGED` broadcasts.
- **Interception Automatic & Manual Reconnect (`NaSeqMen.Nodes.Interception`):**
  - `InterceptionHubNode` and `InterceptionDeviceNode` automatically re-enumerate device slots, recreate the driver worker context, re-resolve HWID bindings, and re-apply hardware filters on USB unplug/replug without requiring a manual `Deploy`.
  - Added a **`↻`** (Reconnect) button on `Interception Hub` and `Interception Device` node cards to manually force driver context & slot rebinding.
  - Added explicit `Waiting for USB device…` / `Ожидание USB-устройства…` status indicator when configured devices are unplugged.
- **Tests:** Added `DeviceHotPlugTests` verifying category filtering, debounce coalescing, hot-plug auto-rebind, and manual reconnect (30 automated tests passing).

## 0.1.0

Initial public release of **NaSeqMen** — visual node-flow event, value, and action router for Windows on **.NET 11**.

### Highlights

- **Visual Flow Editor & System Tray Host:** Blender-style node graph canvas with smooth pastel Bezier wires (`Type`, `Level`, `Rand` color modes), 3 density modes (`Full`, `Mid`, `Compact`), resizable cards/sidebars, live activity flashes, and a Neon N-Curve system tray icon (`NaSeqMen.Host`).
- **Built-in Core Modules:**
  - `NaSeqMen.Nodes.Basic` — global Raw Input keyboard listener (EN/RU layouts), Unicode `SendInput` output, `CAPS (ToUpper)`, and live `Debug` stream.
  - `NaSeqMen.Nodes.Controls` — interactive `Virtual Button` (momentary/toggle), `Virtual Slider` with external feedback sync, and stereo `VU Meter` with peak hold.
  - `NaSeqMen.Nodes.Scripting` — Roslyn `C# Function` node pre-compiled on deploy with isolated per-node `state`, `Suppress()`, `SendKeys()`, `SendMouse()`, `Drop()`, and `Log()`.
- **Dynamic External Plugins (`plugins/`):**
  - `NaSeqMen.Nodes.Interception` — full 10-keyboard + 10-mouse `Interception Hub` with dynamic per-device sockets, `Interception Device`, unified multi-rule `Hotkey Switch` (`Tap` / `Hold` / `Block` + delayed modifier replay), `Input Probe` (safe capture trap with `Esc` disarm and timeouts), `Stroke Action`, `Chord Matcher`, friendly USB vendor/product names, and emergency panic release (`Ctrl+Alt+Pause`).
  - `NaSeqMen.Nodes.Obs` — native OBS WebSocket v5 client (SHA-256 auth, scenes, volume/mute, recording/streaming, real-time `InputVolumeMeters`).
  - `NaSeqMen.Nodes.Windows` — foreground `Window Filter`, `Focus Window`, and background `Window PostText` (`WM_CHAR`).
- **Hybrid N-Language Localization & Help:** Built-in `Help` tab with Markdown renderer, step-by-step text zoom (`A−` / `100%` / `A+`), `?` buttons on every node card, external-first `locales/` + embedded fallback, and full EN/RU documentation for all 18 nodes.
- **Self-Contained Packaging:** Ready-to-run `win-x64` Portable ZIP and Inno Setup installer without requiring a separate .NET 11 Runtime installation.
