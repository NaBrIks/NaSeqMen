# Desktop Chat Inbox

This node combines **Codex Chats** and **Antigravity Chats** into one list for the NaFlexDeck screen, tracks which source applications are currently online, and routes any selected item back to the adapter that owns it.

## Connect the graph

1. Connect the panel's **Request notifications** output to **Read list** on each source.
2. Connect **Notifications** from each source to the inbox's **Source snapshot** input.
3. Connect the inbox's **Notifications** output to the panel's input of the same name.
4. Connect the panel's **Open item** output to the inbox's **Open chat** input. Connect the inbox's **Open chat** output to the input of the same name on both sources.
5. Optionally connect **Online sources** to a **Debug** node or script to react to which chat apps are currently online.

## Online status & list order

When a source sends a snapshot with `sourceOnline = false`, its rows are hidden from the combined list immediately and restored as soon as the app comes back online. The node's status footer displays all currently online applications (for example `Online: Codex, Antigravity` or `No chat apps online`).

Chats requiring attention appear first, followed by unread results, working chats, and read chats. Recently opened chats move to the top of the read group. Opening a row uses its ID, including when two chats share a title.

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Source snapshot** (`snapshot`) | One adapter's full current list, marked with `chatSource` and `sourceOnline`. |
| Input | **Get chat list** (`read`) | Requests the current combined list. |
| Input | **Open chat** (`open`) | The ID selected on the screen. |
| Output | **Notifications** (`notifications`) | The combined, sorted list (with `onlineSources` property). |
| Output | **Chat list** (`list`) | The current combined list on request. |
| Output | **Open chat** (`open`) | The selected ID with its source marker. |
| Output | **Online sources** (`sources`) | Object `{ online: string[], sources: Record<string, boolean> }` reporting live app presence. |
