# OBS Studio

## Purpose

**OBS Studio** connects to OBS Studio (version 28+ built-in WebSocket v5 server) via WebSocket v5 and speaks the unified **Tag Bus (`TagFrame`)** protocol:
- Emits batched multi-channel audio meters (`rms`, `peak`, `inPeak` in dBFS for mono/stereo/surround) alongside volume, mute, scene, record, and stream states.
- Queries initial volumes, mute states, scenes, and recording/streaming status on connect so sliders, buttons, and VU setpoints synchronize immediately.
- Publishes a self-describing `tagCatalog` so wired **Virtual Slider**, **Virtual Button**, and **VU Meter** nodes show all OBS tags and writable fields in their dropdown pickers.

## Ports

### Inputs

- **`in` (Commands (Tags), `Tags`)** — Accepts `TagFrame` entries with `Command` intent targeting `<tagPrefix>/<entity>`:
  - Audio inputs (`obs1/Mic_Aux`): `vol` (numeric volume in dB, %, or linear), `mute` (bool or trigger toggle).
  - `<tagPrefix>/scene`: `val` text switches the active program scene.
  - `<tagPrefix>/record` & `<tagPrefix>/stream`: `active` bool or trigger toggles/sets recording or streaming.
- **`command` (Raw Request, `Object`)** — Sends arbitrary OBS WebSocket v5 request strings or `{ requestType, requestData }`.

### Outputs

- **`tags` (Tag Bus, `Tags`)** — Unified `TagFrame` output:
  - Batched `InputVolumeMeters` ticks (one frame containing all unthrottled inputs).
  - Initial metadata snapshot + live `InputVolumeChanged`, `InputMuteStateChanged`, `CurrentProgramSceneChanged`, `RecordStateChanged`, and `StreamStateChanged` events.
- **`status` (Status / Response, `Object`)** — Connection updates, record/stream diagnostics, raw request responses, and errors.

## Parameters

- **`enabled` (`true`):** Enables WebSocket connection.
- **`tagPrefix` (`"obs1"`):** Hierarchical instance prefix for all tags (slashes/wildcards in source names are sanitized to `_`).
- **`host` / `port` / `password`:** OBS WebSocket v5 connection settings.
- **`subscribeMeters` (`true`) & `meterThrottleMs` (`50`):** Toggle live metering subscription and per-source update interval.
