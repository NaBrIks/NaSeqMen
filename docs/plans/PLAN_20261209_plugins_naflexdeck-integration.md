# PLAN_20261209_plugins: NaFlexDeck Integration with NaSeqMen

[Русский](PLAN_20261209_plugins_naflexdeck-integration.ru.md)

Status: **in progress**

Design plan from 2026-12-08 (see also `ADR_20261217_core_tag-frames-and-cbor-stream.md` for `TagFrame` / `NaTagStream` alignment). Panel-side architecture lives in `NaFlexDeck/docs/adr/0001-panel-bindings.ru.md` and `NaFlexDeck/docs/universal-profiles.ru.md`. The profile package format is owned by `NaFlexDeck`.

## Routes & Module Boundaries

- Each panel control event selects one explicit executor action; each property binding takes one assigned source. Applying incoming feedback to a panel element never re-triggers the outbound button action.
- `NaSeqMen.Nodes.NaFlexDeck` registers via `INodePlugin` and serves input, output, and profile management on one configured connection per panel. Direct panel OBS and USB MIDI remain owned by `NaFlexDeck` firmware even when `NaSeqMen` is offline.

## Protocol, Ports & Graph Activation

- Single versioned WebSocket protocol with capability negotiation, stable port IDs (`deviceId + profileId + channelId`), package revision, and activation generation counters.
- Stale commands or responses from an older generation or mismatched profile are rejected cleanly. Profile switching, `setTheme` (`light`, `cream`, `emerald`, `dark`), and confirmation `theme` output keep active profile and notifications intact.

## Chat Notification Acceptance Flow

- Codex and Antigravity adapters feed `desktop.chat-inbox` (`attention` → unread `ready` → `read`, running badges). `naflexdeck.panel` streams batches of up to 10 items with `offset` and `total`.
- Touch events carry stable entry ID + profile generation so live re-ordering under the finger never opens the wrong thread.

## Acceptance Criteria

1. Lock protocol version, capabilities, generation rules, and cross-repo fixtures with `NaFlexDeck` (`TagFrame` / `NaTagStream` bridge alignment).
2. Verify multi-instance ports, safe rename/deploy validation, and rollback on failed prepare.
3. Emulator tests covering reconnect, profile transition `A → B → A` with colliding local port IDs, and rejected stale-generation responses.
4. Mixed studio profile and notification inbox verification without duplicate entries or replayed past commands.
