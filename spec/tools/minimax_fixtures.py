#!/usr/bin/env python3
"""MiniMax Code fixtures (METRICS 4.24): runtime databases, with hand-computed expectations.

  python3 spec/tools/minimax_fixtures.py [FIXTURES_DIR]

FIXTURES_DIR/minimax holds:
  home/.minimax           the default data folder: v2/sqlite/runtime-state.sqlite (WAL header, no -wal file: opened
                          immutable), plus a backup copy in v2/sqlite/backups that is never read
  home/.minimax-work      a profile folder (no ingress table: read without it)
  home/.minimax-code      the installer's program folder: no database
  home/.minimax-a..b, home/.minimax-bad!name, home/.mavis
                          folders whose databases the automatic entry never reads
  custom                  a data folder for $MINIMAX_DATA_DIR / $MAVIS_DATA_DIR
  old                     a data folder whose database lacks required columns (unsupported)
  advisor, advisor-copy   advisor consultations and reviews, including a review key shared by both databases
  live-states/state-N.sqlite, live/v2/sqlite/runtime-state.sqlite
                          five states of one database, copied in turn to `live` and read incrementally
The tables are the four the reader needs, with the exact DDL of a database `mcode exec` created (commit 83d6ef82).
Every value is synthetic. Expectations are written here from what this file writes, never by a reader.
"""
import hashlib
import json
import os
import shutil
import sqlite3
import sys
from pathlib import Path

DAY0 = 1797465600000  # 2026-12-17T00:00:00Z, ms


def at(h, m=0, s=0, ms=0, day=0):
    """Unix ms of 2026-12-17 (+day) hh:mm:ss.ms UTC."""
    return DAY0 + day * 86_400_000 + ((h * 60 + m) * 60 + s) * 1000 + ms


SCHEMA = """
CREATE TABLE local_runtime_sessions (
        session_id TEXT PRIMARY KEY,
        record_json TEXT NOT NULL,
        updated_at_ms INTEGER NOT NULL
      , "columnar_version" INTEGER NOT NULL DEFAULT 0, "agent_name" TEXT, "runtime" TEXT, "session_type" TEXT, "status" TEXT, "archived" INTEGER NOT NULL DEFAULT 0, "visibility" TEXT NOT NULL DEFAULT 'visible', "session_kind" TEXT NOT NULL DEFAULT 'unknown' CHECK (session_kind IN ('conversation', 'task', 'peek', 'channel', 'cron', 'unknown')), "purpose" TEXT, "purpose_kind" TEXT NOT NULL DEFAULT '', "origin_cron_id" TEXT, "parent_session_id" TEXT, "workspace_dir" TEXT, "project_workspace_dir" TEXT, "is_default_workspace" INTEGER NOT NULL DEFAULT 0 CHECK (is_default_workspace IN (0, 1)), "title" TEXT, "created_at_ms" INTEGER, "error_message" TEXT, "error_code" INTEGER, "extra_data_json" TEXT NOT NULL DEFAULT '{}', "project_id" INTEGER, history_relative_dir TEXT);
CREATE INDEX idx_local_runtime_sessions_updated_at
        ON local_runtime_sessions(updated_at_ms DESC);
CREATE TABLE local_runtime_message_rows (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        session_id TEXT NOT NULL,
        msg_id TEXT NOT NULL,
        role TEXT,
        turn_id TEXT,
        created_at_ms INTEGER NOT NULL,
        data_json TEXT NOT NULL, "source" TEXT, "source_context_json" TEXT,
        UNIQUE(session_id, msg_id)
      );
CREATE INDEX idx_local_runtime_message_rows_session_id
        ON local_runtime_message_rows(session_id, id);
CREATE INDEX idx_local_runtime_message_rows_turn_source
    ON local_runtime_message_rows(session_id, turn_id, role, id);
CREATE TABLE local_runtime_token_usage (
        id INTEGER PRIMARY KEY AUTOINCREMENT,
        session_id TEXT NOT NULL,
        agent_name TEXT NOT NULL,
        framework_type TEXT NOT NULL,
        turn_id TEXT,
        model TEXT,
        ts INTEGER NOT NULL,
        input_tokens INTEGER NOT NULL,
        output_tokens INTEGER NOT NULL,
        reasoning_tokens INTEGER NOT NULL,
        cache_read_tokens INTEGER NOT NULL,
        cache_write_tokens INTEGER NOT NULL,
        cost_usd REAL,
        raw TEXT
      );
CREATE INDEX idx_local_runtime_token_usage_session_ts
        ON local_runtime_token_usage(session_id, ts, id);
"""
INGRESS = """
CREATE TABLE local_runtime_turn_ingress (
    turn_id TEXT PRIMARY KEY,
    session_id TEXT NOT NULL,
    source TEXT NOT NULL,
    client_request_id TEXT,
    claim_id TEXT,
    claim_source TEXT,
    queue_item_ids_json TEXT,
    input_json TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN ('accepted', 'completed', 'failed', 'aborted')),
    accepted_at_ms INTEGER NOT NULL,
    accepted_sequence INTEGER,
    completed_at_ms INTEGER,
    queue_acknowledged_at_ms INTEGER,
    input_digest TEXT,
    input_metadata_json TEXT NOT NULL DEFAULT '{}'
  );
"""


def compact(value):
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False)


def sha16(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:16]


