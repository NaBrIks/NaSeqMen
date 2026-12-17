# ADR_20261216_host: UI-Node Paradigm, Composition, and Multi-Window Overlays (`Overlay Panel`)

[Русский](ADR_20261216_host_overlay-panel-windows.ru.md)

**Status:** accepted (`controls.overlay-panel`, multi-window `WebView2` `OverlayWindowManager`, URI parameters `?view=&layout=&windowId=`, per-`windowId` settings persistence).

## Context

`NaSeqMen` builds message-processing and state graphs. Alongside compute and integration nodes, there is a class of **special UI nodes** (`desktop.chat-panel`, `controls.vu-meter`, `controls.slider`, `controls.button`, `obs.status`, `controls.overlay-panel`) that:
- **do not own business logic themselves**, but render live interactive UI driven by passing graph data;
- share a single host state and interaction contract (`SSE /api/events` + `POST /api/nodes/{nodeId}/interact`).

Users want to float any of these interfaces — either individually (such as chat monitoring with auto-popup) or composed (such as an OBS audio strip: VU meter + volume slider + Mute button) — as independent always-on-top windows or open them directly by URI in a browser.

## The UI-Node Paradigm

1. **Single reusable UI by technology (`HTML/CSS/JS`):**
   - Primary rendering lives directly inside the node card on the editor canvas (`widgets.js`).
   - The exact same widget is reused with zero duplication:
     - at direct URI `GET /overlay/{nodeId}` in any browser or panel;
     - inside a native `TopMost` `WebView2` window (`WS_EX_NOACTIVATE` on Windows auto-popup);
     - inside the composite HTML container node **`controls.overlay-panel`**, where users pick workspace widget nodes and arrange them in `column`, `row`, or `grid` CSS Grid layouts.
2. **Container-adaptivity & multiple views:**
   - Because one widget can render inside a canvas card, a narrow `Overlay Panel` strip, or a wide desktop window, layouts must **adapt to container dimensions** (`flex` / `grid` + `@container (max-width: ...)`).
   - Complex widgets expose **multiple view variants** (e.g. single-line `compact` vs two-line `expanded` for `desktop.chat-panel`, or `horizontal` / `vertical` / `circular` for `controls.vu-meter`) without letting one window overwrite another's view.

## Decision

### 1. Multi-Window `OverlayWindowManager` and Shared `WebView2` Memory
- All floating overlay windows in `NaSeqMen.Host` share a **single `CoreWebView2Environment`** (`%LOCALAPPDATA%\NaSeqMen\WebView2`), keeping memory overhead low when multiple overlays run simultaneously.
- Each window is identified by string key **`windowId`** (defaulting to `nodeId`, or custom when multiple views of one node run side by side, e.g. `panel-monitor:compact` and `panel-monitor:expanded`).
- The system tray menu (**`Overlays`**) dynamically lists all `controls.overlay-panel`, `desktop.chat-panel`, and open windows with toggle checks, and node context menus offer **Open in floating window**.

### 2. Per-`windowId` State Persistence and URI Query Overrides
Between host restarts, window settings persist **per `windowId`** in `%LOCALAPPDATA%\NaSeqMen\overlay-window.json` (v2 format with automatic v1 migration):
- `windowId`, `nodeId`;
- `view` (`""` | `"compact"` | `"expanded"` | widget-specific);
- `layout` (`""` | `"column"` | `"row"` | `"grid"`);
- `topMost`, `autoPopup`, `left`, `top`, `width`, `height`.

Optional URI query parameters allow independent instances or external links:
- `/overlay/{nodeId}?view=compact` or `?view=expanded` — sets the view variant for that window;
- `?layout=column|row|grid` — overrides composite layout for `controls.overlay-panel`;
- `?windowId=custom-id` — isolates saved view, geometry, and flags from the default instance.

### 3. Plugin-Agnostic Decoupling
Neither `OverlayWindowManager` nor `controls.overlay-panel` embeds plugin-specific logic (OBS, chats, or devices): panels operate strictly on `nodeId` and `WidgetKind`, and `AutoPopup` triggers on generic `counts.attention` / `counts.ready` counters or the `open` input port on `controls.overlay-panel`.
