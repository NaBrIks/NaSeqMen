# ADR_20261217_core: Hierarchical Tags, Batched `TagFrame` Packets, and Hybrid CBOR Stream

[Русский](ADR_20261217_core_tag-frames-and-cbor-stream.ru.md)

**Status:** accepted (full zero-legacy implementation, 2026-12-17).

## Context

In earlier prototype iterations, nodes exchanged fragmented untyped `FlowMessage` payloads:
- `ObsStudioNode` split each batched OBS `InputVolumeMeters` packet into `N` separate messages, dropped `RMS` and `inputPeak`, hardcoded stereo fields `leftPercent` / `rightPercent`, and mixed percentages with ad-hoc dictionaries (`inputName`, `mul`, `db`).
- `VirtualSliderNode` and `VirtualButtonNode` emitted raw scalars with no channel binding or echo/feedback separation.
- Audio and control state had no shared wire contract with `NaFlexDeck` firmware.
- Future integrations (DaVinci Resolve / Fairlight, DMX512 / Art-Net / sACN, MIDI / MCU, WASAPI, 3D controllers, ESP32 / Pico hardware) require a self-describing, compact, extensible exchange standard without tying to local device names or fixed stereo L/R assumptions.

## Decision

### 1. Boundary with Direct OBS Client on `NaFlexDeck`

The standalone embedded OBS WebSocket client inside `NaFlexDeck` firmware remains **untouched** for PC-less operation. `TagFrame` / `NaTagStream v1` defines the universal bus inside `NaSeqMen` and between PC hosts and external hardware controllers (`NaFlexDeck` / ESP32 / Pico over `NaWServer` WebSocket or USB CDC).

### 2. Unified `TagFrame` = Array of `1..N` Entries

Every packet on the tag bus is a **`TagFrame`** carrying `Entries: TagEntry[1..N]` and `Timestamp`:
- A single button press, encoder step, or slider drag is a `1`-entry frame (`TagFrame.Single(...)`).
- A periodic OBS mixer frame (50 ms) or DMX universe update is **one** frame with **`N` entries** without splitting or extra allocations.
- **Empty consumer filter rule:** When a consumer (`VuMeterNode`, `VirtualSliderNode`, etc.) has an empty `tag` filter, it reads **`frame.Entries[0]`** rather than blending multiple sources together.

### 3. MQTT-Compatible Hierarchy & Structured Fields (`<prefix>/<entity>` + `Fields`)

Instead of hundreds of flat tags per device, each logical source/fixture uses `<prefix>/<entity>` plus typed `Fields`:
- `prefix` is configured per node instance (`obs1`, `davinci1`, `dmx1`, `deck1`).
- `entity` is normalized via `MqttTagPath.SanitizeSegment` replacing `/`, `+`, `#`, `\0` with `_` (preserving the human-readable name in `TagDescriptor.Label`).
- Case-insensitive MQTT wildcards `+` (single level) and `#` (multi-level suffix) are supported (`obs1/+`, `+/mic2`).
- Examples inside `TagEntry.Fields`:
  - Audio channel: `obs1/mic2` → `{ meter: AudioMeterReading, vol: -12.4 dB, mute: false }`.
  - DMX fixture / universe: `dmx1/head1` → `{ dimmer: 255, pan: 180°, tilt: 90°, rgbw: [255,120,0,40] }` or `dmx1/univ1` → `{ dmx: byte[512] }`.
  - Generic scalar: standard `val` field.

**1:1 MQTT bridge mapping:**
- `TagIntent.State` → `<tag>/<field>` (or JSON object at `<tag>`).
- `TagIntent.Command` → `<tag>/<field>/set`.

### 4. Intent (`TagIntent`), Quality (`SignalQuality`), and Units (`SignalUnit`)

