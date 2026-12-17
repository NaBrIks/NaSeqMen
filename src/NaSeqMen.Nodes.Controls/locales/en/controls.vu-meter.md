# VU Meter

## Purpose

**VU Meter** is an interactive level meter node and reusable UI widget supporting horizontal, vertical, and circular Surround-radar layouts on the **Tag Bus (`TagFrame`)**.

## Typical Scenarios

- **Live OBS audio monitoring:** Connect **OBS Studio** (`tags`) -> **VU Meter** (`in`). Choose a tag like `obs1/Mic_Aux` from the inline or inspector picker, or leave *Tag Filter* empty to follow the first entry in each incoming frame.
- **Setpoint / fader overlay:** Wire **Virtual Slider** or **OBS Studio** (`tags`) into `setpoint` (or directly into `in` when an entry carries both `meter` and `vol`) to render the unified cyan setpoint line across all channels.
- **Multi-channel & Surround:** Automatically renders 1..N bars (`Mono`, `Stereo`, `5.1`, `7.1`, or `N` bus channels with SMPTE labels and `RMS`/`Peak`/`InPeak`).

## Configuration & Tips

- **Tag Filter (`tag`, default: empty):** MQTT-compatible tag or wildcard (`+`, `#`). Leave empty to track `Entries[0]`.
- **Field (`field`, default: empty):** Optional field override inside the entry (defaults to `meter` or `val`).
- **Min (`min`) / Max (`max`) / Unit (`unit`):** Scaling range for plain numeric inputs (`dB`/`dBFS` inputs auto-map `-60..0 dBFS`).
- **Show Peak Hold (`showPeak`) & Show Setpoint Marker (`showSetpoint`):** Toggle peak hold ticks and setpoint marker.
