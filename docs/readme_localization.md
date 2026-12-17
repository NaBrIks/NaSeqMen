# Localization Contract

[Русский](readme_localization.ru.md)

English is the primary product language. A new browser profile starts in English (`en`); the EN/RU control in the header persists the user's choice in browser storage (`naseqmen.ui.language`) and updates open views, forms, node labels, and help docs live without discarding edits.

## Architecture

1. **Web Editor UI (`src/NaSeqMen.Host/wwwroot/js/i18n.js`):**
   - Stable resource keys (`ui.*`, `forms.*`, `graph.*`, `overlay.*`, `vu.*`) with complete English and Russian dictionaries.
   - Do not use translated English or Russian prose as lookup keys.
2. **Built-in & Plugin Node Catalogs (`locales/{en,ru}/strings.json`):**
   - Each built-in node module and external plugin ships `locales/en/strings.json` and `locales/ru/strings.json` (plus optional `%APPDATA%\NaSeqMen\locales-override\` when installed).
   - `NodeLocalizationService` resolves localized node titles, descriptions, category names, parameter labels/descriptions, option labels, and port labels via `GET /api/catalog?lang=...`, falling back cleanly to `en` and the descriptor defaults.
3. **Per-Node Markdown Help (`locales/{en,ru}/docs/<typeId>.md`):**
   - Served via `GET /api/docs/{typeId}?lang=...` (external-first from plugin/app `locales/`, embedded fallback, or auto-generated port/parameter reference).
4. **Structured Runtime & Validation Messages:**
   - Diagnostic messages, validation errors, and node status strings carry stable message codes and named arguments alongside an English fallback.
5. **User Data Preservation:**
   - User-authored node titles, C# scripts, tag prefixes, device/OBS entity names (`TagDescriptor.Label`), and external OS/protocol errors are never auto-translated.

## Verification

Run `dotnet run --project src/NaSeqMen.Tests` (`NodeLocalizationTests`) and `node --check` on frontend scripts to verify EN/RU key parity, placeholder parity, and `/api/docs/{typeId}` resolution across all built-in nodes and plugins.
