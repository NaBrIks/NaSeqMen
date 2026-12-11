# Antigravity Chats

Google Antigravity is a desktop development environment with AI agent chats. This node reads the state of local conversations and opens a selected chat in the app when the graph requests it. A typical use is a NaFlexDeck Chats screen.

## Set up and test

1. Run Antigravity under the same Windows account as NaSeqMen Host. Open Antigravity at least once and make sure it has conversations.
2. Connect the panel's **Request notifications** output to **Read list**. Connect **Notifications** to the panel's input of the same name.
3. Connect the panel's **Open item** output to **Open chat** and click **Deploy**.
4. Tap a row on the Chats tab to open the matching conversation. Use a **Desktop Chat Inbox** to combine and route chats from multiple apps.

## List and states

The node reads local Antigravity data and updates the list when it changes. It includes regular conversations with a title and a history. Archived conversations and nested chats are filtered out. Working, Ready and Read are based on conversation status and Antigravity's read marker. Failed or other attention states reported by the source appear in amber. Answer questions and handle permission prompts in Antigravity.

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Read list** (`read`) | An event requesting the current list. |
| Input | **Open chat** (`open`) | An ID from that list. |
| Output | **Notifications** (`notifications`) | An array of rows with ID, title, state and source. |

If the source is unavailable, check the Windows account and open Antigravity. Inspect the **Notifications** output with a **Debug** node to isolate the source from the panel connection.