class Db:
    """Writes one runtime database."""

    def __init__(self, path, ingress=True, wal=False):
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        for suffix in ("", "-wal", "-shm", "-journal"):
            if Path(str(path) + suffix).exists():
                os.remove(str(path) + suffix)
        self.path = path
        self.db = sqlite3.connect(str(path))
        if wal:
            self.db.execute("PRAGMA journal_mode = WAL")
        self.db.executescript(SCHEMA + (INGRESS if ingress else ""))

    def session(self, sid, updated, cwd, parent=None, kind="conversation", extra=None, agent="mavis"):
        self.db.execute(
            "INSERT INTO local_runtime_sessions (session_id, record_json, updated_at_ms, columnar_version, agent_name,"
            " runtime, session_type, status, session_kind, parent_session_id, workspace_dir, title, created_at_ms,"
            " extra_data_json) VALUES (?, ?, ?, 3, ?, 'pi-agent', 'branch', 'idle', ?, ?, ?, '(title, never read)', ?, ?)",
            (sid, compact({"sessionId": sid, "agentName": "__local_runtime_v2__"}), updated, agent, kind, parent, cwd,
             updated - 60_000, compact(extra if extra is not None else {})))

    def row(self, sid, msg_id, role, turn, ms, data, source="api", raw=None):
        text = raw if raw is not None else compact(dict(data, msg_id=msg_id, **({"turn_id": turn} if turn else {})))
        cur = self.db.execute(
            "INSERT INTO local_runtime_message_rows (session_id, msg_id, role, turn_id, created_at_ms, data_json, source)"
            " VALUES (?, ?, ?, ?, ?, ?, ?)", (sid, msg_id, role, turn, ms, text, source))
        return cur.lastrowid

    def replace(self, row_id, ms, data, msg_id, turn):
        """The runtime's upsert of a finished step over its snapshot row: same id, new time and data."""
        self.db.execute("UPDATE local_runtime_message_rows SET created_at_ms = ?, data_json = ? WHERE id = ?",
                        (ms, compact(dict(data, msg_id=msg_id, turn_id=turn)), row_id))

    def token(self, sid, turn, model, ts, counts, agent="mavis"):
        inp, out, read, write = counts
        raw = compact({"input": inp, "output": out, "cacheRead": read, "cacheWrite": write,
                       "totalTokens": inp + out + read + write,
                       "cost": {"input": 0, "output": 0, "cacheRead": 0, "cacheWrite": 0, "total": 0}})
        self.db.execute(
            "INSERT INTO local_runtime_token_usage (session_id, agent_name, framework_type, turn_id, model, ts,"
            " input_tokens, output_tokens, reasoning_tokens, cache_read_tokens, cache_write_tokens, cost_usd, raw)"
            " VALUES (?, ?, 'pi-agent', ?, ?, ?, ?, ?, 0, ?, ?, 0, ?)", (sid, agent, turn, model, ts, inp, out, read,
                                                                       write, raw))

    def ingress(self, turn, sid, status, accepted, completed=None):
        self.db.execute(
            "INSERT INTO local_runtime_turn_ingress (turn_id, session_id, source, input_json, status, accepted_at_ms,"
            " completed_at_ms) VALUES (?, ?, 'turn', '{}', ?, ?, ?)", (turn, sid, status, accepted, completed))

    def set_status(self, turn, status, completed):
        self.db.execute("UPDATE local_runtime_turn_ingress SET status = ?, completed_at_ms = ? WHERE turn_id = ?",
                        (status, completed, turn))

    def close(self):
        self.db.commit()
        self.db.execute("PRAGMA wal_checkpoint(TRUNCATE)")
        self.db.close()
        for suffix in ("-wal", "-shm"):
            if os.path.exists(str(self.path) + suffix):
                os.remove(str(self.path) + suffix)


def user(text="(prompt, never read)"):
    return dict(role="user", msg_type=1, msg_content=text)


def usage(inp, out, read=0, write=0, r=None, d=None):
    u = {"total_tokens": inp + out + read + write, "context_window": 204800, "input_tokens": inp, "output_tokens": out}
    if read:
        u["cache_read"] = read
    if write:
        u["cache_write"] = write
    if d is not None:
        u["decode_duration_ms"] = d
    if r is not None:
        u["request_duration_ms"] = r
    return u


def tool(name, call_id, args, status=2, parent=None):
    t = {"tool_name": name, "tool_call_id": call_id, "tool_call_status": status, "tool_call_args": args,
         "tool_call_result_data": compact({"output": "(tool output, never read)"})}
    if parent is not None:
        t["parent_tool_call_id"] = parent
    return t


def advisor(call_id, details, status=2, name="advisor"):
    result = dict(tool_name=name, details=details)
    if status == 3:
        result["isError"] = True
    return dict(tool(name, call_id, "{}", status), tool_call_result_data=compact(result))


def review(*tools):
    return dict(role="assistant", msg_type=2, kind="advisor_review", tool_calls=list(tools))


def step(u, tools=None, finish=None, thinking=None):
    data = dict(role="assistant", msg_type=2 if tools else 1, msg_content="(answer, never read)",
                finish_reason=finish or ("toolUse" if tools else "stop"), usage=u)
    if tools:
        data["tool_calls"] = tools
    if thinking:
        data["thinking_content"] = thinking
    return data


