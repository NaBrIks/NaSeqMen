# Overlay Panel (`controls.overlay-panel`)

Composes widget nodes into an editable CSS Grid floating overlay window (`WebView2`) or direct browser URI (`/overlay/{nodeId}`).

## Connecting Widgets

- **Square UI ports (`■`):** Drag from any widget node's square `UI` output directly into the `Widgets` (`ui`) square input of `Overlay Panel`. UI connections carry no runtime `FlowMessage` events.
- **Inspector checkboxes:** Alternatively (or for cross-tab widgets), check widgets in the **Widgets** list in the right inspector.

## Visual Grid Editor & Per-Widget Views

Click **✎ Grid** in the overlay window header to edit the grid live at actual window dimensions:
- Adjust **Cols** and **Rows** (`1..12`).
- Drag any widget bar into another cell.
- Drag a widget's bottom-right corner to **span multiple columns and rows** (merge cells in any direction).
- Pick each widget's **own view variant** from its individual selector (e.g. `Horizontal` / `Vertical` on `VU Meter` and `Virtual Slider`, `1-line` / `2-line` on `Chat Monitor`). Widgets with a single view show no selector.

All cell positions, spans, and per-widget views are saved in `gridLayout` on the node.
