# Virtual Button

## Purpose

**Virtual Button** emulates a momentary or latching toggle button bound to a **Tag + Field** on the Tag Bus (`TagFrame`), emitting `Command` frames on press/release and syncing indicator state via `set` without feedback loops.

## Ports & Parameters

- **`set` (`Tags`)** — Receives state updates filtered by *Tag* (`mute`, `active`, `val`) to update visual active state without re-emitting.
- **`press` / `release` (`Tags`)** — Emit `Command` `TagFrame` entries targeting the configured *Tag* and *Field*.
- **`tag` & `field`** — Target tag and optional field name (picker lists writable boolean/trigger/text fields from wired nodes).
- **`buttonLabel`, `mode`, `payload`, `offPayload`** — Caption, momentary/toggle behavior, and On/Off values (`toggle`, `true`, `false`, numbers, or text).