def response(key, start, end, first, inp, read, write, out, model, provider, agent):
    return dict(key="minimaxCode:" + key, startMs=start, endMs=end, firstMs=first, input=inp + read + write,
                cachedInput=read, cacheWriteInput=write, cacheWrite1hInput=0, output=out, reasoning=0, model=model,
                provider=provider, final=True, fast=False, agentId=agent)


def action(name, args, call, result, failed, model):
    return dict(tool=name, digest=sha16(args), callMs=call, resultMs=result, failed=failed, model=model)


def agent_view(project, cwd, model, parent, phase, since_in_flight, last, malformed, responses, actions,
               subagent=False):
    return dict(project=project, cwdPath=cwd, model=model, isSubagent=subagent, parentId=parent, phase=phase,
                inFlightStartMs=since_in_flight, lastLineMs=last, malformedLines=malformed, responses=responses,
                actions=actions)


M3 = "minimax/MiniMax-M3"
READ_ARGS = compact({"path": "src/app.ts"})
TASK_ARGS = compact({"agent_name": "explore", "prompt": "(task, never read)", "run_in_background": False})
BASH_ARGS = compact({"command": "npm test"})
SUB_ARGS = compact({"path": "README.md"})
RUN_ARGS = compact({"code": "(script, never read)"})


