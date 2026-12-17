# UI.TechnicalShell Integration

[Русский](readme_technical_shell.ru.md)

Per the owner's instruction, the source template is `C:\Git\UI.TechnicalShell` (the full UI standard is copied to [`readme_ui_principles.md`](readme_ui_principles.md)). The upstream repository is not modified.

Because NaSeqMen uses HTML/CSS/JavaScript (`src/NaSeqMen.Host/wwwroot`), the shell layout, palettes, border variants, local Tabler Icons font with its MIT notice, and `ui-tooltip.js/css` are adapted locally without Blazor/Razor dependencies. Deployed installations do not require the upstream `C:\Git\UI.TechnicalShell` folder on disk.

Preserved invariants:
- Fixed top bar, theme menu (`Light`, `Cream`, `Emerald`, `Dark`), density (`Nano`, `Mini`, `Norm` changing padding without shrinking base font size), border radius (`Compact`, `Rounded`, `Square`), and tooltip toggle.
- User appearance preferences live solely in browser storage under `naseqmen.ui.*` (never inside runtime execution state).
- EN/RU UI localization leaves user-authored node names, C# code, and device/OBS entity labels untranslated.
- Tooltips use shared `ui-tooltip.js` + `data-tooltip` (`focus`, `aria-describedby`, `Escape`) without duplicate native `title` attributes or layout-shifting toast banners.

When updating shell assets from upstream, read the upstream `AGENTS.md`, `README.md`, `REQUIREMENTS.md`, and `docs/integration.md` first, sync assets, and verify themes, EN/RU toggle, scrolling, modals, and tooltips. Historical v1 alpha verification results live in [`REVIEW_20261115-2_core_alpha-verification.md`](reviews/REVIEW_20261115-2_core_alpha-verification.md).
