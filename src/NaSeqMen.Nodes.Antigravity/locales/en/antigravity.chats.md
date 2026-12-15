# Antigravity Chats

Google Antigravity is a desktop development environment with AI agent chats. This node tracks whether Antigravity is running in your Windows session, reads recent conversations, and opens a selected chat when requested. A typical use is a NaFlexDeck Chats screen.

## Set up and test

1. Run Antigravity under the same Windows account and session as NaSeqMen Host. Open Antigravity at least once and make sure it has conversations.
2. Connect the panel's **Request notifications** output to **Read list**. Connect **Notifications** to the panel's input of the same name.
3. Connect the panel's **Open item** output to **Open chat** and click **Deploy**.
4. Tap a row on the Chats tab to open the matching conversation. Use a **Desktop Chat Inbox** to combine and route chats from multiple apps.

## Online presence, automatic paths & version resilience

- **Online detection & auto-reload:** The node monitors Antigravity's live window and process ID in your current Windows session. When **Hide chats when app is closed** is enabled, chats are automatically cleared while Antigravity is closed or updating, and reloaded as soon as the app comes back online.
- **Automatic Data Directory:** Leave **Data Directory** empty to detect the active profile automatically from the running process (environment, CLI arguments, portable layout) with fallback to `ANTIGRAVITY_APP_DATA_DIR` and `%USERPROFILE%\.gemini\antigravity`.
- **DB schema versioning:** The reader discovers `conversation_summaries*.db` files in descending version order and inspects `PRAGMA table_info` before querying so newer or older minor schemas degrade gracefully (`Antigravity DB schema unsupported`) without crashing the graph.

## List and states

The node reads local Antigravity data and updates the list when it changes. Archived conversations and nested chats are filtered out. Working, Ready and Read are based on conversation status and Antigravity's read marker. Failed or other attention states appear in amber.

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Read list** (`read`) | An event requesting the current list. |
| Input | **Open chat** (`open`) | An ID from that list. |
| Output | **Notifications** (`notifications`) | An array of rows with ID, title, state, and `sourceOnline` / `chatSource` properties. |

If the source is unavailable, check that Antigravity is running in the same Windows session. Inspect **Notifications** with a **Debug** node to verify the snapshot independently of the panel connection.