def write_main(base):
    """home/.minimax: sessions S1 (main), S2 (its task sub-agent), S3 (a fork of S1), S4 (a failed turn), S5 (an older
    day). Returns the expected agents by label of the history read and of the startup read."""
    db = Db(base / "home" / ".minimax" / "v2" / "sqlite" / "runtime-state.sqlite", wal=True)
    label = "minimax/home/.minimax/v2/sqlite/runtime-state.sqlite"
    s1, s2, s3, s4, s5 = "mvs_s1atlas", "mvs_s2explore", "mvs_s3fork", "mvs_s4failed", "mvs_s5old"
    a1, a2, a3, a4, a5 = (label + "#" + s for s in (s1, s2, s3, s4, s5))
    db.session(s1, at(10, 10), "/Users/dev/projects/atlas", extra={"effectiveModel": M3, "titleSource": "auto"})
    db.session(s2, at(10, 3), "/Users/dev/projects/atlas", parent=s1, kind="task", extra={"effectiveModel": M3},
               agent="explore")
    db.session(s3, at(11, 0), "C:\\work\\beta", extra={})
    db.session(s4, at(12, 0), "", extra={"effectiveModel": "  "})
    db.session(s5, at(23, 0, day=-1), "/srv/old", extra={})

    # S1 turn_a: a read call, then an answer with both caches.
    db.ingress("turn_a", s1, "completed", at(10, 0), at(10, 0, 2, 60))
    db.row(s1, "msg-user-v1-a", "user", "turn_a", at(10, 0, 0, 5), user())
    db.token(s1, "turn_a", M3, at(10, 0, 0, 300), (9798, 213, 1303, 0))
    db.row(s1, "uuid-a", "assistant", "turn_a", at(10, 0, 1, 70),
           step(usage(9798, 213, 1303, r=737, d=310), [tool("read", "call-read-1", READ_ARGS)]))
    db.token(s1, "turn_a", M3, at(10, 0, 1, 95), (9798, 223, 2303, 77))
    db.row(s1, "uuid-b", "assistant", "turn_a", at(10, 0, 2, 55),
           step(usage(9798, 223, 2303, 77, r=956, d=552), thinking="(thinking, never read)"))
    db.row(s1, "evt-turn-a-diag", None, "turn_a", at(10, 0, 2, 58),
           dict(msg_type=3, msg_content=compact({"eventType": "execution.diagnostic"})))
    # S1 turn_b: a task call that runs S2, then an answer whose token row the runtime never wrote.
    db.ingress("turn_b", s1, "completed", at(10, 1), at(10, 1, 3, 805))
    db.ingress("turn_sub", s2, "completed", at(10, 1, 1), at(10, 1, 2, 920))
    db.row(s1, "msg-user-v1-b", "user", "turn_b", at(10, 1), user())
    db.token(s1, "turn_b", M3, at(10, 1, 0, 250), (9798, 233, 3303, 0))
    db.row(s2, "msg-user-v1-sub", "user", "turn_sub", at(10, 1, 1), user(), source="task")
    db.token(s2, "turn_sub", M3, at(10, 1, 1, 100), (9000, 243, 4303, 0), agent="explore")
    db.row(s2, "uuid-s2a", "assistant", "turn_sub", at(10, 1, 1, 900),
           step(usage(9000, 243, 4303, r=716, d=307), [tool("read", "call-read-2", SUB_ARGS, status=3)]), source="task")
    db.token(s2, "turn_sub", M3, at(10, 1, 1, 950), (9000, 253, 5303, 0), agent="explore")
    db.row(s2, "uuid-s2b", "assistant", "turn_sub", at(10, 1, 2, 910), step(usage(9000, 253, 5303, r=954, d=549)),
           source="task")
    db.row(s1, "uuid-c", "assistant", "turn_b", at(10, 1, 3),
           step(usage(9798, 233, 3303, r=733, d=308),
                [tool("task", "call-task-3", TASK_ARGS), tool("read", "call-child-4", READ_ARGS, parent="call-task-3")]))
    db.row(s1, "uuid-d", "assistant", "turn_b", at(10, 1, 3, 800), step(usage(9721, 263, 6303, r=772.4, d=366)))
    # S1 turn_c: running; its first step ended (token row) and its tools run.
    db.ingress("turn_c", s1, "accepted", at(10, 5))
    db.row(s1, "msg-user-v1-c", "user", "turn_c", at(10, 5), user())
    db.token(s1, "turn_c", "minimax/MiniMax-M4", at(10, 5, 0, 400), (10000, 50, 0, 0))
    db.row(s1, "msg-queued-1", "user", "turn_c", at(10, 5, 30), dict(user(), kind="undelivered_user"))

    # S3: a fork of S1 (copies of turn_a's rows), then its own turn.
    db.row(s3, "msg-user-v1-a", "user", "turn_a", at(10, 0, 0, 5), user())
    db.row(s3, "uuid-a", "assistant", "turn_a", at(10, 0, 1, 70),
           step(usage(9798, 213, 1303, r=737, d=310), [tool("read", "call-read-1", READ_ARGS)]))
    db.row(s3, "uuid-b", "assistant", "turn_a", at(10, 0, 2, 55), step(usage(9798, 223, 2303, 77, r=956, d=552)))
    db.ingress("turn_f", s3, "completed", at(11), at(11, 0, 9, 10))
    db.row(s3, "msg-user-v1-f", "user", "turn_f", at(11), user())
    db.row(s3, "uuid-e", "assistant", "turn_f", at(11, 0, 5),
           step(usage(5000, 120, d=200), [tool("bash", "call-bash-5", BASH_ARGS)]))
    db.row(s3, "uuid-zero", "assistant", "turn_f", at(11, 0, 6),
           step({"total_tokens": 0, "context_window": 204800}))
    db.row(s3, "uuid-g", "assistant", "turn_f", at(11, 0, 9), step(usage(5100, 80, r=400, d=500)))

    # S4: a turn that failed, with a snapshot row of a run_code step that never finished, and broken rows.
    db.ingress("turn_x", s4, "failed", at(12), at(12, 0, 2))
    db.row(s4, "msg-user-v1-x", "user", "turn_x", at(12), user())
    db.row(s4, "uuid-x", "assistant", "turn_x", at(12, 0, 1),
           dict(role="assistant", tool_calls=[tool("run_code", "call-run-6", RUN_ARGS, status=1)]))
    db.row(s4, "compaction-1", "assistant", "turn_x", at(12, 0, 1, 500),
           dict(role="assistant", kind="compaction", usage=usage(50000, 2000)))
    db.row(s4, "bad-1", "assistant", "turn_x", at(12, 0, 1, 600), None, raw="not json")
    db.row(s4, "bad-2", "assistant", "turn_x", at(12, 0, 1, 700), None, raw="[1,2]")
    db.db.execute("INSERT INTO local_runtime_message_rows (session_id, msg_id, role, turn_id, created_at_ms, data_json)"
                  " VALUES (?, 'bad-3', 'assistant', 'turn_x', 'soon', '{}')", (s4,))
    db.db.execute("INSERT INTO local_runtime_token_usage (session_id, agent_name, framework_type, turn_id, model, ts,"
                  " input_tokens, output_tokens, reasoning_tokens, cache_read_tokens, cache_write_tokens)"
                  " VALUES (?, 'mavis', 'pi-agent', 'turn_x', ?, 'abc', 1, 1, 0, 0, 0)", (s4, M3))

    # S5: yesterday; no detailed usage (zero and negative durations).
    db.ingress("turn_y", s5, "completed", at(23, 0, day=-1), at(23, 0, 1, 5, day=-1))
    db.row(s5, "msg-user-v1-y", "user", "turn_y", at(23, 0, day=-1), user())
    db.token(s5, "turn_y", "minimax_api/MiniMax-M2.7-highspeed", at(23, 0, 0, 100, day=-1), (100, 10, 0, 0))
    db.row(s5, "uuid-y", "assistant", "turn_y", at(23, 0, 1, day=-1), step(usage(100, 10, r=0, d=-5)))
    # Rows of a session the sessions table does not list: never read.
    db.row("mvs_ghost", "uuid-ghost", "assistant", "turn_g", at(10, 30), step(usage(1, 1, r=10, d=5)))
    db.close()

    calls_s1 = [
        response("uuid-a", at(10, 0, 0, 300), at(10, 0, 1, 37), at(10, 0, 0, 727), 9798, 1303, 0, 213,
                 "MiniMax-M3", "minimax", a1),
        response("uuid-b", at(10, 0, 1, 99), at(10, 0, 2, 55), at(10, 0, 1, 503), 9798, 2303, 77, 223,
                 "MiniMax-M3", "minimax", a1),
        response("uuid-c", at(10, 1, 0, 250), at(10, 1, 0, 983), at(10, 1, 0, 675), 9798, 3303, 0, 233,
                 "MiniMax-M3", "minimax", a1),
        response("uuid-d", at(10, 1, 3, 28), at(10, 1, 3, 800), at(10, 1, 3, 434), 9721, 6303, 0, 263,
                 "MiniMax-M3", "minimax", a1),
    ]
    actions_s1 = [action("read", READ_ARGS, at(10, 0, 1, 37), at(10, 0, 1, 70), False, "MiniMax-M3"),
                  action("task", TASK_ARGS, at(10, 1, 0, 983), at(10, 1, 3), False, "MiniMax-M3")]
    calls_s2 = [
        response("uuid-s2a", at(10, 1, 1, 100), at(10, 1, 1, 816), at(10, 1, 1, 509), 9000, 4303, 0, 243,
                 "MiniMax-M3", "minimax", a2),
        response("uuid-s2b", at(10, 1, 1, 956), at(10, 1, 2, 910), at(10, 1, 2, 361), 9000, 5303, 0, 253,
                 "MiniMax-M3", "minimax", a2),
    ]
    calls_s3 = [
        response("uuid-e", None, at(11, 0, 5), None, 5000, 0, 0, 120, None, None, a3),
        response("uuid-g", at(11, 0, 8, 600), at(11, 0, 9), None, 5100, 0, 0, 80, None, None, a3),
    ]
    calls_s5 = [response("uuid-y", at(23, 0, 0, 100, day=-1), at(23, 0, 1, day=-1), None, 100, 0, 0, 10,
                         "MiniMax-M2.7-highspeed", "minimax_api", a5)]
    agents = {
        a1: agent_view("atlas", "/Users/dev/projects/atlas", "MiniMax-M3", None, "tools", None, at(10, 5, 30), 0,
                       calls_s1, actions_s1),
        a2: agent_view("atlas", "/Users/dev/projects/atlas", "MiniMax-M3", a1, "idle", None, at(10, 1, 2, 920), 0,
                       calls_s2, [action("read", SUB_ARGS, at(10, 1, 1, 816), at(10, 1, 1, 900), True, "MiniMax-M3")],
                       subagent=True),
        a3: agent_view("beta", "C:\\work\\beta", None, None, "idle", None, at(11, 0, 9, 10), 0, calls_s3,
                       [action("bash", BASH_ARGS, at(11, 0, 5), at(11, 0, 5), False, None)]),
        a4: agent_view(s4, None, None, None, "idle", None, at(12, 0, 2), 3, [], []),
        a5: agent_view("old", "/srv/old", "MiniMax-M2.7-highspeed", None, "idle", None, at(23, 0, 1, 5, day=-1), 0,
                       calls_s5, []),
    }
    startup = {k: v for k, v in agents.items() if k != a5}
    return label, agents, startup


