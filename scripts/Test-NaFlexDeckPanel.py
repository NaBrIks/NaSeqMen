"""Exercise the production Host graph against an isolated loopback panel (Python 3.11, cbor2, websockets 15)."""
import argparse
import asyncio
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import sqlite3
import subprocess
import tempfile
import urllib.request
import uuid

import cbor2
from websockets.asyncio.server import serve
from websockets.exceptions import ConnectionClosed

GRAPH = Path(__file__).resolve().parents[1] / "examples" / "naflexdeck-studio.workspace.json"
THREADS = ("271be283-ab3a-495b-bd98-f13002a54bc4", "9ec20e51-7a25-41bc-a1a2-597631379888")


def fixture_databases(directory):
    with closing(sqlite3.connect(directory / "state_5.sqlite", isolation_level=None)) as db:
        db.execute("""CREATE TABLE threads (id, name, title, archived, source, originator,
                      attached_thread_parent_id, recency_at_ms INTEGER, model TEXT, reasoning_effort TEXT)""")
        db.executemany("INSERT INTO threads VALUES (?, 'Same title', '', 0, 'vscode', 'Codex Desktop', NULL, ?, ?, ?)",
                       [(THREADS[0], 0, "gpt-6.2-sol", "xhigh"), (THREADS[1], 1, None, None)])
    with closing(sqlite3.connect(directory / "thread_history_1.sqlite", isolation_level=None)) as db:
        db.execute("CREATE TABLE thread_turns (thread_id, turn_id, rollout_ordinal INTEGER, status)")
        db.executemany("INSERT INTO thread_turns VALUES (?, 'turn-test', 1, ?)", zip(THREADS, ("completed", "failed")))
        db.execute("CREATE TABLE thread_items (thread_id, turn_id, item_id, rollout_ordinal INTEGER, item_type, item_json, "
                   "PRIMARY KEY (thread_id, turn_id, item_id))")
    with closing(sqlite3.connect(directory / ".codex-global-state.sqlite", isolation_level=None)) as db:
        db.execute("CREATE TABLE settings (scope TEXT, key TEXT, value TEXT)")
        db.execute("INSERT INTO settings VALUES ('global','electron-thread-read-state-v1', ?)", (read_state(THREADS),))


def read_state(unread):
    return json.dumps({"version": 1, "unreadByIdentity": {"fixture-account": {"local:fixture": unread}}})


class Panel:
    def __init__(self, token):
        self.token = token
        self.seen = asyncio.Queue()
        self.profile = "studio"
        self.theme = "dark"
        self.generation = 1
        self.reject_revision_once = False
        self.ws = None
        self.drop_select_reply = False
        self.drop_theme_reply = False
        self.drop_snapshot_at = None

    async def state(self, request=0):
        revision = 1 if self.reject_revision_once else 2
        self.reject_revision_once = False
        await self.ws.send(cbor2.dumps([1, 15, dict(request=request, ok=True, error="", device="loopback-test",
            profile=self.profile, revision=revision, generation=self.generation, profiles=["studio", "desk"],
            channels=["notifications", "open", "trigger"], theme=self.theme)]))

    async def action(self, channel, value, generation=None):
        await self.ws.send(cbor2.dumps([1, 16, dict(profile=self.profile, generation=generation or self.generation,
                                                     channel=channel, value=value)]))

    async def handle(self, ws):
        assert ws.request.path == "/ws" and ws.request.headers["Authorization"] == "Bearer " + self.token
        self.ws = ws
        self.generation = 1
        staged = []
        staged_total = None
        offsets = []
        await ws.send(cbor2.dumps([1, 0, "NaFlexDeck"]))
        while True:
            try:
                frame = await ws.recv()
            except ConnectionClosed:
                return
            version, op, data = cbor2.loads(frame)
            assert version == 1 and data["request"] > 0
            if op == 13:
                assert data["generation"] == self.generation
                if data["profile"] != self.profile:
                    self.profile = data["profile"]
                    self.generation += 1
                    staged_total = None
                if self.drop_select_reply:
                    self.drop_select_reply = False
                    await self.seen.put((op, data))
                    await ws.close()
                    return
            elif op == 14:
                assert (data["channel"], data["profile"], data["generation"]) == (
                    "notifications", self.profile, self.generation)
                assert set(data) == {"request", "profile", "generation", "channel", "offset", "total", "value"}
                offset, total, chunk = data["offset"], data["total"], data["value"]
                if offset == self.drop_snapshot_at:
                    self.drop_snapshot_at = None
                    await ws.close()
                    return
                if offset == 0:
                    staged, staged_total, offsets = [], total, []
                assert total == staged_total and offset == len(staged)
                assert 0 < len(chunk) <= 10 and offset + len(chunk) <= total or offset == total == len(chunk) == 0
                staged.extend(chunk)
                offsets.append(offset)
                if len(staged) < total:
                    await self.state(data["request"])
                    continue
                assert len({row["id"] for row in staged}) == total
                data = dict(data, value=staged, offsets=offsets)
                staged_total = None
            elif op == 17:
                assert set(data) == {"request", "theme"}
                assert data["theme"] in ("light", "cream", "emerald", "dark")
                self.theme = data["theme"]
                if self.drop_theme_reply:
                    self.drop_theme_reply = False
                    await self.seen.put((op, data))
                    await ws.close()
                    return
            else:
                assert op == 12
            await self.state(data["request"])
            await self.seen.put((op, data))

    async def next(self, expected):
        actual, data = await asyncio.wait_for(self.seen.get(), 12)
        assert actual == expected, (expected, actual, data)
        return data


