# Mandatory UI Principles

[Русский](readme_ui_principles.ru.md)

This document records the owner's mandatory UI standard shared across TechnicalShell-based projects. It defines target outcomes; deviations require explicit owner approval rather than generic visual preferences.

Main goal: a dense, logical technical UI with minimal row height and rapid vertical visual comparison.

## Core Principles

1. **Coherent Workspace Overview:** Group related metrics, controls, and diagnostics needed for a single workflow on one compact screen instead of scattering sub-pages or tabs per component. Open detailed breakdowns on explicit user request.
2. **Tabular Structure & Fixed Positions:** Show homogeneous items as single-line rows in shared aligned columns rather than stacked cards. Column widths and field positions must stay invariant across value updates and missing values.
3. **Numbers, Time, Codecs & Resolutions:** Right-align numbers and align decimals (`tabular-nums` / monospace for technical fields); hoist shared units into headers; keep hours/minutes/seconds and `X × Y` resolutions vertically aligned.
4. **Minimum Row Height:** Minimize vertical padding, margin, and line-height. Never auto-stack secondary labels, IDs, or explanations below titles.
5. **Color, Status & Details:** Use color on existing labels/values before adding redundant badges or bordered chips; put verbose state details in hover/focus tooltips.
6. **Zero Banners or Layout Jumps (Owner directive 2026-10-29):** Never display auto-appearing toast/snackbar notifications, banners, or alert bars that shift rows, panels, or scroll positions or overlap active data. Indicate brief status inline via existing color/slot; show full details only on explicit click (`ⓘ` / button).
7. **Self-Sufficient Action Icons (Owner directive 2026-10-29):** Standalone obvious icons (`ⓘ`, `×`, `+`, `−`, download) should not wear heavy rectangular boxes/borders/shadows while preserving accessible labels, tooltips, keyboard focus rings, and comfortable hit targets.
8. **Finite Choice & Dynamic Catalogs (Owner addition 2026-11-15):** Show small finite choices (2–4 options) immediately as radio buttons/segments; use scrollable/dark `<select>` lists for long dynamic catalogs (such as plugins or tag catalogs). Keep node graph orientation strictly left-to-right.
9. **Shared Tokens & Visual Acceptance:** Drive colors, spacing, and themes through centralized tokens (`appearance.css`, `--lu-*`). Inspect actual rendered layouts with short/long strings, errors, DPI scaling, and resizing — build success alone never proves UI correctness.