- `TagIntent`: `State` (`0`, confirmed source state) vs `Command` (`1`, setpoint/command from UI or user) — eliminates feedback loops by data model design.
- `SignalQuality`: `Good` (`0`), `Silent` (`1`, digital `-100 dBFS`), `Stale` (`2`), `Unavailable` (`3`).
- `SignalUnit`: `None`, `Percent`, `Db`, `Dbfs`, `Linear`, `Normalized`, `Midi7`, `Midi14`, `Hz`, `Ms`, `Seconds`, `Deg`, `Steps`, `Dmx8`, `Celsius`.

### 5. Multi-Channel `AudioMeterReading` (SMPTE / ITU-R BS.775 Layout)

No hardcoded `left` / `right` fields. Meters store `AudioChannelMeter[0..N-1]` + `AudioChannelLayout`:

| Channels | Layout | Channel Order (SMPTE / ITU-R BS.775 / WAV / OBS / Fairlight) |
| --- | --- | --- |
| `0` | — | Unavailable / silent |
| `1` | `Mono` | `0: M` |
| `2` | `Stereo` | `0: L`, `1: R` |
| `3` | `Lcr` | `0: L`, `1: R`, `2: C` |
| `4` | `Quad` | `0: FL`, `1: FR`, `2: BL`, `3: BR` |
| `6` | `Surround51` | `0: FL`, `1: FR`, `2: C`, `3: LFE`, `4: BL`, `5: BR` |
| `8` | `Surround71` | `0: FL`, `1: FR`, `2: C`, `3: LFE`, `4: BL`, `5: BR`, `6: SL`, `7: SR` |
| `N` | `Unknown` | Arbitrary `0..N-1` bus |

Each channel carries `(RmsDb, PeakDb, InputPeakDb)` in `float` dBFS. `VuMeterNode` renders N-bar horizontal/vertical meters or a circular ITU-R BS.775 Surround Radar SVG.

### 6. `TagDescriptor` Point Catalog

Out-of-band discovery metadata (`WidgetState.tagCatalog` / controller handshake) advertises `Tag`, `Label`, `Group`, and `TagFieldDescriptor (Name, Kind, Access, Unit, Min, Max, Options)` so controls auto-filter assignable targets by capability.

### 7. Hybrid CBOR Wire Format `NaTagStream v1` (RFC 8949)

Frames encode to:
```text
[1, timestampUnixMs, [ entryMap_0, ..., entryMap_{N-1} ]]
```
Each `entryMap` uses RFC 8949 mixed uint/UTF-8 map keys:

| CBOR Key | Name | Type & Encoding |
| --- | --- | --- |
| `1` (uint) | `tag` | `string` (full path) or `uint16` (`aliasId` via `TagAliasTable`) |
| `2` (uint) | `seq` | `uint32` monotonic sample sequence |
| `3` (uint) | `flags` | `uint8`: `bit 0 = Intent (0=State, 1=Command)`, `bits 1..2 = SignalQuality` |
| `10..26` (uint) | Standard hot fields | `10:val`, `11:vol`, `12:mute`, `13:meter`, `14:pan`, `15:tilt`, `16:dimmer`, `17:rgbw`, `18:vec`, `19:dmx`, `20:active`, `21:state`, `22:duration`, `23:solo`, `24:arm`, `25:touch`, `26:delta` |
| `"..."` (UTF-8) | Custom / future fields | Arbitrary extensions without changing the protocol |

`AudioMeterReading` (key `13`) packs `[layoutByte, chCount, rms0, peak0, inPeak0, ...]` in signed `int16` hundredths of dBFS (matching `NaFlexDeck` `audio:meter`).

## Consequences

1. All legacy keys (`audioSource`, `sourceFilter`, `leftPercent`/`rightPercent`, raw `vuLevel`) were removed without compatibility shims.
2. One `PortDataType.Tags` wire carries multi-channel telemetry, setpoints, and commands cleanly.
3. `TagFrameCborCodec` provides a ready-made compact bridge for `NaFlexDeck` and future ESP32/Pico controllers over `NaWServer` / USB.
