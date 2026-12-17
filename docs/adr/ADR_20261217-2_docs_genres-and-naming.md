# ADR_20261217-2_docs: Documentation Genres, Naming, and Bilingual Rules

[Русский](ADR_20261217-2_docs_genres-and-naming.ru.md)

Status: **accepted**

In the context of `NaSeqMen` accumulating mixed-format architectural notes, numbered ADRs (`0001-...`), and Russian-only or English-only docs in `docs/`, facing drift between historical alpha v1 documents and current V2 code, we decided to adopt the **SPLA genre-and-naming layout** paired with the **NaBrIks bilingual `.md`/`.ru.md` convention**, so every file's role, date, subsystem, and maintenance obligation are explicit from its path and filename while keeping all public documentation accessible in English and Russian.

## Context

Previously, `NaSeqMen/docs/` contained a flat mixture of current developer guides (`releasing.md`, `localization.md`), historical v1-alpha specifications (`alpha-contract.md`, `architecture.md`, `editor.md`), undated plans (`plans/handoff.md`), proposals (`input-events-proposal.md`), verification snapshots (`verification.md`), and numbered ADRs (`0001-*.ru.md`, `0002-*.ru.md`, `0003-*.ru.md`) without English versions or a machine-oriented `agents/` rules folder.

An outside reader or new agent session could not tell from a filename whether a document was an immutable historical snapshot, a mutable work plan, a retired alpha proposal, or an authoritative rule that must match the code. In parallel, the sibling project `SPLA` solved this exact problem (`SPLA/docs/adr/ADR_20260731_docs_genres-and-naming.md`), and public `NaBrIks` repositories (`NaCBORUIforLVGL`) established bilingual `name.md` + `name.ru.md` stem pairing.

## Decision

1. **Separate documentation by lifespan (genre) in both folder and prefix (`agents/documentation.md`):**
   - `agents/*.md` — authoritative agent rules that must match current code (**English only**).
   - `docs/adr/ADR_YYYYMMDD_zone_short-name(.ru).md` — **immutable** Architecture Decision Records; changed decisions receive a new ADR and a single `Superseded by` pointer in the old record.
   - `docs/plans/PLAN_YYYYMMDD_zone_short-name(.ru).md` — mutable execution plans carrying `in progress` / `closed` status.
   - `docs/ideas/IDEA_YYYYMMDD_zone_short-name(.ru).md` — proposals and early explorations.
   - `docs/reviews/REVIEW_YYYYMMDD_zone_short-name(.ru).md` — **immutable** point-in-time audits and verification snapshots.
   - `docs/readme_<topic>(.ru).md` — mutable user/developer guides indexed in `docs/README(.ru).md`.
   - Same-day collisions append `-2`, `-3`, etc. (`YYYYMMDD-2`) checked across `git log --all`.
2. **Closed `zone` vocabulary:** `core`, `engine`, `host`, `web`, `nodes`, `plugins`, `build`, `docs`.
3. **Bilingual rule for public `NaBrIks` documentation:** Every file under `docs/` (`readme_`, `ADR_`, `PLAN_`, `IDEA_`, `REVIEW_`, and `README`) has both an English (`<stem>.md`) and a Russian (`<stem>.ru.md`) file with mutual top links. Runtime per-node help remains in per-module `locales/{en,ru}/docs/<typeId>.md`.
4. **History preservation:** Existing tracked docs are renamed via `git mv` using their original Git creation dates (`YYYYMMDD`) rather than fabricated dates.

## Consequences

- Agents immediately distinguish immutable history (`ADR_`, `REVIEW_`) from living truth (`agents/`, `docs/readme_*`) and legacy alpha plans (`docs/plans/PLAN_20261115_*`).
- Every architectural decision and guide is readable in both English and Russian.
- Trade-off: authors and agents must maintain two language files whenever adding or editing docs under `docs/`, and check `git log --all` to avoid same-day suffix collisions.

## Rejected Alternatives

- **Keep incremental numbered ADRs (`0001-...`) and topic folders:** Rejected because plain numbers collide across parallel branches, hide chronological/subsystem scope, and leave `docs/` mixed across lifespans.
- **Keep `AGENTS.md` monolithic without `agents/`:** Rejected because `AGENTS.md` becomes cluttered and stops scaling cleanly per domain (`localization`, `ui-principles`, `release`, `architecture`, `documentation`).
- **Maintain single-language ADRs only:** Rejected for `NaSeqMen` because `NaBrIks` is a public ecosystem where both English and Russian documentation stems are required.
