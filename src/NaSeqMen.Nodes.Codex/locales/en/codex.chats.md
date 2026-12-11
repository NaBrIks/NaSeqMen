# Codex Chats

This node exposes desktop Codex chat states to a NaSeqMen graph and opens a selected chat in the Windows app. Connect it to a NaFlexDeck panel or inspect the list with a **Debug** node.

## Requirements

Set up Codex Desktop with the same Windows account that runs NaSeqMen Host. The node reads local Codex data. It requires no OpenAI API key. Read state is tracked separately for each completed turn.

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

Tapping a row opens the chat. Answer questions and handle permission prompts in Codex. A detected question stays marked until Codex accepts a reply or the current turn ends.

## Ports

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Read list** (`read`) | An event requesting the current list. |
| Input | **Open chat** (`open`) | An ID from that list. |
| Output | **Notifications** (`notifications`) | An array of rows with ID, title, state and source. |

Each row also carries the Codex Desktop model (`model`) and reasoning effort (`reasoningEffort`) for that chat. The effort retains its English label, such as `xhigh`. An empty value means that field is unavailable.

The adapter keeps read receipts beside an explicitly configured workspace file or in NaSeqMen's local data directory for the default workspace. Set `NASEQMEN_CODEX_RECEIPTS` to an absolute path to share the receipt file. It stores IDs and read state without chat titles or messages.

## Troubleshooting an empty list

Check that desktop Codex is set up in the same Windows session and has available chats. To isolate the source, connect a virtual button to **Read list** and connect **Notifications** to **Debug**. If Debug shows rows, check the panel's active profile and its graph connections.