def write_work(base):
    """home/.minimax-work, a profile: a user's own provider; a step whose key the default database owns; a session id
    the default database has. No ingress table."""
    db = Db(base / "home" / ".minimax-work" / "v2" / "sqlite" / "runtime-state.sqlite", ingress=False)
    label = "minimax/home/.minimax-work/v2/sqlite/runtime-state.sqlite"
    p1, dup = "mvs_p1gamma", "mvs_s5old"
    own = "custom_provider:my-ollama/qwen3-coder:30b"
    db.session(p1, at(13, 0), "/home/dev/gamma", extra={"effectiveModel": own})
    db.session(dup, at(13, 30), "/home/dev/delta", extra={})
    db.row(p1, "msg-user-v1-p", "user", "turn_p", at(13), user())
    db.token(p1, "turn_p", own, at(13, 0, 0, 200), (2000, 400, 0, 0))
    db.row(p1, "uuid-p", "assistant", "turn_p", at(13, 0, 4, 210), step(usage(2000, 400, r=4000, d=3500)))
    db.row(p1, "uuid-b", "assistant", "turn_p", at(13, 0, 5), step(usage(1, 1, r=100, d=50)))
    db.row(dup, "msg-user-v1-q", "user", "turn_q", at(13, 30), user())
    db.row(dup, "uuid-q", "assistant", "turn_q", at(13, 30, 2), step(usage(300, 30, r=1000, d=800)))
    db.close()
    a1, a2 = label + "#" + p1, label + "#" + dup
    gamma_call = response("uuid-p", at(13, 0, 0, 210), at(13, 0, 4, 210), at(13, 0, 0, 710), 2000, 0, 0, 400,
                          "qwen3-coder:30b", "custom_provider:my-ollama", a1)
    with_default = {a1: agent_view("gamma", "/home/dev/gamma", "qwen3-coder:30b", None, "idle", None, at(13, 0, 5), 0,
                                   [gamma_call], [])}
    # Without the default database, uuid-b and the session mvs_s5old are this database's own.
    b_call = response("uuid-b", at(13, 0, 4, 900), at(13, 0, 5), at(13, 0, 4, 950), 1, 0, 0, 1,
                      "qwen3-coder:30b", "custom_provider:my-ollama", a1)
    alone = {a1: agent_view("gamma", "/home/dev/gamma", "qwen3-coder:30b", None, "idle", None, at(13, 0, 5), 0,
                            [gamma_call, b_call], []),
             a2: agent_view("delta", "/home/dev/delta", None, None, "idle", None, at(13, 30, 2), 0,
                            [response("uuid-q", at(13, 30, 1), at(13, 30, 2), at(13, 30, 1, 200), 300, 0, 0, 30,
                                      None, None, a2)], [])}
    return label, with_default, alone


def write_small(path, sid, msg):
    db = Db(path)
    db.session(sid, at(14, 0), "/opt/custom", extra={"effectiveModel": "MiniMax-M3.1-Flash"})
    db.row(sid, "msg-user-v1-" + msg, "user", "turn_" + msg, at(14), user())
    db.row(sid, msg, "assistant", "turn_" + msg, at(14, 0, 1), step(usage(10, 5, r=300, d=100)))
    db.close()


