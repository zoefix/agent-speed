#!/usr/bin/env python3
"""PI-Desktop fixtures (METRICS 4.13 *PI-Desktop*).

  python3 -E -s spec/tools/pi_desktop_fixtures.py [FIXTURES_DIR]

FIXTURES_DIR/pi-desktop/data plays a PI-Desktop data folder (`~/.pi-desktop`): transcripts in `sessions`, the files
beside them that discovery skips, and a synthetic `pi.sqlite`. `pi-desktop/before` holds an earlier version of one
transcript, which PI-Desktop then replaced. Lines have the shape PI-Desktop 0.26 writes; every id, path and text is
synthetic. `9f3c1a52-….jsonl` is the session the reporter of issue #138 made for this purpose, kept byte for byte (this
script never writes it). Writes FIXTURES_DIR/pi-desktop-expected.json after the hand-computed values below are asserted
against the reference (pi_desktop_reference.py).
"""
import json
import os
import shutil
import sqlite3
import sys
from datetime import datetime, timezone

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import pi_desktop_reference as desktop  # noqa: E402
from tool_actions import sha16  # noqa: E402

DAY = datetime(2026, 12, 2, tzinfo=timezone.utc)
DATA = "pi-desktop/data"
SESSIONS = DATA + "/sessions/"
SAMPLE = SESSIONS + "9f3c1a52-6c1e-4f0a-9a1d-2b7c4d5e6f70.jsonl"
TIMING, STATES, AGENTS, OPERATIONS, FORK, TYPES, LEGACY, STORAGE, REWRITTEN, NATIVE = (
    SESSIONS + "%s-0000-4000-8000-000000000001.jsonl" % n for n in (
        "71e10001", "57a7e002", "a6e70003", "09e70004", "f0420005", "7a9e0006", "1e6a0007", "570a0008", "4e340009",
        "9a71000a"))
BEFORE = REWRITTEN.replace(DATA + "/sessions", "pi-desktop/before")
ORDER = [SAMPLE, TIMING, STATES, AGENTS, OPERATIONS, FORK, TYPES, LEGACY, STORAGE, REWRITTEN, NATIVE]
STRAYS = [TIMING + ".layout", TIMING[:-1] + ".tmp", SESSIONS + ".hidden.jsonl",
          TIMING.replace(".jsonl", ".inflight.json"), TIMING.replace(".jsonl", ".revisions.jsonl")]
LARGE, MINI = "nova-large", "nova-mini"


def ms(clock):
    """'09:00:01.050' on the fixture day -> Unix ms."""
    h, m, s = clock.split(":")
    return int(DAY.timestamp() * 1000) + (int(h) * 3600 + int(m) * 60) * 1000 + round(float(s) * 1000)


