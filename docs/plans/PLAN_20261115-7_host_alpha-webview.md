# PLAN_20261115-7_host: WebView2 Desktop Shell Window (V1 Alpha)

[Русский](PLAN_20261115-7_host_alpha-webview.ru.md)

Status: **closed** (historical V1 alpha shell window specification; in V2 `NaSeqMen.Host` launches in the system tray and hosts WebView2 floating windows via `OverlayWindowManager`).

Historical specification (2026-11-15) for `NaSeqMen.Desktop.exe` (.NET 11 WinForms + `Microsoft.Web.WebView2` `1.0.4314.35`), embedded `WebEditorHost` lifecycle ownership, locked origin policy (`127.0.0.1:17964` with default-browser delegation for user-initiated external links), persisted window bounds, and `DesktopChecks` verification.
