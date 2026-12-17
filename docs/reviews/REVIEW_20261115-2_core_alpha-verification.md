# REVIEW_20261115-2_core: First Alpha Verification Snapshot

[Русский](REVIEW_20261115-2_core_alpha-verification.ru.md)

*(Immutable historical verification snapshot from 2026-11-15 — faithful English companion of the original Russian report.)*

Date: 2026-11-15 (`0.1.0-alpha`). Local point-in-time verification record prior to V2 transition.

## Verified Results Summary

- **Executor, API & Scripting:** `21/21` RuntimeChecks, `37/37` ModuleChecks (mock WebSocket + keyboard backend, plus `4` read-only checks against an isolated portable OBS instance and `10` end-to-end OBS graph route checks), `32/32` API integration checks, and `23/23` `LocalizationChecks`.
- **HTML & WebView2 Shell:** `23/23` `DesktopChecks` (WebView2 navigation restrictions and own-host lifecycle), `28/28` HTTP/WS backend checks, `45/45` + `19/19` + `43/43` Playwright browser checks, and `324/324` layout geometry matrix checks across `100%/125%/150%` DPI, themes, and densities.
- **Confirmed .NET 11 Migration:** All V1 alpha projects rebuilt and re-verified on .NET 11 (`SDK 11.0.100`, runtime `11.0.0`) after resolving a `.NET 10.0.14 -> 10.0.15` stale process Roslyn metadata issue.

## Alpha Boundaries & Known Limitations (2026-11-15)

1. Raw Input was passive observation only (system suppression awaited the full V2 `Interception` plugin).
2. Composite HID interfaces displayed separately without physical container grouping.
3. Hardware `NaFlexDeck` / USB integration was not yet included in the alpha desktop build.
4. `C#` scripts and DLL plugins execute trusted code in-process.
