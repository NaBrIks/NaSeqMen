# Chat Panel Monitor (`desktop.chat-panel`)

Live virtual mirror of an external chat panel right inside the NaSeqMen editor canvas. Use it to verify chat states, inspect rich metadata (`context` and `detail`), test source filtering, and open chats with a single click—without depending on LVGL or flashing hardware first.

## Ports

- **Notifications** (`notifications`, input `object`): Combined notification snapshot from `desktop.chat-inbox`.
- **Online sources** (`sources`, input `object`): Online application map/list from `desktop.chat-inbox`.
- **Open** (`open`, output `string`): Emits the selected chat ID back to `desktop.chat-inbox` (`open` port).
- **Refresh** (`snapshot`, output `event`): Emits a manual refresh pulse when clicking `↻` or triggering the node.

## Parameters

- **Hide working from list (`hideWorkingFromList`)**: Disabled by default so active (`working`) chats appear directly in the list alongside `attention`, `ready`, and `read` rows. Enable it to compare against legacy header-only firmware behavior.
- **Max Visible Rows (`maxRows`)**: Limits how many rows are displayed in the canvas widget (default `25`).
