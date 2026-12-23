# External Chat Agent

**External Chat Agent** connects NaSeqMen to any external agent hub or AI orchestrator that implements the universal `schemaVersion: 1` chat contract over local WebSocket or HTTP. Unlike local database readers, this node receives authoritative chat states (`working`, `attention`, `ready`, `read`), push updates, and clean window/UI focus activation directly from the agent without reading SQLite databases or automating windows.

## Connection & Discovery

- **Runtime Discovery File (`runtimeJsonPath`)**: Optional path to a `runtime.json` file (supports `%ENV%` expansion, e.g. `%LOCALAPPDATA%\SPLA\runtime.json`). When the file appears, the node reads `wsUrl`, `chatsUrl`, `url`, `token`, and `source` (`id`, `name`) automatically. When the file is removed on shutdown, the node marks the source offline cleanly.
- **WebSocket URL (`wsUrl`) / HTTP Fallback URL (`httpUrl`)**: Optional explicit endpoints used when `runtimeJsonPath` is empty or unavailable.
- **Token Environment Variable (`tokenEnv`)**: Optional environment variable containing a Bearer token sent as `Authorization: Bearer <token>`.
- **Active chats only (`activeOnly`)**: Appends `?activeOnly=true` so the hub omits sleeping conversations.

## Ports

| Direction | Port | Type | Meaning |
| --- | --- | --- | --- |
| Input | **Read list** (`read`) | Event | Re-emits the current cached snapshot or queries HTTP fallback. |
| Input | **Open chat** (`open`) | String | Sends `{ "cmd": "open", "id": "<id>" }` over WebSocket (or `POST <httpUrl>/<id>/open`). |
| Input | **Stop chat** (`stop`) | String | Sends `{ "cmd": "stop", "id": "<id>" }` over WebSocket for graceful project/run stop. |
| Output | **Notifications** (`notifications`) | Object | Sorted `ChatRow[]` feed compatible with **Desktop Chat Inbox** and **Chat Panel Monitor**. |