def iso(clock):
    t = ms(clock)
    return datetime.fromtimestamp(t // 1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.") + "%03dZ" % (t % 1000)


def usage(op, fresh, output, read=0, write=0, reasoning=0, model=LARGE, call=None, **extra):
    """A `usage` object; `call` = (durationMs, firstTokenMs, stopReason), None members left out."""
    out = {"aggregation": "operation", "inputTokens": fresh, "outputTokens": output, "cacheReadTokens": read,
           "cacheWriteTokens": write, "reasoningTokens": reasoning, "totalTokens": fresh + output + read + write,
           "usageOrigin": "pi", "costStatus": "unknown", "providerId": "33333333-4444-4555-8666-777777777777"}
    if op is not None:
        out["operationId"] = op
    if model is not None:
        out["modelId"] = model
    if call is not None:
        out["modelCall"] = {k: v for k, v in zip(("durationMs", "firstTokenMs", "stopReason"), call) if v is not None}
    out.update(extra)
    return out


class Log:
    """One transcript; row ids count up."""

    def __init__(self, session, created=None, header=None):
        self.rows, self.lines = 0, []
        first = {"type": "session", "schema": 2, "sessionId": session, "createdAt": iso(created)} if created else {}
        self.add(header if header is not None else first)

    def add(self, obj):
        self.lines.append(json.dumps(obj, ensure_ascii=False, separators=(",", ":")))
        return self

    def raw(self, text):
        self.lines.append(text)
        return self

    def patch(self, old, new):
        """Rewrites the last line's text where the bytes are the test."""
        assert old in self.lines[-1], old
        self.lines[-1] = self.lines[-1].replace(old, new)
        return self

    def message(self, role, clock, meta=None, blocks=None, row=None, **extra):
        self.rows += 1
        obj = {"type": "message", "role": role, "id": row or "row-%02d" % self.rows, "createdAt": iso(clock)}
        obj.update(extra)
        obj["meta"] = {"status": "complete"} if meta is None else meta
        obj["blocks"] = [{"type": "text", "text": "…"}] if blocks is None else blocks
        return self.add(obj)

    def user(self, clock, **meta):
        return self.message("user", clock, dict({"status": "complete"}, **meta))

    def answer(self, clock, use=None, whole=None, stream=None, status="complete", row=None, model=LARGE, **meta):
        fields = {"status": status}
        if model is not None:
            fields["modelId"] = model
        fields.update(meta)
        for name, value in (("responseDurationMs", whole), ("modelStreamDurationMs", stream), ("usage", use)):
            if value is not None:
                fields[name] = value
        return self.message("assistant", clock, fields, row=row)

    def tool(self, clock, name, call, args, done=None, took=None, status="success", details=None, row_error=False,
             block_error=False, **meta):
        block = {"type": "tool_call", "callId": call, "name": name, "args": args, "status": status}
        if details is not None:
            block["result"] = {"content": [], "details": details}
        if done is not None:
            block["completedAt"] = iso(done)
        if took is not None:
            block["durationMs"] = took
        if block_error:
            block["isError"] = True
        extra = {"toolName": name}
        if row_error:
            extra["isError"] = True
        return self.message("tool", clock, dict({"status": "complete"}, **meta), [block], row=call, **extra)

    def compaction(self, clock, row, use=None, model=LARGE):
        obj = {"type": "compaction", "id": row, "summary": "…", "throughMessageId": "row-01", "tokensBefore": 1,
               "createdAt": iso(clock)}
        if use is not None:
            obj["usage"] = use
        if model is not None:
            obj["modelId"] = model
        return self.add(obj)


def session_id(name):
    return os.path.basename(name)[:-len(".jsonl")]


def timing():
    log = Log(session_id(TIMING), "09:00:00.000").user("09:00:01.000")
    log.answer("09:00:03.000", usage("t-1", 1000, 200, 500, 50, 120, call=(4000, 1500, "stop")), 4001.7, 2600,
               model="nova-alias")
    log.answer("09:00:10.000", usage("t-2", 10, 20), 2500.9, 2100.4)
    log.answer("09:00:20.000", usage("t-3", 10, 30, call=(3000, 3500, "stop")))
    log.answer("09:00:30.000", usage("t-4", 10, 40, model=None), None, 1800)
    log.answer("09:00:40.000", usage("t-5", 10, 50, model=None), model=None)
    log.answer("09:00:50.000", usage("t-6", 10, 60, call=(2000, 0, "stop")), 2000, 9000)
    log.answer("09:01:00.000", usage("t-7", 10, 70, call=("900", 10, "stop")), -5, True)
    log.answer("09:01:10.000", usage("t-8", 10, 80, call=(None, 100, "stop")), 1000)
    log.answer("09:01:20.000", usage("t-9", 10, 90), 7, 500).patch('"responseDurationMs":7', '"responseDurationMs":1e999')
    return log


def states():
    log = Log(session_id(STATES), "10:00:00.000").user("10:00:01.000")
    log.answer("10:00:02.000", usage("s-1", 100, 10, call=(1500, 400, "toolUse")), 1500, 1000)
    log.tool("10:00:03.050", "Read", "call-1", {"path": "src/app.ts"}, done="10:00:03.400", took=350)
    log.patch('{"path":"src/app.ts"}', '{ "path": "src/app.ts" }')
    log.tool("10:00:03.060", "Bash", "call-2", {"command": "ls"}, took=2000, status="error", row_error=True,
             block_error=True)
    log.answer("10:00:06.000", usage("s-2", 100, 11, call=(1000, None, "toolUse")), 1000, 800)
    log.tool("10:00:07.000", "Read", "nested-1", {"path": "a"}, done="10:00:07.500", nestedParentToolCallId="call-3")
    log.tool("10:00:06.900", "RunCode", "call-3", "return 1", done="10:00:08.000", status="denied")
    log.answer("10:00:08.500", status="streaming", row="steered")
    log.user("10:00:09.000", steering=True)
    log.answer("10:00:09.500", None, None, 300, status="aborted")
    log.user("10:00:20.000")
    log.answer("10:00:21.000", usage("s-3", 100, 5, call=(500, 450, "error")), 500, 400, status="error")
    log.user("10:00:30.000")
    log.answer("10:00:31.000", usage("s-4", 100, 12, call=(1200, 300, "stop")), 1200, 1000, status="error")
    log.tool("10:00:33.000", "Task", "note-1", None)
    log.answer("10:00:34.000", usage("s-5", 100, 13, call=(1000, 200, "length")), 1000, 900)
    log.message("system", "10:00:35.000", {"modelSystem": {"version": 1, "messageJson": "{}"}}, [])
    return log


STATES_TRACE = [  # after line, phase, since, in-flight start
    (1, "idle", None), (2, "generating", "10:00:01.000"), (3, "tools", "10:00:03.000"),
    (4, "generating", "10:00:03.400"), (5, "generating", "10:00:05.060"), (6, "tools", "10:00:06.800"),
    (7, "tools", "10:00:06.800"), (8, "generating", "10:00:08.000"), (9, "generating", "10:00:08.500"),
    (10, "generating", "10:00:09.000"), (11, "idle", "10:00:09.800"), (12, "generating", "10:00:20.000"),
    (13, "idle", "10:00:21.400"), (15, "idle", "10:00:32.000"), (16, "generating", "10:00:33.000"),
    (17, "idle", "10:00:34.900"), (18, "idle", "10:00:34.900")]


def agents():
    one, two = {"parentToolCallId": "task-1", "agentName": "explore"}, {"parentToolCallId": "task-2"}
    log = Log(session_id(AGENTS), "11:00:00.000").user("11:00:01.000")
    log.answer("11:00:02.000", usage("a-1", 100, 10, call=(1500, 500, "toolUse")), 1500, 1000)
    log.answer("11:00:04.000", usage("a-2", 50, 20, model=MINI, call=(2000, 300, "toolUse")), model=MINI, **one)
    log.tool("11:00:06.100", "Grep", "sub-1", {"q": "x"}, done="11:00:07.000", **one)
    log.answer("11:00:08.000", usage("a-3", 60, 30, model=MINI, call=(1500, 200, "stop")), model=MINI, **one)
    log.tool("11:00:03.100", "Task", "task-1", {"prompt": "look"}, done="11:00:09.600",
             details={"delegationId": "del-1", "status": "completed"})
    log.answer("11:00:10.000", usage("a-4", 100, 11, call=(1000, None, "toolUse")), 1000, 1000)
    log.tool("11:00:11.100", "Task", "task-2", {"prompt": "dig"}, done="11:00:11.200",
             details={"delegationId": "del-2", "status": "running"})
    log.answer("11:00:12.000", usage("a-5", 100, 12, call=(1300, None, "stop")), 1300, 1000)
    log.answer("11:00:13.500", usage("a-6", 70, 40, model=MINI, call=(1500, None, "toolUse")), model=MINI, **two)
    log.user("11:00:16.000")
    log.answer("11:00:17.000", usage("a-7", 100, 13, call=(1200, None, "stop")), 1200, 1000)
    log.tool("11:00:15.100", "Bash", "sub-2", {"command": "make"}, done="11:00:19.000", **two)
    log.answer("11:00:20.000", usage("a-8", 80, 50, model=MINI, call=(1000, None, "stop")), model=MINI, **two)
    log.answer("11:00:22.000", usage("a-9", 90, 60, model=MINI, call=(1000, None, "toolUse")), model=MINI, **one)
    return log


AGENTS_TRACE = [
    (3, "tools", "11:00:03.000"), (4, "tools", "11:00:06.000"), (5, "generating", "11:00:07.000"),
    (6, "tools", "11:00:03.000"), (7, "generating", "11:00:09.600"), (8, "tools", "11:00:11.000"),
    (9, "generating", "11:00:11.200"), (10, "generating", "11:00:11.200"), (11, "tools", "11:00:15.000"),
    (12, "generating", "11:00:16.000"), (13, "idle", "11:00:18.000"), (14, "generating", "11:00:19.000"),
    (15, "idle", "11:00:21.000"), (16, "idle", "11:00:21.000")]


def operations():
    log = Log(session_id(OPERATIONS), "12:00:00.000").user("12:00:01.000")
    log.answer("12:00:02.000", usage(None, 999, 999, 999, 999, model=None, aggregation="aggregate", operations=[
        usage("o-1", 100, 40, 10, 5, 8, call=(900, 100, "stop")), usage("o-2", 200, 50, model=MINI, call=(800, None, "toolUse")),
        usage(None, 7, 7), "junk"]), 3000, 2500)
    log.tool("12:00:05.000", "ImageGen", "call-9", {"items": []}, done="12:00:09.000", details={"operations": [
        {"index": 0, "text": [], "usage": usage("img-1", 40, 1200, model="pixel-1")},
        {"index": 1, "text": [], "usage": usage("img-2", 41, 1100, model="pixel-1")},
        {"index": 2, "text": []}, {"index": 3, "usage": usage(None, 5, 5)}, 4]})
    log.answer("12:00:10.000", usage(None, 1, 1, aggregation="aggregate",
                                     operations=[usage("o-3", 300, 60, call=(1000, 200, "stop"))]), 1000, 800)
    log.compaction("12:00:12.000", "cmp-1", {"input": 3000, "output": 400, "cacheRead": 1000, "cacheWrite": 200,
                                             "cacheWrite1h": 150, "reasoning": 100, "totalTokens": 4600,
                                             "desktopUsage": usage("cmp-op", 3000, 400, 1000, 200)})
    log.compaction("12:00:13.000", "cmp-2")
    log.answer("12:00:14.000", usage("o-4", 0, 0, reasoning=9, call=(100, None, "stop")), 100, 100)
    log.answer("12:00:15.000", usage("o-5", 10, 1, call=(400, None, "stop")), 400, 300, row="grows")
    log.answer("12:00:15.000", usage("o-5", 10, 21, call=(600, None, "stop")), 600, 500, row="grows")
    log.answer("12:59:59.000", usage("o-6", 400, 70, call=(1000, None, "stop")), 1000, 700, row="late")
    return log


def fork():
    """A fork of the session above, made at 13:00:00.500: new row ids, the original times and usage."""
    log = Log(session_id(FORK), "13:00:00.500")
    log.message("user", "12:00:01.000", row="copy-1")
    log.answer("12:00:10.000", usage("o-3", 300, 60, call=(1000, 200, "stop")), 1000, 800, row="copy-2")
    log.answer("12:59:58.400", usage("o-old", 1, 1, call=(100, None, "stop")), 100, 100, row="copy-3")
    log.answer("12:59:59.000", usage("o-6", 400, 70, call=(1000, None, "stop")), 1000, 700, row="copy-4")
    log.message("user", "13:00:01.000", row="new-1")
    log.answer("13:00:02.000", usage("f-1", 500, 80, call=(1500, 400, "stop")), 1500, 1000, row="new-2")
    return log


def types():
    log = Log(session_id(TYPES), "14:00:00.000")
    log.raw("not json").raw("[1,2]").raw('{"type":"message","id":"nan","createdAt":"%s","meta":NaN}' % iso("14:00:01.000"))
    log.add({"type": "message", "role": "user", "createdAt": iso("14:00:02.000")})
    log.add({"type": "message", "role": "user", "id": 7, "createdAt": iso("14:00:02.000")})
    log.add({"type": "message", "role": "user", "id": "no-time"})
    log.add({"type": "message", "role": "user", "id": "bad-time", "createdAt": "yesterday"})
    log.add({"type": "tool_review_state", "messageId": "x", "snapshotId": "y", "state": "kept"})
    log.add({"type": "revision", "id": "z", "createdAt": iso("23:00:00.000")})
    log.add({"type": "session", "schema": 2, "sessionId": "again", "createdAt": iso("23:00:00.000")})
    log.message("user", "14:00:03.000", "meta", {"type": "text"})
    log.message("assistant", "14:00:04.000", {"status": 5, "modelId": 6, "usage": [1]}, "blocks")
    log.answer("14:00:05.000", {"operationId": "", "inputTokens": "12", "outputTokens": 12.9, "cacheReadTokens": -7,
                                "cacheWriteTokens": None, "reasoningTokens": True, "modelId": "", "operations": {},
                                "modelCall": []}, 1500.5, row="odd")
    log.message("tool", "14:00:07.000", {}, ["x", {"type": "text"}, {"type": "tool_call", "callId": 7, "name": "Bash",
                                                                     "completedAt": "soon", "durationMs": 1000,
                                                                     "result": {"details": {"operations": {}}}}])
    log.tool("14:00:09.000", None, "call-x", {}, took=1000)
    log.message("tool", "14:00:11.000", {}, [])
    log.compaction("14:00:12.000", "cmp-x", [1])
    log.answer("14:00:13.000", usage("y-1", 1e20, 10, call=(1000, None, "stop")), 1000, 1000)
    return log


def legacy():
    """Schema 1, before operation ids and `modelCall`: keys from the row ids, stop reasons from the status."""
    log = Log(session_id(LEGACY), header={"type": "session", "schema": 1, "sessionId": session_id(LEGACY),
                                          "createdAt": iso("15:00:00.000")}).user("15:00:01.000")
    log.answer("15:00:02.000", usage(None, 100, 10), 1500, 1000, row="old-1")
    log.tool("15:00:03.100", "Bash", "call-1", {"command": "ls"}, done="15:00:04.000", took=900)
    log.answer("15:00:05.000", usage(None, 100, 11), 1500, 1000, status="aborted", row="old-2")
    log.answer("15:00:07.000", usage(None, 100, 12), 1500, 1000, status="error", row="old-3")
    return log


def storage():
    """A file whose session header was lost: no creation time, so nothing in it is copied history."""
    log = Log(None, header={"type": "storage", "schema": 2})
    log.answer("08:00:00.000", usage("h-1", 100, 10, call=(1000, None, "stop")), 1000, 1000)
    log.user("16:00:00.000")
    return log


def rewritten(before):
    """Before: a sub-agent works in the background. After: it has ended (its `Task` row is replaced) and the answer
    was regenerated (`w-2` is gone)."""
    task = {"parentToolCallId": "task-9"}
    log = Log(session_id(REWRITTEN), "17:00:00.000").user("17:00:01.000")
    log.answer("17:00:02.000", usage("w-1", 100, 10, call=(1500, None, "toolUse")), 1500, 1000, row="main-1")
    log.tool("17:00:03.100", "Task", "task-9", {"prompt": "dig"}, done="17:00:03.200",
             details={"delegationId": "del-9", "status": "running" if before else "completed"})
    if before:
        log.answer("17:00:04.000", usage("w-2", 100, 20, call=(1000, None, "stop")), 1000, 800, row="main-2")
    log.answer("17:00:05.000", usage("w-3", 100, 30, model=MINI, call=(2000, None, "toolUse")), row="sub-1", model=MINI,
               **task)
    if not before:
        log.answer("17:00:08.000", usage("w-4", 100, 40, model=MINI, call=(1000, None, "stop")), row="sub-2", model=MINI,
                   **task)
        log.answer("17:00:20.000", usage("w-5", 100, 50, call=(1000, None, "stop")), 1000, 800, row="main-3")
    return log


def native():
    """A session in Pi's own format in the same folder (a user's copy): its first line decides."""
    log = Log(None, header={"type": "session", "version": 3, "id": "pi-1", "timestamp": iso("18:00:00.000"),
                            "cwd": "/work/native"})
    log.add({"type": "message", "id": "e1", "parentId": None, "timestamp": iso("18:00:01.000"),
             "message": {"role": "user", "content": "…", "timestamp": ms("18:00:01.000")}})
    log.add({"type": "message", "id": "e2", "parentId": "e1", "timestamp": iso("18:00:03.000"), "message": {
        "role": "assistant", "content": [{"type": "text", "text": "…"}], "api": "nova", "provider": "nova",
        "model": LARGE, "usage": {"input": 100, "output": 25, "cacheRead": 0, "cacheWrite": 0},
        "stopReason": "stop", "timestamp": ms("18:00:01.100"), "durationMs": 1800}})
    return log


def write(path, log):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write("".join(text + "\n" for text in log.lines).encode("utf-8"))


def write_database(path):
    """The two tables the reader queries, with the columns it must not need, in WAL mode as PI-Desktop leaves it."""
    db = sqlite3.connect(path)
    db.execute("PRAGMA journal_mode=WAL")
    db.executescript("""
        CREATE TABLE projects (id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, name TEXT NOT NULL);
        CREATE TABLE sessions (id TEXT PRIMARY KEY, title TEXT NOT NULL DEFAULT '',
          project_id INTEGER REFERENCES projects(id) ON DELETE SET NULL, provider_id TEXT, model_id TEXT,
          mode TEXT NOT NULL DEFAULT 'agent', thinking_level TEXT NOT NULL DEFAULT 'off');
        CREATE TABLE turns (id TEXT PRIMARY KEY, session_id TEXT NOT NULL, usage_json TEXT);""")
    db.executemany("INSERT INTO projects VALUES (?, ?, ?)", [(1, "/Users/dev/work/example-repo", "example-repo"),
                                                             (2, "C:\\work\\atlas", "atlas")])
    db.executemany("INSERT INTO sessions (id, project_id, thinking_level) VALUES (?, ?, ?)", [
        (session_id(SAMPLE), 1, "high"), (session_id(TIMING), 2, "omit"), (session_id(STATES), None, "off"),
        (session_id(REWRITTEN), 2, "xhigh")])
    db.execute("INSERT INTO turns VALUES ('turn-1', ?, '{\"inputTokens\": 1, \"outputTokens\": 1, \"totalTokens\": 2}')",
               (session_id(SAMPLE),))
    db.commit()
    db.execute("PRAGMA wal_checkpoint(TRUNCATE)")
    db.close()
    for leftover in (path + "-wal", path + "-shm"):  # macOS's SQLite keeps them
        if os.path.exists(leftover):
            os.remove(leftover)


def response(key, start, end, first, total, read, write_, out, reasoning, model=LARGE, hour=0):
    return {"key": "pi-desktop:" + key, "startMs": ms(start) if start else None, "endMs": ms(end),
            "firstMs": ms(first) if first else None, "input": total, "cachedInput": read, "cacheWriteInput": write_,
            "cacheWrite1hInput": hour, "output": out, "reasoning": reasoning, "model": model, "provider": None,
            "fast": False, "final": True}


def action(tool, value, call, result, failed, model=LARGE):
    return {"tool": tool, "digest": sha16(value), "callMs": ms(call), "resultMs": ms(result), "failed": failed,
            "model": model}


def sample_response(key, start, end, total, read, write_, out, reasoning, model):
    """The reporter's session is of 2026-01-05."""
    shift = int((datetime(2026, 1, 5, tzinfo=timezone.utc) - DAY).total_seconds() * 1000)
    row = response(key, start, end, None, total, read, write_, out, reasoning, model)
    return dict(row, startMs=row["startMs"] + shift, endMs=row["endMs"] + shift)


SAMPLE_CALL = int(datetime(2026, 1, 5, 9, 0, 4, tzinfo=timezone.utc).timestamp() * 1000)

# Written by hand from METRICS 4.13, 6.10 and EXECUTION-MODES; the reference must agree before anything is written.
HAND = {
    SAMPLE: dict(project="example-repo", model="example-model-b", phase="idle", malformedLines=0, responses=[
        sample_response("0b1b2c3d-0000-4000-8000-000000000001", "09:00:03.000", "09:00:04.500", 2000, 800, 0, 300, 180,
                        "example-model-a"),
        sample_response("0b1b2c3d-0000-4000-8000-000000000002", "09:00:06.000", "09:00:08.100", 4500, 1800, 100, 420, 0,
                        "example-model-a"),
        sample_response("0b1b2c3d-0000-4000-8000-000000000003", "09:00:12.000", "09:00:12.900", 5700, 2600, 0, 90, 0,
                        "example-model-b")],
        actions=[{"tool": "Bash", "digest": sha16('{"command":"ls"}'), "callMs": SAMPLE_CALL,
                  "resultMs": SAMPLE_CALL + 40, "failed": False, "model": "example-model-a"}]),
    TIMING: dict(project="atlas", model=LARGE, phase="idle", phaseSinceMs=ms("09:01:20.500"),
                 lastLineMs=ms("09:01:20.500"), malformedLines=0, actions=[], responses=[
                     # D 4000, M 2600: the stream opened 1.4 s after the dispatch.
                     response("t-1", "09:00:01.600", "09:00:05.600", "09:00:03.100", 1550, 500, 50, 200, 120),
                     response("t-2", "09:00:09.600", "09:00:12.100", None, 10, 0, 0, 20, 0),
                     response("t-3", "09:00:20.000", "09:00:23.000", None, 10, 0, 0, 30, 0),
                     response("t-4", None, "09:00:31.800", None, 10, 0, 0, 40, 0),
                     response("t-5", None, "09:00:40.000", None, 10, 0, 0, 50, 0, None),
                     # Retried: M 9000 is the sum of the attempts, D 2000 the last one.
                     response("t-6", "09:00:50.000", "09:00:52.000", "09:00:50.000", 10, 0, 0, 60, 0),
                     response("t-7", None, "09:01:00.000", None, 10, 0, 0, 70, 0),
                     response("t-8", "09:01:10.000", "09:01:11.000", None, 10, 0, 0, 80, 0),
                     response("t-9", None, "09:01:20.500", None, 10, 0, 0, 90, 0)]),
    STATES: dict(project="pi-desktop", model=LARGE, phase="idle", phaseSinceMs=ms("10:00:34.900"), inFlightStartMs=None,
                 lastLineMs=ms("10:00:35.000"), malformedLines=0, responses=[
                     response("s-1", "10:00:01.500", "10:00:03.000", "10:00:01.900", 100, 0, 0, 10, 0),
                     response("s-2", "10:00:05.800", "10:00:06.800", None, 100, 0, 0, 11, 0),
                     response("s-3", None, "10:00:21.400", None, 100, 0, 0, 5, 0),
                     response("s-4", "10:00:30.800", "10:00:32.000", "10:00:31.100", 100, 0, 0, 12, 0),
                     response("s-5", "10:00:33.900", "10:00:34.900", "10:00:34.100", 100, 0, 0, 13, 0)],
                 actions=[action("Read", '{ "path": "src/app.ts" }', "10:00:03.050", "10:00:03.400", False),
                          action("Bash", '{"command":"ls"}', "10:00:03.060", "10:00:05.060", True),
                          action("RunCode", "return 1", "10:00:06.900", "10:00:08.000", True)]),
    AGENTS: dict(project="pi-desktop", model=LARGE, phase="idle", phaseSinceMs=ms("11:00:21.000"),
                 lastLineMs=ms("11:00:23.000"), malformedLines=0, responses=[
                     response("a-1", "11:00:01.500", "11:00:03.000", "11:00:02.000", 100, 0, 0, 10, 0),
                     response("a-2", "11:00:04.000", "11:00:06.000", "11:00:04.300", 50, 0, 0, 20, 0, MINI),
                     response("a-3", "11:00:08.000", "11:00:09.500", "11:00:08.200", 60, 0, 0, 30, 0, MINI),
                     response("a-4", "11:00:10.000", "11:00:11.000", None, 100, 0, 0, 11, 0),
                     response("a-5", "11:00:11.700", "11:00:13.000", None, 100, 0, 0, 12, 0),
                     response("a-6", "11:00:13.500", "11:00:15.000", None, 70, 0, 0, 40, 0, MINI),
                     response("a-7", "11:00:16.800", "11:00:18.000", None, 100, 0, 0, 13, 0),
                     response("a-8", "11:00:20.000", "11:00:21.000", None, 80, 0, 0, 50, 0, MINI),
                     response("a-9", "11:00:22.000", "11:00:23.000", None, 90, 0, 0, 60, 0, MINI)],
                 actions=[action("Task", '{"prompt":"look"}', "11:00:03.100", "11:00:09.600", False),
                          action("Task", '{"prompt":"dig"}', "11:00:11.100", "11:00:11.200", False)]),
    OPERATIONS: dict(model=LARGE, phase="idle", phaseSinceMs=ms("12:59:59.700"), malformedLines=0, responses=[
        response("o-1", None, "12:00:04.500", None, 115, 10, 5, 40, 8),
        response("o-2", None, "12:00:04.500", None, 200, 0, 0, 50, 0, MINI),
        response("img-1", None, "12:00:09.000", None, 40, 0, 0, 1200, 0, "pixel-1"),
        response("img-2", None, "12:00:09.000", None, 41, 0, 0, 1100, 0, "pixel-1"),
        response("o-3", "12:00:09.800", "12:00:10.800", "12:00:10.000", 300, 0, 0, 60, 0),
        response("cmp-1", None, "12:00:12.000", None, 4200, 1000, 200, 400, 100, LARGE, 150),
        response("o-5", "12:00:14.900", "12:00:15.500", None, 10, 0, 0, 21, 0),
        response("o-6", "12:59:58.700", "12:59:59.700", None, 400, 0, 0, 70, 0)],
        actions=[action("ImageGen", '{"items":[]}', "12:00:05.000", "12:00:09.000", False, MINI)]),
    FORK: dict(model=LARGE, phase="idle", lastLineMs=ms("13:00:03.000"), malformedLines=0, actions=[], responses=[
        response("f-1", "13:00:01.500", "13:00:03.000", "13:00:01.900", 500, 0, 0, 80, 0)]),
    TYPES: dict(model=LARGE, phase="idle", lastLineMs=ms("14:00:14.000"), malformedLines=3, actions=[], responses=[
        response("odd", "14:00:05.000", "14:00:06.500", None, 0, 0, 0, 12, 0),
        response("y-1", "14:00:13.000", "14:00:14.000", None, 10 ** 12, 0, 0, 10, 0)]),
    LEGACY: dict(model=LARGE, phase="idle", malformedLines=0, responses=[
        response("old-1", "15:00:01.500", "15:00:03.000", None, 100, 0, 0, 10, 0),
        response("old-2", None, "15:00:06.000", None, 100, 0, 0, 11, 0),
        response("old-3", None, "15:00:08.000", None, 100, 0, 0, 12, 0)],
        actions=[action("Bash", '{"command":"ls"}', "15:00:03.100", "15:00:04.000", False)]),
    STORAGE: dict(phase="generating", phaseSinceMs=ms("16:00:00.000"), inFlightStartMs=ms("16:00:00.000"), responses=[
        response("h-1", "08:00:00.000", "08:00:01.000", None, 100, 0, 0, 10, 0)]),
    REWRITTEN: dict(project="atlas", phase="idle", phaseSinceMs=ms("17:00:20.800"), responses=[
        response("w-1", "17:00:01.500", "17:00:03.000", None, 100, 0, 0, 10, 0),
        response("w-3", "17:00:05.000", "17:00:07.000", None, 100, 0, 0, 30, 0, MINI),
        response("w-4", "17:00:08.000", "17:00:09.000", None, 100, 0, 0, 40, 0, MINI),
        response("w-5", "17:00:19.800", "17:00:20.800", None, 100, 0, 0, 50, 0)]),
    NATIVE: dict(project="native", phase="idle", lastLineMs=ms("18:00:03.000")),
}
SAMPLE_TOTALS = {"input": 6900, "output": 810, "cacheRead": 5200, "cacheWrite": 100, "reasoning": 180, "total": 13010}
LEVELS = {SAMPLE: "high", TIMING: None, STATES: "off", REWRITTEN: "xhigh", FORK: None}
LEGACY_TRACE = [(3, "idle", "15:00:03.000"), (4, "generating", "15:00:04.000"), (5, "idle", "15:00:06.000")]


def data_folders():
    """Pure cases of the data folder: the variable, the pointer's document, the platform's default."""
    moved = {"version": 1, "roots": {"data": "/Volumes/Big/pi", "browser": "/Volumes/Big/pi-browser"}, "backups": []}
    mac, linux, windows = ("macos", "/Users/dev"), ("linux", "/home/dev"), ("windows", "C:\\Users\\dev")
    cases = [
        ("nothing set", linux, {}, None, "/home/dev/.pi-desktop"),
        ("the variable, trimmed", linux, {"PI_DESKTOP_DATA_DIR": " /srv/pi "}, None, "/srv/pi"),
        ("a relative variable counts as unset", mac, {"PI_DESKTOP_DATA_DIR": "pi-data"}, moved, "/Volumes/Big/pi"),
        ("a blank variable, then the pointer", mac, {"PI_DESKTOP_DATA_DIR": "  "}, moved, "/Volumes/Big/pi"),
        ("the variable before the pointer", mac, {"PI_DESKTOP_DATA_DIR": "/srv/pi"}, moved, "/srv/pi"),
        ("a pointer to a relative folder", mac, {}, {"roots": {"data": "Big/pi"}}, "/Users/dev/.pi-desktop"),
        ("a pointer without roots", mac, {}, {"roots": ["/Volumes/Big/pi"]}, "/Users/dev/.pi-desktop"),
        ("a pointer that is no object", mac, {}, ["/Volumes/Big/pi"], "/Users/dev/.pi-desktop"),
        ("Windows", windows, {}, None, "C:\\Users\\dev\\.pi-desktop"),
        ("Windows, moved to another drive", windows, {"APPDATA": "D:\\Roaming"}, {"roots": {"data": "E:/pi data"}},
         "E:/pi data"),
        ("Windows, a variable without a drive", windows, {"PI_DESKTOP_DATA_DIR": "\\pi"}, None,
         "C:\\Users\\dev\\.pi-desktop"),
        ("Linux, another config folder", linux, {"XDG_CONFIG_HOME": "/srv/cfg"}, {"roots": {"data": "/data/pi"}},
         "/data/pi")]
    out = []
    for why, (platform, home), env, pointer, want in cases:
        name = desktop.PLATFORMS[platform]
        got = desktop.data_folder(name, env, home, pointer)
        if got != want:
            sys.exit("data folder, %s: by hand %r, reference %r" % (why, want, got))
        out.append({"why": why, "platform": platform, "home": home, "env": env, "pointer": pointer, "data": want,
                    "pointerPath": desktop.pointer_path(name, env, home)})
    return out


def traces(root, name, wanted):
    out = []
    for after, phase, since in wanted:
        got = desktop.trace(root, ORDER, name, after)
        at = ms(since) if since else None
        want = {"phase": phase, "phaseSinceMs": at, "inFlightStartMs": at if phase == "generating" else None}
        if got != want:
            sys.exit("%s after line %d: by hand %r, reference %r" % (name, after, want, got))
        out.append(dict({"file": name, "afterLine": after}, **got))
    return out


def main():
    root = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else
                           os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
    if not os.path.exists(os.path.join(root, SAMPLE)):
        sys.exit("%s is missing: restore the reporter's session" % SAMPLE)
    with open(os.path.join(root, SAMPLE), "rb") as f:
        sample = f.read()
    shutil.rmtree(os.path.join(root, "pi-desktop"))
    os.makedirs(os.path.join(root, SESSIONS))
    with open(os.path.join(root, SAMPLE), "wb") as f:
        f.write(sample)
    for name, log in ((TIMING, timing()), (STATES, states()), (AGENTS, agents()), (OPERATIONS, operations()),
                      (FORK, fork()), (TYPES, types()), (LEGACY, legacy()), (STORAGE, storage()),
                      (REWRITTEN, rewritten(False)), (NATIVE, native()), (BEFORE, rewritten(True))):
        write(os.path.join(root, name), log)
    stray = Log("stray", "19:00:00.000").answer("19:00:01.000", usage("stray", 10, 10, call=(1000, None, "stop")), 1000, 900)
    for name in STRAYS:
        write(os.path.join(root, name), stray)
    write_database(os.path.join(root, DATA, "pi.sqlite"))

    raw = [json.loads(text)["meta"]["usage"] for text in sample.decode("utf-8").splitlines() if '"usage"' in text]
    totals = {k: sum(u[k + "Tokens"] for u in raw) for k in SAMPLE_TOTALS}
    if totals != SAMPLE_TOTALS:
        sys.exit("the reporter's totals: %r" % totals)

    files = {}
    parsed = desktop.read_order(root, ORDER)[0]
    parents = desktop.engine().resolve_parents(list(parsed.values()))
    for name, state in parsed.items():
        files[name] = json.loads(json.dumps(dict(desktop.file_view(state), parentFile=None)))
        if parents.get(state.path) is not None:
            sys.exit("%s has a parent" % name)
        for field, want in HAND[name].items():
            if files[name][field] != want:
                sys.exit("%s %s: by hand %s, reference %s" % (name, field, json.dumps(want),
                                                              json.dumps(files[name][field])))
    got = files[SAMPLE]["responses"]
    if (sum(r["input"] for r in got) - sum(r["cachedInput"] + r["cacheWriteInput"] for r in got),
            sum(r["output"] for r in got), sum(r["reasoning"] for r in got)) != (6900, 810, 180):
        sys.exit("the reporter's session does not give the reporter's totals")
    for name, level in LEVELS.items():
        want = {"mode": level, "evidence": "selected"} if level else None
        if files[name]["effort"] != want or any(m["effort"] for m in files[name]["responseModes"].values()):
            sys.exit("%s effort: by hand %r, reference %r" % (name, want, files[name]["effort"]))

    discovered = sorted(desktop.rel(root, p) for p in desktop.engine().discover_pi(os.path.join(root, SESSIONS)))
    if discovered != sorted(ORDER):
        sys.exit("discovery: %r" % discovered)
    with open(os.path.join(root, FORK), "rb") as f:
        offset = len(f.readline()) + 10
    rewrite = {"file": REWRITTEN, "before": BEFORE}
    rewrite.update(desktop.rewrite(root, ORDER, rewrite))
    if [r["key"][len("pi-desktop:"):] for r in rewrite["responses"]] != ["w-1", "w-2", "w-3", "w-4", "w-5"] or \
            (rewrite["phaseBefore"], rewrite["phase"]) != ("tools", "idle") or \
            ([a["tool"] for a in rewrite["actions"]], rewrite["toolResults"]) != (["Task"], 1):
        sys.exit("rewrite: %r" % rewrite)
    tail = dict({"file": FORK, "offset": offset}, **desktop.tail(root, ORDER, FORK, offset))
    if tail["responseKeys"] != ["pi-desktop:f-1"] or tail["phase"] != "idle":
        sys.exit("tail: %r" % tail)
    expected = {
        "_comment": "PI-Desktop's transcripts (METRICS 4.13), written by spec/tools/pi_desktop_fixtures.py and checked "
                    "by spec/tools/pi_desktop_reference.py (reference.py --check-fixtures). Paths are relative to the "
                    "fixtures folder; `pi-desktop/data` plays a data folder. `dataFolders`: the data folder from the "
                    "environment, the home folder and the relocation pointer's document (null: no such file), and "
                    "where that file is. `locations`: the root a user location names. `discover`: the files found "
                    "under a location, sorted; `strays` are skipped. `formats`: whether a file's first line is "
                    "PI-Desktop's. `order`: the files read completely in this order with one shared dedupe set; "
                    "`files`: each one's agent state (project and current effort from `pi.sqlite`; `phaseSinceMs` only "
                    "for PI-Desktop's format, null before the first change), its responses in emission order, its "
                    "actions (METRICS 6.10) and each response's modes. `traces`: the state after the first n lines. "
                    "`tailReads`: a file first read from a byte offset. `rewrites`: a file read as `before` and then "
                    "replaced: `responses` are those of both versions, the later values winning, `actions` the "
                    "file's after both, `toolResults` how many results the two reads delivered.",
        "version": 1,
        "dataFolders": data_folders(),
        "locations": {DATA: SESSIONS[:-1], SESSIONS[:-1]: SESSIONS[:-1], "pi/agent/sessions": "pi/agent/sessions"},
        "discover": {DATA: discovered, SESSIONS[:-1]: discovered},
        "strays": sorted(STRAYS),
        "formats": {name: name != NATIVE for name in ORDER},
        "order": ORDER,
        "files": files,
        "traces": traces(root, STATES, STATES_TRACE) + traces(root, AGENTS, AGENTS_TRACE)
        + traces(root, LEGACY, LEGACY_TRACE),
        "tailReads": [tail],
        "rewrites": [rewrite],
    }
    with open(os.path.join(root, "pi-desktop-expected.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, ensure_ascii=False, indent=1)
        f.write("\n")
    print("wrote %d transcripts, %d strays and pi-desktop-expected.json (%d responses, %d actions)" % (
        len(ORDER), len(STRAYS), sum(len(v["responses"]) for v in files.values()),
        sum(len(v["actions"]) for v in files.values())))


if __name__ == "__main__":
    main()
