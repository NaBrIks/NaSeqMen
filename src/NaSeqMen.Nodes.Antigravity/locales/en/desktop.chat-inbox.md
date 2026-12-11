# Desktop Chat Inbox

This node combines **Codex Chats** and **Antigravity Chats** into one list for the NaFlexDeck screen. Tapping a row sends its ID to the adapter that can open that chat.

## Connect the graph

1. Connect the panel's **Request notifications** output to **Read list** on each source.
2. Connect **Notifications** from each source to the inbox's **Source snapshot** input.
3. Connect the inbox's **Notifications** output to the panel's input of the same name.
4. Connect the panel's **Open item** output to the inbox's **Open chat** input. Connect the inbox's **Open chat** output to the input of the same name on both sources. The adapters check the source marker before opening a chat.

To inspect the current list, connect **Chat list** to a **Debug** node, then trigger the inbox manually or send an event to **Get chat list**. The reply appears on **Chat list**. Expand the port in **Properties** to read the JSON.

## List order

Chats requiring attention appear first, followed by unread results, working chats, and read chats. Recently opened chats move to the top of the read group. Opening a row uses its ID, including when two chats share a title.

| Direction | Port | Data |
| --- | --- | --- |
| Input | **Source snapshot** (`snapshot`) | One adapter's full current list, marked with its source. |
| Input | **Get chat list** (`read`) | Requests the current combined list. |
| Input | **Open chat** (`open`) | The ID selected on the screen. |
| Output | **Notifications** (`notifications`) | The combined, sorted list. |
| Output | **Chat list** (`list`) | The current combined list on request. |
| Output | **Open chat** (`open`) | The selected ID with its source marker. |
