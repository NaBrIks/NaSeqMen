# PLAN_20261115-6_web: HTML Editor Proxy Alongside WPF (V1 Alpha)

[Русский](PLAN_20261115-6_web_alpha-web-editor.ru.md)

Status: **closed** (historical V1 alpha specification; in V2 the web UI is served directly by `NaSeqMen.Host` on `127.0.0.1:17980`).

Historical specification (2026-11-15) for the V1 `NaSeqMen.Editor.Web` ASP.NET Core 11 proxy (`127.0.0.1:17964` forwarding to `127.0.0.1:17963`), server-side token injection (`local/api-token.txt`), strict Host/Origin/Fetch-Metadata guards, strict CSP without inline scripts, HTTP/WS payload bounds (2 MiB / 4 MiB), and backend verification tests.
