# PLAN_20261115-4_plugins: Modules, Connections, and Input (V1 Alpha)

[Русский](PLAN_20261115-4_plugins_alpha-modules-and-input.ru.md)

Status: **closed** (historical V1 alpha module specification; current V2 architecture lives in [`agents/architecture.md`](../../agents/architecture.md)).

Historical document (2026-11-15) defining the first DLL module boundaries (`NaSeqMen.Input.Windows`, `NaSeqMen.Desktop.Windows`, `NaSeqMen.Obs`), shared single-connection bidirectionality, composite HID interface rules, non-exclusion of held modifier snapshots ([`readme_input_state.md`](../readme_input_state.md)), clean-room Win32 Raw Input/SendInput without AutoHotkey/AutoHotInterception source copying, and optional user-supplied `interception.dll` loading.
