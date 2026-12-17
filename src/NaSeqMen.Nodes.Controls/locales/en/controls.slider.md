# Virtual Slider

## Purpose

**Virtual Slider** provides an interactive fader (horizontal or vertical in Overlay Panel) bound to a specific **Tag + Field** on the Tag Bus (`TagFrame`), supporting loop-free bidirectional synchronization with OBS Studio, DAWs, and hardware controllers.

## Ports & Parameters

- **`set` (`Tags`)** — Receives `TagFrame` updates filtered by *Tag* and *Field*, automatically converting between `dB`/`dBFS` and `%` when needed without re-emitting on `value`.
- **`value` (`Tags`)** — Emits a `Command` `TagFrame` carrying the adjusted value and unit when dragged by the user.
- **`tag` & `field`** — Target tag (dropdown lists writable numeric fields discovered from wired catalog nodes) and field inside the tag entry (`vol` or `val` by default).
- **`min`, `max`, `step`, `defaultValue`, `unit`** — Range, granularity, initial value, and scale unit (`%`, `dB`, etc.).