def advisor_sessions(db, label):
    """Advisor requests have no token rows. Only their enclosing steps can add actions or change phase."""
    main, sub, fork = "mvs_orbit", "mvs_probe", "mvs_fork"
    a1, a2, a3 = (label + "#" + sid for sid in (main, sub, fork))
    db.session(main, at(15, 1), "/srv/orbit", extra={"effectiveModel": M3})
    db.session(sub, at(15, 1), "/srv/orbit", parent=main, kind="task", agent="probe", extra={"effectiveModel": M3})
    db.session(fork, at(15, 1), "/srv/fork")

    # CLI shape, then desktop shape and two failures, only one with usage.
    cli = advisor("ask-cli", dict(providerId=" nebula ", modelId=" Comet-L ", durationMs=2000.9, inputTokens=910,
                                  outputTokens=54, outcome="advice"))
    first = step(usage(600, 40, r=400, d=250), [cli])
    db.token(main, "turn_orbit", M3, at(15, 0, 0, 200), (600, 40, 0, 0))
    db.row(main, "uuid-cli", "assistant", "turn_orbit", at(15, 0, 3), first)
    desktop = advisor("ask-app", dict(providerId="nebula", modelId="Comet-D", durationMs=1200, inputTokens=2110,
                                      cacheReadTokens=610, outputTokens=120, outcome="advice"))
    timeout = advisor("ask-empty", dict(durationMs=300, inputTokens=0, outputTokens=0, outcome="timeout"), status=3)
    kept = advisor("ask-kept", dict(providerId="  ", modelId=" Comet/Small ", inputTokens=48, cacheReadTokens=80,
                                    outputTokens=7, outcome="error"), status=3)
    db.token(main, "turn_orbit", M3, at(15, 0, 3, 100), (700, 50, 0, 0))
    db.row(main, "uuid-app", "assistant", "turn_orbit", at(15, 0, 5),
           step(usage(700, 50, r=500, d=300), [desktop, timeout, kept]))
    check = advisor("check", dict(providerId="nebula", modelId="Comet-R", durationMs=1500, inputTokens=75,
                                  cacheReadTokens=25, cacheWriteTokens=70, outputTokens=15, outcome="no_concerns",
                                  steps=2), name="advisor_review")
    db.row(main, "uuid-review", "assistant", "turn_orbit", at(15, 0, 7), review(check, cli))
    db.row(fork, "uuid-cli", "assistant", "turn_orbit", at(15, 0, 3), first)

    bad = ["not json", "[]", "{}", '{"details":[]}', {"details": {"outputTokens": 1}}]
    invalid = [dict(tool("advisor", "bad-%d" % i, "{}"), tool_call_result_data=value) for i, value in enumerate(bad)]
    invalid += [advisor(7, dict(outputTokens=1)), advisor("other", dict(outputTokens=1), name="read"), check]
    # A zero-usage step has no actions, but its own advisor still counts, with no session model fallback.
    probe = advisor("ask-sub", dict(durationMs=500, inputTokens=0, outputTokens=9))
    db.row(sub, "uuid-wrong-role", "user", "turn_probe", at(15, 0, 8), review(check), source="task")
    db.row(sub, "uuid-probe", "assistant", "turn_probe", at(15, 0, 9),
           step(usage(0, 0), invalid + [probe]), source="task")

    # response() takes uncached input. The advisor's inputTokens already includes both caches.
    calls = [
        response("uuid-cli", at(15, 0, 0, 200), at(15, 0, 0, 600), at(15, 0, 0, 350), 600, 0, 0, 40,
                 "MiniMax-M3", "minimax", a1),
        response("uuid-cli#ask-cli", at(15, 0, 1), at(15, 0, 3), None, 910, 0, 0, 54, "Comet-L", "nebula", a1),
        response("uuid-app", at(15, 0, 3, 100), at(15, 0, 3, 600), at(15, 0, 3, 300), 700, 0, 0, 50,
                 "MiniMax-M3", "minimax", a1),
        response("uuid-app#ask-app", at(15, 0, 3, 800), at(15, 0, 5), None, 1500, 610, 0, 120, "Comet-D", "nebula", a1),
        response("uuid-app#ask-kept", None, at(15, 0, 5), None, 0, 48, 0, 7, "Comet/Small", None, a1),
        response("uuid-review#check", at(15, 0, 5, 500), at(15, 0, 7), None, 0, 25, 50, 15, "Comet-R", "nebula", a1),
    ]
    actions = [action("advisor", "{}", at(15, 0, 0, 600), at(15, 0, 3), False, "MiniMax-M3")]
    actions += [action("advisor", "{}", at(15, 0, 3, 600), at(15, 0, 5), failed, "MiniMax-M3")
                for failed in (False, True, True)]
    sub_call = response("uuid-probe#ask-sub", at(15, 0, 8, 500), at(15, 0, 9), None, 0, 0, 0, 9, None, None, a2)
    return {
        # An advisor call never sets the agent's model: the main model's latest step does.
        a1: agent_view("orbit", "/srv/orbit", "MiniMax-M3", None, "generating", at(15, 0, 5), at(15, 0, 7), 0,
                       calls, actions),
        a2: agent_view("orbit", "/srv/orbit", "MiniMax-M3", a1, "generating", at(15, 0, 9), at(15, 0, 9), 0,
                       [sub_call], [], subagent=True),
        a3: agent_view("fork", "/srv/fork", None, None, "idle", None, at(15, 0, 3), 0, [], []),
    }


