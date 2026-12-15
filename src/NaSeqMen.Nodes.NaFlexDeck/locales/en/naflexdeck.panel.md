# NaFlexDeck panel

NaFlexDeck is a standalone ESP32-S3 touchscreen controller. It can display chats, send button presses to a NaSeqMen graph, and control OBS Studio directly. The **NaFlexDeck panel** node connects the physical controller to NaSeqMen on your computer. For example, the graph sends a list of chats to the screen, and tapping a row opens that chat in the appropriate desktop app.

## Where to get the controller

The current build targets the **Waveshare ESP32-S3-Touch-LCD-7** board with an 800 × 480 screen. Obtain the board separately and use its full model name when searching. The NaFlexDeck project contains the firmware source, component list, build commands, and setup instructions. [NaFlexDeck repository and setup guide](https://github.com/NaBrIks/NaFlexDeck#readme)

If your controller already has NaFlexDeck firmware, start by connecting it to the network. For a new board, follow the build and flashing instructions for your model.

## First connection

1. Connect the controller to Wi-Fi and find its current IP address in the top status line. Your computer needs network access to that address.
2. Add the **NaFlexDeck panel** node. In **Panel WebSocket URL**, enter `ws://192.0.2.20:8765/ws` and replace `192.0.2.20` with the controller's actual IP. WebSocket is the persistent connection used to exchange messages and events. NaSeqMen connects to port `8765` on the controller. The NaSeqMen editor and OBS server have their own addresses.
3. Set `NAFLEXDECK_TOKEN` in the NaSeqMen Host process environment to the token configured on the controller. Enter the variable name in **Token environment variable**. Restart Host after changing its environment. Use a trusted local network with `ws://`.
4. Set **Application profiles** to the comma-separated profile IDs allowed to exchange notifications and actions, typically `studio,desk` for the built-in Studio and Desk profiles. Enter the controller's actual **Expected device ID** if you want to pin the connection to that controller. Otherwise, leave it empty.
5. Click **Deploy** and open the Chats tab on the controller. **Confirmed profile** reports the profile ID returned by the controller. Connect **Error** to a **Debug** node for diagnostics.

## Example. Show chats on the panel

For a single app, add **Codex Chats** or **Antigravity Chats** and connect these ports.

| Output | Input |
| --- | --- |
| Panel · **Request notifications** | Chat source · **Read list** |
| Chat source · **Notifications** | Panel · **Notifications** |
| Panel · **Open item** | Chat source · **Open chat** |

The panel requests a list on connection and when an allowed profile becomes active. The source also publishes updates when its list changes. Tapping a row sends its ID, so identical chat titles can still be opened individually. For two apps, add a **Desktop Chat Inbox**. Connect both sources to **Source snapshot** and send its **Notifications** to the panel. Route panel open events through the inbox and connect its **Open chat** output to both sources.

The NaSeqMen source includes `examples/naflexdeck-studio.workspace.json` for one chat source and OBS control. Use a copy and enter your actual panel and OBS settings.

## Ports

| Input | Type | What to send |
| --- | --- | --- |
| **Notifications** (`notifications`) | Object | An array of rows from a chat source or the inbox. |
| **Online sources** (`sources`) | Object | Optional list/map of online chat apps (also forwarded automatically from `onlineSources` metadata on `Notifications` when supported by the panel). |
| **Select profile** (`select`) | String | An installed panel profile ID, such as `desk`. |
| **Read profile and color scheme** (`read`) | Event | A request to read the active settings from the controller. |
| **Set color scheme** (`setTheme`) | String | `light`, `cream`, `emerald`, or `dark`. |

| Output | Type | What it emits |
| --- | --- | --- |
| **Open item** (`open`) | String | The selected row ID. |
| **Action** (`trigger`) | String | The action ID of a button assigned to the graph. |
| **Request notifications** (`snapshot`) | Event | A request for the source's current list. |
| **Confirmed profile** (`profile`) | String | The profile ID confirmed by the controller. |
| **Confirmed color scheme** (`theme`) | String | The scheme confirmed by the controller after a read or change. |
| **Error** (`error`) | String | A connection or operation error. |

Notification rows carry `model` (up to 48 UTF-8 bytes) and `reasoningEffort` (up to 16 UTF-8 bytes). The source sends an empty string for an unavailable value. LCD7 displays available values on the right and keeps the original English effort label. The node and controller use exchange revision 2.

Reading and changing the profile or scheme are available with any active profile. On reconnect the node reads the controller's current settings. It does not replay button taps or one-time commands.

## Troubleshooting

- **The display says there is no NaSeqMen connection.** Match the IP on the controller and check the port from Windows with `Test-NetConnection 192.0.2.20 -Port 8765`, substituting the controller's IP. If TCP works, check the `/ws` path, token, and expected device ID.
- **A profile is reported but no chats appear.** Compare its ID with the allowed profiles and check the three connections and the chat source's status.
- **OBS works but chats are missing.** Built-in OBS controls can connect to OBS directly. Check the separate NaSeqMen connection for the Chats tab.
