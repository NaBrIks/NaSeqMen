# NaSeqMen Localization Rules

> **Authoritative (`STOP`):** Covers all built-in strings, node metadata, and help documents. User guide: [`readme_localization.md`](../docs/readme_localization.md).

1. **English is the primary product language.** New browser profiles start in `en`; users switch between `en` and `ru` without losing unsaved edits.
2. **Stable keys only:** All built-in node titles, parameter labels/descriptions, status strings, and editor UI labels must come from resource catalogs, never translated prose matching or runtime substring heuristics.
3. **Web editor & per-module catalogs:**
   - Web UI dictionary lives in `src/NaSeqMen.Host/wwwroot/js/i18n.js` (`en` and `ru` key parity).
   - Node and plugin catalogs live in each module's `locales/en/strings.json` and `locales/ru/strings.json`, loaded by `NodeLocalizationService` (plus `%APPDATA%\NaSeqMen\locales-override\` when installed).
4. **Per-node Markdown help (`/api/docs/{typeId}?lang=...`):**
   - Each node type provides `locales/en/docs/<typeId>.md` and `locales/ru/docs/<typeId>.md` in its project directory (`CopyToOutputDirectory`).
   - Do not hardcode device-specific IDs or personal paths in built-in node help docs.
5. **Preserve user data:** Never translate or rewrite user-authored node names, C# scripts, OBS/device entity labels, or external protocol error payloads.
6. **Verification:** Run `NaSeqMen.Tests` (`NodeLocalizationTests`) and `node --check` on frontend JS files whenever modifying localized strings, node parameters, or help files.
