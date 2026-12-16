# Overlay Panel (`controls.overlay-panel`)

Composes one or more widget-enabled nodes into a single reusable, responsive UI container that renders both as a summary card on the editor canvas and as a full interactive panel in floating desktop windows (`WebView2`) or direct browser URLs (`/overlay/{nodeId}`).

## UI-Node Paradigm

In `NaSeqMen`, UI/widget nodes do not own core automation logic themselves—they project live state flowing through the graph into reusable HTML/JS views. Because the UI is standard HTML/CSS/JS backed by the unified widget contract (`/api/events` + `/api/nodes/{id}/interact`), the same widget can live:
1. Inside its node card on the flow canvas;
2. Directly at `/overlay/{nodeId}`;
3. Inside an Always-on-Top native floating window;
4. Grouped alongside any other widgets (for example, OBS VU meter + Volume Slider + Mute Button) inside an `Overlay Panel`.

## Parameters

- **Widgets** (`widgetNodeIds`) — checkbox picker / comma-separated IDs of any workspace nodes that expose a widget (sliders, buttons, VU meters, OBS status, chat monitor, etc.).
- **Layout** (`column`, `row`, `grid`) — arranges child widgets vertically, as a horizontal strip, or in a responsive multi-column grid.
- **View Variant** (`auto`, `compact`, `expanded`) — chooses the presentation density for widgets supporting multiple variants.
- **Always on Top** (`topMost`) & **Auto-popup on Ready** (`autoPopup`) — default behavior for the floating window.

## Multi-Window URI Parameters

Optional query parameters allow opening multiple independent windows from the same node or panel without mutating each other:
- `?view=compact` or `?view=expanded` — overrides the widget view variant for this window.
- `?layout=column|row|grid` — overrides composite panel arrangement.
- `?windowId=custom-name` — gives the window its own persisted bounds, view variant, `TopMost`, and `AutoPopup` state in `overlay-window.json`.