def write_advisor(base):
    db = Db(base / "advisor" / "v2" / "sqlite" / "runtime-state.sqlite")
    label = "minimax/advisor/v2/sqlite/runtime-state.sqlite"
    agents = advisor_sessions(db, label)
    db.close()

    # A later database shares one review key. A different tool id on the same row is still its own call.
    db = Db(base / "advisor-copy" / "v2" / "sqlite" / "runtime-state.sqlite")
    copy_label = "minimax/advisor-copy/v2/sqlite/runtime-state.sqlite"
    other = "mvs_other"
    aid = copy_label + "#" + other
    db.session(other, at(15, 2), "/srv/other")
    duplicate = advisor("check", dict(outputTokens=99), name="advisor_review")
    extra = advisor("extra", dict(providerId="nebula", durationMs=0, inputTokens=11), name="advisor_review")
    # Valid JSON, fewer than 2**20 characters but over 1 MiB in UTF-8.
    large = compact({"details": {"outputTokens": 1}, "pad": "é" * (512 * 1024)})
    oversized = dict(tool("advisor_review", "large", "{}"), tool_call_result_data=large)
    db.row(other, "uuid-review", "assistant", "turn_other", at(15, 2), review(duplicate, extra, oversized))
    db.close()
    other_call = response("uuid-review#extra", None, at(15, 2), None, 11, 0, 0, 0, None, None, aid)
    agents[aid] = agent_view("other", "/srv/other", None, None, "idle", None, at(15, 2), 0, [other_call], [])
    return dict(locations=["minimax/advisor", "minimax/advisor-copy"], databases=[label, copy_label], agents=agents)


def next_state(states, number):
    path = states / ("state-%d.sqlite" % number)
    shutil.copyfile(states / ("state-%d.sqlite" % (number - 1)), path)
    db = Db.__new__(Db)
    db.path, db.db = path, sqlite3.connect(str(path))
    return db


def write_live(base):
    """Successive states of one database, read in turn (METRICS 4.24 *Reading*)."""
    states = base / "live-states"
    states.mkdir(parents=True, exist_ok=True)
    live = base / "live" / "v2" / "sqlite" / "runtime-state.sqlite"
    label = "minimax/live/v2/sqlite/runtime-state.sqlite"
    l1, l2 = "mvs_live1", "mvs_live2"
    a1, a2 = label + "#" + l1, label + "#" + l2
    m4 = "minimax/MiniMax-M4"
    run = [tool("run_code", "call-run-7", RUN_ARGS, status=1),
           tool("read", "call-child-8", READ_ARGS, status=2, parent="call-run-7")]
    done = [tool("run_code", "call-run-7", RUN_ARGS, status=2),
            tool("read", "call-child-8", READ_ARGS, status=2, parent="call-run-7")]

    path = states / "state-1.sqlite"
    db = Db(path)
    db.session(l1, at(9), "/Users/dev/projects/live", extra={"effectiveModel": m4})
    db.ingress("turn_l", l1, "accepted", at(9))
    db.row(l1, "msg-user-v1-l", "user", "turn_l", at(9), user())
    db.token(l1, "turn_l", m4, at(9, 0, 0, 300), (8000, 150, 1000, 0))
    snapshot = db.row(l1, "uuid-x", "assistant", "turn_l", at(9, 0, 1), dict(role="assistant", tool_calls=run))
    db.close()

    db = next_state(states, 2)
    db.replace(snapshot, at(9, 0, 4), step(usage(8000, 150, 1000, r=900, d=400), done), "uuid-x", "turn_l")
    db.row(l1, "uuid-y", "assistant", "turn_l", at(9, 0, 5), step(usage(8000, 60, 1150, r=500, d=300)))
    db.close()

    db = next_state(states, 3)
    db.token(l1, "turn_l", m4, at(9, 0, 4, 20), (8000, 60, 1150, 0))
    db.set_status("turn_l", "completed", at(9, 0, 5, 10))
    db.session(l2, at(9, 1), "/Users/dev/projects/live", extra={"effectiveModel": m4})
    db.ingress("turn_m", l2, "failed", at(9, 1), at(9, 1, 0, 800))
    db.row(l2, "msg-user-v1-m", "user", "turn_m", at(9, 1), user())
    db.close()
    live.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(states / "state-1.sqlite", live)

    x = response("uuid-x", at(9, 0, 0, 300), at(9, 0, 1, 200), at(9, 0, 0, 800), 8000, 1000, 0, 150,
                 "MiniMax-M4", "minimax", a1)
    y = response("uuid-y", at(9, 0, 4, 500), at(9, 0, 5), at(9, 0, 4, 700), 8000, 1150, 0, 60, "MiniMax-M4",
                 "minimax", a1)
    run_action = action("run_code", RUN_ARGS, at(9, 0, 1, 200), at(9, 0, 4), False, "MiniMax-M4")
    view1 = agent_view("live", "/Users/dev/projects/live", "MiniMax-M4", None, "tools", None, at(9, 0, 1), 0, [], [])
    view2 = agent_view("live", "/Users/dev/projects/live", "MiniMax-M4", None, "idle", None, at(9, 0, 5), 0, [x, y],
                       [run_action])
    view3 = agent_view("live", "/Users/dev/projects/live", "MiniMax-M4", None, "idle", None, at(9, 1, 0, 800), 0, [],
                       [])
    steps = [{a1: view1}, {a1: view2}, {a1: view2, a2: view3}]

    db = next_state(states, 4)
    steps.append(dict(steps[-1], **advisor_sessions(db, label)))
    db.close()

    # Reinsert the review with a higher row id so the next read sees the same key with corrected usage.
    db = next_state(states, 5)
    main = "mvs_orbit"
    db.db.execute("DELETE FROM local_runtime_message_rows WHERE session_id = ? AND msg_id = ?", (main, "uuid-review"))
    changed = advisor("check", dict(providerId="nebula", modelId="Comet-R", durationMs=2000, inputTokens=95,
                                    outputTokens=26), name="advisor_review")
    db.row(main, "uuid-review", "assistant", "turn_orbit", at(15, 0, 8), review(changed))
    db.close()
    aid = label + "#" + main
    updated = response("uuid-review#check", at(15, 0, 6), at(15, 0, 8), None, 95, 0, 0, 26, "Comet-R", "nebula", aid)
    previous = steps[-1][aid]
    steps.append(steps[-1].copy())
    steps[-1][aid] = dict(previous, lastLineMs=at(15, 0, 8), responses=previous["responses"][:-1] + [updated])
    return dict(sinceMs=at(0) - 15 * 60_000, states=["state-%d.sqlite" % n for n in range(1, len(steps) + 1)],
                steps=steps)


