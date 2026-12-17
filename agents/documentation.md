# NaSeqMen Documentation Layout

> **Authoritative (`STOP`):** If a change modifies behavior, contracts, or naming governed by this file, update the matching `agents/` specification in the same work before finishing.

NaSeqMen follows the **SPLA documentation layout** (splitting documents by **lifespan / genre** rather than topic) combined with the **NaBrIks bilingual public-repo standard** (`.md` for English, `.ru.md` for Russian with identical stems).

The reasoning behind this layout lives in [`ADR_20261217-2_docs_genres-and-naming`](../docs/adr/ADR_20261217-2_docs_genres-and-naming.md).

## Folders and genres

| Path | Prefix | Language | Contents | Lifecycle |
|---|---|---|---|---|
| `agents/` | — | **English only** | Agent-facing rules: current architecture, UI constraints, localization, release contract | Must match the code; a mismatch is a bug |
| `docs/adr/` | `ADR_` | `.md` (EN) + `.ru.md` (RU) | Architectural decisions: what was chosen and why, including rejected alternatives | **Never edited** once accepted |
| `docs/plans/` | `PLAN_` | `.md` (EN) + `.ru.md` (RU) | Active or historical work plans with an explicit status line | Edited while active, marked `closed` when done |
| `docs/ideas/` | `IDEA_` | `.md` (EN) + `.ru.md` (RU) | Early proposals and exploration notes | Become a `PLAN_` / `ADR_` or are retired |
| `docs/reviews/` | `REVIEW_` | `.md` (EN) + `.ru.md` (RU) | Point-in-time audits and verification snapshots | **Never edited** |
| `docs/` | `readme_` | `.md` (EN) + `.ru.md` (RU) | User- and developer-facing guides (`README.md` / `README.ru.md` index) | Edited to stay accurate |
| `src/**/locales/` | `<typeId>.md` | `en/` and `ru/` | Runtime per-node help served via `GET /api/docs/{typeId}` | Edited alongside node implementations |

## File naming format

Dated records (`docs/adr/`, `docs/plans/`, `docs/ideas/`, `docs/reviews/`) use:

```text
GENRE_YYYYMMDD_<zone>_<short-name>.md
GENRE_YYYYMMDD_<zone>_<short-name>.ru.md
```

- Same-day collision suffix: `YYYYMMDD-2`, `YYYYMMDD-3`, etc. Always check `git log --all` before choosing a date slot across branches.
- Two-to-four lowercase hyphenated words for `<short-name>`.
- Use `git mv` whenever renaming or moving tracked documentation so Git history survives.

## Closed `zone` list

Derived from `NaSeqMen` namespaces/subsystems (minus the `NaSeqMen` prefix):

| Zone | Scope |
|---|---|
| `core` | `NaSeqMen.Core`: graph DTOs, `FlowMessage`, `TagFrame`, `TagFrameCborCodec`, `INode`, `PortDefinition` |
| `engine` | `NaSeqMen.Engine`: `FlowEngine`, `NodeRegistry`, `NodeLocalizationService`, `PluginLoader`, `DeviceChangeHub` |
| `host` | `NaSeqMen.Host`: ASP.NET Core loopback host, tray icon, `OverlayWindowManager`, WebView2 host, MCP endpoint |
| `web` | `src/NaSeqMen.Host/wwwroot`: visual canvas, inspector, CSS Grid overlay editor, widgets, `i18n.js`, TechnicalShell |
| `nodes` | Built-in node modules: `NaSeqMen.Nodes.Basic`, `NaSeqMen.Nodes.Controls`, `NaSeqMen.Nodes.Scripting` |
| `plugins` | External dynamically loaded plugin assemblies (`Interception`, `Obs`, `Windows`, `NaFlexDeck`, `Codex`, `Antigravity`) |
| `build` | `Directory.Build.props`, `Publish-Release.ps1`, Inno Setup installer, NuGet packing, `.github/workflows/` |
| `docs` | Documentation structure, bilingual conventions, SeMaps architecture diagrams |

A new zone is added only by updating this rule and the documentation ADR, never ad hoc.

## Rules that matter

1. **Never edit an accepted `ADR_` or a `REVIEW_`.** If a decision changes, create a new `ADR_` that supersedes the old one and add a single status line in the old file pointing to the replacement (`Superseded by ADR_...`).
2. **Status** belongs in `ADR_` (`accepted` / `superseded by ...`) and `PLAN_` (`in progress` / `closed`). Do not invent statuses for other genres.
3. **Never use the word `DESIGN`** in filenames or document genres — separate intent (`ADR_`), current design reality (`agents/`, `readme_`), and work items (`PLAN_`).
4. **Bilingual `.md` / `.ru.md` pairing (`docs/`):**
   - English is the primary stem (`name.md`), Russian uses `name.ru.md`.
   - Keep the exact same base filename stem in both languages and place `English` (`name.md`) / `Русский` (`name.ru.md`) cross-links at the top.
   - Update both language versions together and verify relative links when renaming.
5. **Agent rules stay English-only (`agents/`):** `agents/*.md` enters LLM prompts directly, so it stays in English. Optional Russian human guides belong in `docs/readme_<topic>.ru.md` (with `docs/readme_<topic>.md`).
6. **Public repository hygiene:** Never include personal local filesystem paths, real device hardware IDs, LAN topology, or credentials in committed documentation, fixtures, or examples.
