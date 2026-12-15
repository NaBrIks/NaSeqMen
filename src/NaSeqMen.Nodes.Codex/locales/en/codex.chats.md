# Codex Chats

This node tracks Codex Desktop presence in your Windows session, exposes local chat states to a NaSeqMen graph, and opens a selected chat in the Windows app. Connect it to a NaFlexDeck panel or inspect the list with a **Debug** node.

## Requirements

Run Codex Desktop under the same Windows account and session as NaSeqMen Host. The node reads local Codex data in read-only mode and requires no OpenAI API key. Read state is tracked separately for each completed turn.

## Online presence, automatic paths & version resilience

- **Online detection & auto-reload:** The node monitors the Codex window and process ID (`ChatGPT` / `Codex`) within the current Windows session/SID. When **Hide chats when app is closed** is enabled, chats are hidden while Codex is closed or restarting after an update and automatically reloaded once the window returns.
- **Automatic Data Directory:** Leave **Data Directory** empty to resolve the active data directory automatically from the running process (`CODEX_HOME` env, `--codex-home`, portable folder) with fallback to `CODEX_HOME` and `%USERPROFILE%\.codex`.
- **DB schema versioning (N / N−1):** The reader discovers `state_*.sqlite` and `thread_history_*.sqlite` files in descending version order and inspects tables/columns via `PRAGMA table_info`, keeping optional fields resilient without crashing if Codex updates its schema (`Codex DB schema unsupported`).

## Connect the node

1. Connect the panel's **Request notifications** output to **Read list**.
2. Connect **Notifications** to the panel's input of the same name.
3. Connect the panel's **Open item** output to **Open chat**.
4. Click **Deploy**, open the controller's Chats tab, and tap a row.

Use a **Desktop Chat Inbox** to combine Codex and Antigravity lists and route the selection back to the right source.

## Chat states

- **Needs attention** indicates a detected pending question, failed turn, or interrupted turn.
- **Ready** indicates a new unread result.
- **Working** indicates a turn in progress.
- **Read** indicates a viewed result. Its row remains available to reopen. A later completion in the same chat can become unread again.

## Ports

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Read list** (`read`) | An event requesting the current list. |
| Input | **Open chat** (`open`) | An ID from that list. |
| Output | **Notifications** (`notifications`) | An array of rows with ID, title, state, source, model, reasoning effort, and `sourceOnline` / `chatSource` properties. |

The adapter keeps read receipts beside an explicitly configured workspace file or in NaSeqMen's local data directory for the default workspace. Set `NASEQMEN_CODEX_RECEIPTS` to an absolute path to share the receipt file.

## Troubleshooting an empty list

Check that Codex Desktop is running in the same Windows session and has available chats. To isolate the source, connect **Notifications** to **Debug**. If Debug shows rows, check the panel's active profile and its graph connections.
