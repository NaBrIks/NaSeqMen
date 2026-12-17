# NaSeqMen UI & Widget Standards

> **Authoritative (`STOP`):** Mandatory summary for agent edits to `src/NaSeqMen.Host/wwwroot/` and `OverlayWindowManager`. Full owner standard: [`readme_ui_principles.md`](../docs/readme_ui_principles.md) and [`readme_technical_shell.md`](../docs/readme_technical_shell.md).

1. **TechnicalShell themes & tokens:** Keep `appearance.css`, Tabler Icons SVG, and `ui-tooltip.js/css` aligned with the shared shell (`Light`, `Cream`, `Emerald`, `Dark`; densities `Nano`, `Mini`, `Norm`; semantic `--lu-*` CSS variables). Never invent parallel theme selectors or tooltip systems.
2. **Dense, stable geometry:**
   - Prefer compact tabular rows with aligned columns, fixed numeric widths (`tabular-nums`), and minimal vertical height.
   - No toast/snackbar banners, floating error alerts, or layout shifts on status/diagnostic updates. Detailed diagnostics open only on explicit user action.
3. **Interactive controls over prose:**
   - Small finite sets (2–4 choices) use inline radio buttons or segmented selectors immediately visible; long dynamic catalogs (e.g. `TagDescriptor` sources/plugins) use searchable/native dark `<select>` controls — never cramped multi-line prose overlays.
   - Standalone action icons (`?`, `+`, `−`, close) must avoid heavy outer boxes/borders while keeping clean hit targets, tooltips, and keyboard accessibility.
4. **Adaptive reusable UI nodes (`ADR_20261216_host_overlay-panel-windows`):**
   - Widgets in `widgets.js` must work identically inside canvas nodes, standalone `/overlay/{nodeId}` browser tabs, `WebView2` overlay windows, and `controls.overlay-panel` CSS Grid cells via responsive flex/grid and container queries (`@container`).
   - Support view variants per widget without cross-window interference (`?view=...&layout=...&windowId=...`).
5. **Verification:** Visually inspect changes in headless Playwright / live browser / overlay screenshots where applicable; build success alone does not verify layout geometry.
