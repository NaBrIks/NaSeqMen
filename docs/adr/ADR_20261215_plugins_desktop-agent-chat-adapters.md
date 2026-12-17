# ADR_20261215_plugins: Desktop AI Agent Chat Adapters (Presence, Auto-Paths, DB Versioning, and RDS)

[Русский](ADR_20261215_plugins_desktop-agent-chat-adapters.ru.md)

- **Status:** accepted (2026-12-14)
- **Scope:** `NaSeqMen.Nodes.Codex`, `NaSeqMen.Nodes.Antigravity`, `NaSeqMen.Engine`, `NaSeqMen.Host`

---

## 1. Context and Problem

The `codex.chats` and `antigravity.chats` nodes read local conversation states from desktop agent SQLite stores (`Codex Desktop` / `ChatGPT`, `Google Antigravity`) strictly read-only (`winsqlite3.dll`, URI `?mode=ro`) and activate the selected chat via UI Automation or custom URI (`codex://threads/{id}`).

The previous implementation had four systemic limitations:

1. **No application lifecycle check:** The 2-second poll only read disk files. When an agent auto-updated or closed, the disk database remained unchanged — stale chats stayed visible on `NaFlexDeck` and in the graph until manual reset/restart.
2. **Hardcoded SQLite filenames and columns:** Binding to exact filenames (`state_5.sqlite`, `thread_history_1.sqlite`, `conversation_summaries.db`) and a fixed column list made installations fragile across agent updates.
3. **Dependence on default paths:** Custom profiles (`--user-data-dir`, `--app-data-dir`, non-default `CODEX_HOME`, portable builds) were ignored.
4. **Insufficient multi-user isolation on RDS:** Enumerating processes by name without checking `SessionId` and token owner `SID` could match processes from `Session 0` or other users' sessions.

---

## 2. Decision

### 2.1. Proactive Lifecycle Tracking and Offline Hiding

Each adapter node (`AntigravityChatsNode`, `CodexChatsNode`) runs `ProbePresence()` on every poll cycle and tracks `(IsOnline, ProcessId, WindowHandle, DataDir)`:

- The application is considered **online** only when a main window (`MainWindowHandle != 0`) with verified process identity is found in the current user session.
- With `hideWhenOffline` enabled (`true` by default), transitioning offline immediately sets the node status to `*.app_offline` and emits an empty snapshot `[]` with `Properties["sourceOnline"] = false` into `desktop.chat-inbox`.
- **Restart & update detection:** Any change in `ProcessId`, `WindowHandle`, `DataDir`, or offline-to-online recovery forces an immediate DB re-read and snapshot republication without manual `Deploy`.
- `ChatInboxNode` tracks per-source availability, immediately hides rows of offline sources, reports live status in the editor (`Online: Codex, Antigravity` / `No chat apps running`), and publishes the map on `sources` and `onlineSources`.

### 2.2. Automatic Data Directory Discovery Without Hardcoding

Replaced hardcoded `%USERPROFILE%` paths with `DesktopProcessProbe` using a priority chain:

| Priority | Path Source | Purpose |
| --- | --- | --- |
| 1 | Explicit node `dataDirectory` parameter | Manual user override |
| 2 | Live process inspection (PEB env vars `CODEX_HOME` / `ANTIGRAVITY_APP_DATA_DIR` / `GEMINI_HOME` / `USERPROFILE`, CLI flags `--codex-home`, `--app-data-dir`, `--import=file:///...`, `--user-data-dir`, portable subfolders next to `.exe`) | Automatic detection of custom launch profiles |
| 3 | Last discovered process path cache (`_cachedDataDir`) | Preserves active directory across agent auto-update restarts |
| 4 | `NaSeqMen.Host` environment variables | Host-level configured environment |
| 5 | Current Windows user profile | Standard first-run fallback |

### 2.3. Schema Versioning & `N` / `N−1` Resilience

```mermaid
flowchart LR
    Dir["Data directory"] --> Scan["FindVersionedFiles: descending N + unsuffixed fallback"]
    Scan --> Open["ReadOnlySqlite (?mode=ro)"]
    Open --> Check["HasTable + PRAGMA table_info"]
    Check -->|"Minimum columns present"| DynSQL["Dynamic SELECT (optional columns -> fallback literal)"]
    Check -->|"Incompatible"| Next["Next N-1 candidate"]
    Next -->|"Exhausted"| Graceful["SqliteSchemaException -> *.schema_unsupported (no crash)"]
```

- `state_<N>.sqlite`, `thread_history_<N>.sqlite`, and `conversation_summaries_<N|vN>.db` are discovered by mask and iterated from newest to oldest.
- Tables and actual columns (`PRAGMA table_info`) are inspected before building queries; optional columns (`model`, `reasoning_effort`, `archived`, `originator`, `not_fully_idle`, `killed`, `nesting_depth`, `thread_items` table) are projected only when present.
- Auxiliary structures (`.codex-global-state.sqlite`, JSON payloads in `thread_items`, future unknown Antigravity status strings) degrade safely.
- Total schema incompatibility maps to localized status `*.schema_unsupported` without crashing the polling thread.

### 2.4. Multi-User Windows Servers (RDS / Terminal Services)

1. **Process isolation:** `DesktopProcessProbe.IsSameSessionAndUser` rejects processes with a different `SessionId` (including `Session 0` services such as `codex-windows-sandbox-service`) and verifies token `SID` (`OpenProcessToken` + `TokenUser`) matches `WindowsIdentity.GetCurrent().User`.
2. **Per-user locks and read markers:** The `CodexInbox` mutex uses session scope (`Local\NaSeqMen.Codex.<hash>`), and read-state files live under the user's `%LOCALAPPDATA%` (or alongside `NASEQMEN_WORKSPACE`).
3. **RDS interactivity limits:** When an RDP session is minimized or **Disconnected**, Windows freezes Desktop Composition and **UI Automation** trees. SQLite polling continues working, while window activation and `InvokePattern` require an active unlocked graphical session. The single `NaSeqMen.Host` tray rule is scoped per Windows user session.

---

## 3. Consequences and Trade-offs

- **Pros:** Zero manual path setup for custom profiles; no stale chats across restarts/updates; resilience against `N`/`N-1` schema changes; RDS isolation.
- **Trade-offs:** Live PEB reading requires matching process bitness (x64) and same-user standard rights (`PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ`), falling back silently down the chain when inaccessible.

---

## 4. Future Extension Points

1. **Official local agent APIs:** Prefer official local IPC/HTTP/MCP APIs when Codex Desktop or Antigravity expose them stably, before SQLite fallback.
2. **Online source indicators on `NaFlexDeck`:** Forward `onlineSources` from `Desktop Chat Inbox` over panel protocol to show live/offline icons on the hardware deck.
3. **Additional chat sources:** Integrate new desktop agents (e.g. Claude Desktop) using the shared `ChatRow` + `Properties["chatSource"]` + `Properties["sourceOnline"]` contract.
4. **Event-driven watching over polling:** Add optional `FileSystemWatcher` on `-wal` files and process start watchers to drop latency from 2 s to tens of milliseconds.
5. **UI diagnostics for RDS:** Expose `DiscoveredDataDir` and explicit offline reason (window closed / desktop locked / RDS disconnected) in the inspector.