def http(port, path, data=None):
    body = json.dumps(data).encode() if data is not None else None
    req = urllib.request.Request(f"http://127.0.0.1:{port}/api/{path}", data=body,
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=3) as response:
        return json.load(response)


async def until(probe):
    async with asyncio.timeout(15):
        while True:
            try:
                result = await asyncio.to_thread(probe)
                if result:
                    return result
            except OSError:
                pass
            await asyncio.sleep(0.1)


async def test(args, temp):
    panel = Panel(secrets.token_hex(16))
    panel.reject_revision_once = True
    async with serve(panel.handle, "127.0.0.1", 0) as server:
        device_port = server.sockets[0].getsockname()[1]
        with socket.socket() as free:
            free.bind(("127.0.0.1", 0))
            port = free.getsockname()[1]
        doc = json.loads(GRAPH.read_text(encoding="utf-8"))
        flow = doc["flows"][0]
        nodes = {n["id"]: n for n in flow["nodes"]}
        nodes["deck"]["parameters"].update(endpoint=f"ws://127.0.0.1:{device_port}/ws", deviceId="loopback-test")
        nodes["obs"]["parameters"].update(enabled=args.live_obs)
        flow["nodes"].append(dict(id="opened", typeId="basic.debug", parameters={}))
        # Capture the production graph's open output before handing it to the OS shell.
        edge = next(e for e in flow["edges"] if e["fromPortId"] == "open")
        assert edge["toNodeId"] == "codex" and edge["toPortId"] == "open"
        edge.update(toNodeId="opened", toPortId="in")
        for port_id in ("theme", "error"):
            node_id = f"panel-{port_id}"
            flow["nodes"].append(dict(id=node_id, typeId="basic.debug", parameters={}))
            flow["edges"].append(dict(id=node_id, fromNodeId="deck", fromPortId=port_id,
                                     toNodeId=node_id, toPortId="in"))
        fixture_databases(temp)
        workspace = temp / "fixture.workspace.json"
        workspace.write_text(json.dumps(doc), encoding="utf-8")
        env = dict(os.environ, NASEQMEN_WORKSPACE=str(workspace), CODEX_HOME=str(temp), NAFLEXDECK_TOKEN=panel.token,
                   NASEQMEN_PORT=str(port), NASEQMEN_CODEX_RECEIPTS=str(temp / "codex-read.json"))
        with (temp / "host.log").open("wb") as log:
            proc = subprocess.Popen([str(args.host.resolve()), "--no-tray"], cwd=args.host.resolve().parent,
                                    env=env, stdout=log, stderr=log, creationflags=subprocess.CREATE_NO_WINDOW)
            try:
                await until(lambda: http(port, "state"))
                await panel.next(12)
                await until(lambda: any(e["nodeId"] == "panel-error" and e["payload"] == "naflexdeck.unsupportedRevision"
                                        for e in http(port, "debug")))
                await panel.next(12)
                rows = (await panel.next(14))["value"]
                ids = [hashlib.sha256((thread + "/turn-test").encode()).hexdigest() for thread in THREADS]
                assert [(r["id"], r["title"], r["state"]) for r in rows] == [
                    (ids[1], "Same title", "attention"), (ids[0], "Same title", "ready")]
                assert [(r["model"], r["reasoningEffort"]) for r in rows] == [("", ""), ("gpt-6.2-sol", "xhigh")]

                with closing(sqlite3.connect(temp / "state_5.sqlite", isolation_level=None)) as db:
                    db.execute("UPDATE threads SET model = ?, reasoning_effort = ? WHERE id = ?",
                               ("gpt-6.1-terra", "medium", THREADS[0]))
                rows[1].update(model="gpt-6.1-terra", reasoningEffort="medium")
                assert (await panel.next(14))["value"] == rows, "Model change on the same turn reaches the panel"
                print("PASS: revision 1 is rejected. Revision 2 delivers empty and populated model fields and model-only changes.")

                def theme_events():
                    return [e for e in http(port, "debug") if e["nodeId"] == "panel-theme"]

                async def interact(action, data=None):
                    assert await asyncio.to_thread(http, port, "nodes/deck/interact", dict(action=action, data=data)) == {"ok": True}

                await until(theme_events)
                assert [e["payload"] for e in theme_events()] == ["dark"]
                for count, scheme in enumerate(("light", "cream", "emerald", "dark", "dark"), start=2):
                    await interact("setTheme", scheme)
                    assert (await panel.next(17))["theme"] == scheme
                    await until(lambda: len(theme_events()) == count)
                    assert theme_events()[-1]["payload"] == scheme
                await interact("setTheme", "unknown")
                await until(lambda: any(e["nodeId"] == "panel-error" and e["payload"] == "naflexdeck.unknownTheme"
                                        for e in http(port, "debug")))
                panel.theme = "cream"
                await panel.state()
                await until(lambda: len(theme_events()) == 7)
                await interact("read")
                await panel.next(12)
                await until(lambda: len(theme_events()) == 8)
                assert [e["payload"] for e in theme_events()][-2:] == ["cream", "cream"]
                assert [e["payload"] for e in http(port, "debug") if e["topic"] == "naflexdeck.theme"][-2:] == ["cream", "cream"]
                assert panel.generation == 1 and panel.profile == "studio"

                with closing(sqlite3.connect(temp / "thread_history_1.sqlite", isolation_level=None)) as db:
                    db.execute("UPDATE thread_turns SET status = 'inProgress' WHERE thread_id = ?", (THREADS[0],))
                rows[1]["state"] = "working"
                assert (await panel.next(14))["value"] == rows
                with closing(sqlite3.connect(temp / ".codex-global-state.sqlite", isolation_level=None)) as db:
                    db.execute("UPDATE settings SET value = ?", (read_state(THREADS[:1]),))
                rows[0]["state"] = "read"
                rows.reverse()
                assert (await panel.next(14))["value"] == rows, "Read completion moved below working chat"
                assert await asyncio.to_thread(http, port, "nodes/desk/trigger", {}) == {"ok": True}
                assert (await panel.next(13))["profile"] == "desk"
                assert (await panel.next(14))["value"] == rows
                panel.profile = "studio"
                panel.generation += 1
                await panel.state()
                assert (await panel.next(14))["value"] == rows
                await panel.action("open", ids[1], generation=1)
                await panel.action("open", ids[0])
                def opened():
                    return [entry for entry in http(port, "debug") if entry["nodeId"] == "opened"]
                entries = await until(opened)
                assert [entry["payload"] for entry in entries] == [ids[0]]
                props = entries[0]["properties"]
                assert props["profileId"] == "studio" and props["generation"] == 3 and props["deviceId"] == "loopback-test"
                if args.live_obs:
                    await until(lambda: any(e.get("payload", {}).get("connected") is True for e in
                                            http(port, "debug") if e["nodeId"] == "result"))
                    await panel.action("trigger", "obs.version")
                    def version():
                        for e in http(port, "debug"):
                            if e["nodeId"] == "result" and e.get("topic") == "obs.response":
                                p = e["payload"]
                                if p["ok"] and p["requestType"] == "GetVersion":
                                    return p["responseData"]["obsVersion"]
                    print("OBS GetVersion via graph:", await until(version))
                await panel.ws.close()
                await panel.next(12)
                assert (await panel.next(14))["value"] == rows
                await panel.action("open", ids[1])
                replay = await until(lambda: entries if len(entries := opened()) == 2 else None)
                assert replay[-1]["properties"]["panelSession"] != props["panelSession"]
                panel.drop_select_reply = True
                await asyncio.to_thread(http, port, "nodes/desk/trigger", {})
                assert (await panel.next(13))["profile"] == "desk"
                await panel.next(12)
                fresh = await panel.next(14)
                assert fresh["profile"] == "desk" and fresh["value"] == rows
                panel.drop_theme_reply = True
                await interact("setTheme", "emerald")
                assert (await panel.next(17))["theme"] == "emerald"
                await panel.next(12)
                assert (await panel.next(14))["profile"] == "desk"
                await until(lambda: theme_events()[-1]["payload"] == "emerald")

                older = str(uuid.uuid4())
                newer = [str(uuid.uuid4()) for _ in range(26)]
                older_id = hashlib.sha256(f"{older}/turn-test".encode()).hexdigest()
                panel.drop_snapshot_at = 10
                with closing(sqlite3.connect(temp / "state_5.sqlite")) as db, db:
                    db.execute("ATTACH ? AS history", (str(temp / "thread_history_1.sqlite"),))
                    db.executemany("INSERT INTO threads VALUES (?, 'Chat', '', 0, 'vscode', 'Codex Desktop', NULL, ?, NULL, NULL)",
                                   [(older, -1), *((thread, i+2) for i, thread in enumerate(newer))])
                    db.executemany("INSERT INTO history.thread_turns VALUES (?, 'turn-test', 1, ?)",
                                   [(older, "inProgress"), *((thread, "completed") for thread in newer)])
                    db.execute("INSERT INTO history.thread_items VALUES (?, 'turn-test', 'call_test', 2, 'agentMessage', ?)",
                               (older, json.dumps(dict(delivery="async", questions=[{}, {}]))))
                await panel.next(12)
                complete = await panel.next(14)
                first = complete["value"]
                assert len(first) == len(newer) + 3 and complete["offsets"] == [0, 10, 20]
                assert first[0]["id"] == older_id and first[0]["state"] == "attention"
                distant = first[-1]["id"]
                await panel.action("open", distant)
                await until(lambda: opened()[-1]["payload"] == distant)

                def answer(index, status=None):
                    question_id = json.dumps(["request_user_input_async", "call_test", index])
                    reply = dict(questionItemId=question_id, answer="Yes")
                    reply = json.dumps([reply] if status is None else reply)
                    content = "<send_user_message_question_reply>\n" + reply + "\n</send_user_message_question_reply>"
                    text = [dict(type="text", text=content)]
                    kind = "userMessage" if status is None else "steeringUserMessage"
                    item = json.dumps(dict(content=text) if status is None else dict(input=text, status=status))
                    with closing(sqlite3.connect(temp / "thread_history_1.sqlite", isolation_level=None)) as db:
                        db.execute("INSERT OR REPLACE INTO thread_items VALUES (?, 'turn-test', ?, ?, ?, ?)",
                                   (older, f"reply-{index}", 3+index, kind, item))

                answer(0)
                partial = await asyncio.to_thread(http, port, "plugins/naseqmen.codex/snapshot", {})
                assert next(row for row in partial["notifications"] if row["id"] == older_id)["state"] == "attention"
                answer(1, "pending")
                pending = await asyncio.to_thread(http, port, "plugins/naseqmen.codex/snapshot", {})
                assert next(row for row in pending["notifications"] if row["id"] == older_id)["state"] == "attention"
                answer(1, "accepted")
                answered = (await panel.next(14))["value"]
                assert next(row for row in answered if row["id"] == older_id)["state"] == "working"
                with closing(sqlite3.connect(temp / "thread_history_1.sqlite", isolation_level=None)) as db:
                    db.execute("INSERT INTO thread_items VALUES (?, 'turn-test', 'call_skipped', 5, 'agentMessage', ?)",
                               (older, json.dumps(dict(delivery="async", questions=[{}]))))
                waiting_again = (await panel.next(14))["value"]
                assert next(row for row in waiting_again if row["id"] == older_id)["state"] == "attention"
                with closing(sqlite3.connect(temp / "thread_history_1.sqlite", isolation_level=None)) as db:
                    db.execute("UPDATE thread_turns SET status = 'completed' WHERE thread_id = ?", (older,))
                completed_without_reply = (await panel.next(14))["value"]
                assert next(row for row in completed_without_reply if row["id"] == older_id)["state"] == "ready"
                with closing(sqlite3.connect(temp / "state_5.sqlite", isolation_level=None)) as db:
                    db.execute("UPDATE threads SET archived = 1")
                empty = await panel.next(14)
                assert empty["value"] == [] and empty["offsets"] == [0]
                print("PASS: pending questions, accepted steering replies and completion without a reply.")
                print("PASS: complete 29-row snapshot after a disconnect mid-write, exact distant ID, and empty snapshot.")
                print("PASS: authorized CBOR; identical chat titles; changed notification delivered; host and panel profile changes; "
                      "stale generation ignored; exact open ID; fresh snapshot without replaying an unacknowledged select.")
                print("PASS: four color schemes, rejected unknown scheme, local change, explicit read and reconnection without replay.")
            finally:
                proc.terminate()
                proc.wait(8)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", type=Path)
    parser.add_argument("--live-obs", action="store_true", help="run a read-only GetVersion via the local OBS")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="naflexdeck-host-") as td:
        asyncio.run(test(options, Path(td)))