def main(root):
    base = Path(root) / "minimax"
    if base.exists():
        shutil.rmtree(base)
    home = base / "home"
    main_label, history_main, startup_main = write_main(base)
    work_label, work_with_default, work_alone = write_work(base)
    # Never read by the automatic entry: a backup copy, invalid profile names, the legacy folder, a program folder.
    backups = home / ".minimax" / "v2" / "sqlite" / "backups"
    backups.mkdir(parents=True)
    shutil.copyfile(home / ".minimax" / "v2" / "sqlite" / "runtime-state.sqlite",
                    backups / "runtime-state-before-v2-migration-1797465600000-0c1d.sqlite")
    write_small(home / ".minimax-a..b" / "v2" / "sqlite" / "runtime-state.sqlite", "mvs_dots", "uuid-dots")
    write_small(home / ".minimax-bad!name" / "v2" / "sqlite" / "runtime-state.sqlite", "mvs_bang", "uuid-bang")
    write_small(home / ".mavis" / "v2" / "sqlite" / "runtime-state.sqlite", "mvs_mavis", "uuid-mavis")
    (home / ".minimax-code" / "bin").mkdir(parents=True)
    (home / ".minimax-code" / "bin" / "mcode").write_text("#!/bin/sh\n# launcher, never read\n", encoding="utf-8")
    write_small(base / "custom" / "v2" / "sqlite" / "runtime-state.sqlite", "mvs_custom", "uuid-custom")
    old = base / "old" / "v2" / "sqlite" / "runtime-state.sqlite"
    old.parent.mkdir(parents=True)
    legacy = sqlite3.connect(str(old))
    legacy.executescript("CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL,"
                         " updated_at_ms INTEGER NOT NULL);"
                         "CREATE TABLE local_runtime_messages (session_id TEXT PRIMARY KEY,"
                         " display_messages_json TEXT NOT NULL, pi_history_json TEXT NOT NULL);")
    legacy.close()
    live = write_live(base)

    custom_label = "minimax/custom/v2/sqlite/runtime-state.sqlite"
    expected = {
        "_comment": "Written by spec/tools/minimax_fixtures.py; checked by spec/tools/minimax_reference.py (METRICS "
                    "4.24). Times are Unix ms (2026-12-17 UTC). `automatic` runs the automatic entry with the given "
                    "environment and the home minimax/home; `scenarios` read a location list once (`sinceMs`: the "
                    "startup read, else the history read); `live` copies each state over minimax/live in turn and "
                    "reads it again with the same reader.",
        "resolve": {
            "minimax/home/.minimax": main_label,
            "minimax/home/.minimax/v2": main_label,
            "minimax/home/.minimax/v2/sqlite": main_label,
            "minimax/home": None,
            "minimax/home/.minimax-code": None,
            "minimax/custom": custom_label,
        },
        "automatic": {
            "default": {"env": {"MINIMAX_DATA_DIR": "", "MAVIS_DATA_DIR": ""}, "databases": [main_label, work_label]},
            "minimaxDataDir": {"env": {"MINIMAX_DATA_DIR": "minimax/custom", "MAVIS_DATA_DIR": ""},
                               "databases": [custom_label, work_label]},
            "mavisDataDir": {"env": {"MINIMAX_DATA_DIR": "   ", "MAVIS_DATA_DIR": "minimax/custom"},
                             "databases": [custom_label, work_label]},
        },
        "scenarios": {
            "history": {"locations": ["@auto"], "databases": [main_label, work_label],
                        "agents": dict(history_main, **work_with_default)},
            "startup": {"locations": ["@auto"], "sinceMs": at(0) - 15 * 60_000,
                        "databases": [main_label, work_label], "agents": dict(startup_main, **work_with_default)},
            "unsupported": {"locations": ["minimax/old", "minimax/home/.minimax-work"],
                            "databases": ["minimax/old/v2/sqlite/runtime-state.sqlite", work_label],
                            "agents": work_alone},
            "advisor": write_advisor(base),
        },
        "live": live,
    }
    (Path(root) / "minimax-expected.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n",
                                                      encoding="utf-8")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..",
                                                            "fixtures"))
