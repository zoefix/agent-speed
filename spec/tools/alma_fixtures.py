#!/usr/bin/env python3
"""Alma fixtures (METRICS 4.25): `chat_threads.db` databases, with hand-computed expectations.

  python3 spec/tools/alma_fixtures.py [FIXTURES_DIR]

FIXTURES_DIR/alma holds:
  data/chat_threads.db    a data folder (WAL header, no -wal file: opened immutable) with every kind of row
  copy/chat_threads.db    a second folder: an older copy of one of its threads that went on, and rows of its own
  small/chat_threads.db   only the two trace tables: read without the others
  old/chat_threads.db     Alma before the traces (unsupported)
  live/chat_threads.db, live-states/state-N.db
                          states of one database, copied in turn to `live` and read incrementally
  history/chat_threads.db, history-states/state-N.db
                          one database before and after Alma's clean-up, analyzed in turn
The tables have the exact DDL of Alma's schema (server-go/internal/schema/tables.go, commit 6cfdd3ed) but for columns
that later migrations add and nothing reads. Every value is synthetic. Expectations are written here from what this
file writes, never by a reader.
"""
import json
import os
import shutil
import sqlite3
import sys
from datetime import datetime, timezone
from pathlib import Path

DAY0 = 1798502400000  # 2026-12-29T00:00:00Z, ms
SINCE = DAY0 - 15 * 60_000


def at(h, m=0, s=0, ms=0, day=0):
    """Unix ms of 2026-12-29 (+day) hh:mm:ss.ms UTC."""
    return DAY0 + day * 86_400_000 + ((h * 60 + m) * 60 + s) * 1000 + ms


def iso(ms):
    """Alma's time text."""
    if isinstance(ms, str):
        return ms
    seconds, rest = divmod(ms, 1000)
    return datetime.fromtimestamp(seconds, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%S") + ".%03dZ" % rest


TRACES = """
CREATE TABLE agent_op_traces (
                id TEXT PRIMARY KEY,
                message_id TEXT NOT NULL,
                thread_id TEXT NOT NULL,
                surface TEXT NOT NULL DEFAULT 'chat',
                model TEXT,
                provider_id TEXT,
                status TEXT NOT NULL DEFAULT 'running',
                turn_end_reason TEXT NOT NULL DEFAULT 'unrecorded',
                turn_end_reason_normalized TEXT,
                turn_end_reason_source TEXT NOT NULL DEFAULT 'pending',
                step_count INTEGER NOT NULL DEFAULT 0,
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                cached_input_tokens INTEGER NOT NULL DEFAULT 0,
                cache_write_input_tokens INTEGER NOT NULL DEFAULT 0,
                reasoning_tokens INTEGER NOT NULL DEFAULT 0,
                total_tokens INTEGER NOT NULL DEFAULT 0,
                context_tokens INTEGER NOT NULL DEFAULT 0,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                error_name TEXT,
                error_message TEXT,
                provider_response_id TEXT,
                metadata TEXT,
                started_at TEXT NOT NULL,
                ended_at TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
CREATE TABLE agent_op_trace_steps (
                id TEXT PRIMARY KEY,
                op_id TEXT NOT NULL,
                message_id TEXT NOT NULL,
                thread_id TEXT NOT NULL,
                seq INTEGER NOT NULL,
                step_number INTEGER NOT NULL,
                step_type TEXT NOT NULL,
                raw_finish_reason TEXT,
                finish_reason TEXT,
                input_tokens INTEGER NOT NULL DEFAULT 0,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                cached_input_tokens INTEGER NOT NULL DEFAULT 0,
                cache_write_input_tokens INTEGER NOT NULL DEFAULT 0,
                reasoning_tokens INTEGER NOT NULL DEFAULT 0,
                total_tokens INTEGER NOT NULL DEFAULT 0,
                tool_call_count INTEGER NOT NULL DEFAULT 0,
                tool_names TEXT,
                text_preview TEXT,
                warnings TEXT,
                provider_response_id TEXT,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                metadata TEXT,
                created_at TEXT NOT NULL
            );
CREATE INDEX idx_agent_op_traces_message ON agent_op_traces(message_id);
CREATE INDEX idx_agent_op_traces_thread ON agent_op_traces(thread_id, started_at DESC);
CREATE INDEX idx_agent_op_traces_status ON agent_op_traces(status);
CREATE INDEX idx_agent_op_trace_steps_op ON agent_op_trace_steps(op_id, seq);
CREATE INDEX idx_agent_op_trace_steps_thread ON agent_op_trace_steps(thread_id);
CREATE INDEX idx_agent_op_trace_steps_created_at ON agent_op_trace_steps(created_at);
"""
CHATS = """
CREATE TABLE chat_threads (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                model TEXT,
                is_generating BOOLEAN DEFAULT FALSE,
                reasoning_effort TEXT DEFAULT 'medium',
                metadata TEXT DEFAULT '{}',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
CREATE TABLE chat_messages (
                id TEXT PRIMARY KEY,
                thread_id TEXT NOT NULL,
                parent_id TEXT,
                slot_id TEXT,
                depth INTEGER NOT NULL DEFAULT 0,
                message TEXT NOT NULL,
                timestamp TEXT NOT NULL,
                metadata TEXT DEFAULT '{}',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                FOREIGN KEY (thread_id) REFERENCES chat_threads(id) ON DELETE CASCADE
            );
"""
REST = """
CREATE TABLE providers (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                type TEXT NOT NULL,
                api_key TEXT NOT NULL,
                models TEXT NOT NULL,
                base_url TEXT,
                api_version TEXT,
                enabled BOOLEAN NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
CREATE TABLE workspaces (
                id TEXT PRIMARY KEY,
                path TEXT NOT NULL,
                name TEXT NOT NULL,
                is_temporary INTEGER NOT NULL DEFAULT 0,
                show_in_list INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
CREATE TABLE usage_records (
                id TEXT PRIMARY KEY,
                message_id TEXT NOT NULL,
                thread_id TEXT NOT NULL,
                model TEXT,
                provider_id TEXT,
                date TEXT NOT NULL,
                input_tokens INTEGER DEFAULT 0,
                output_tokens INTEGER DEFAULT 0,
                cached_input_tokens INTEGER DEFAULT 0,
                cache_write_input_tokens INTEGER DEFAULT 0,
                reasoning_tokens INTEGER DEFAULT 0,
                total_tokens INTEGER DEFAULT 0,
                timestamp TEXT NOT NULL,
                created_at TEXT NOT NULL,
                FOREIGN KEY (message_id) REFERENCES chat_messages(id) ON DELETE CASCADE,
                FOREIGN KEY (thread_id) REFERENCES chat_threads(id) ON DELETE CASCADE
            );
CREATE TABLE aux_usage_records (
                id TEXT PRIMARY KEY,
                purpose TEXT NOT NULL,
                model TEXT,
                provider_id TEXT,
                thread_id TEXT,
                date TEXT NOT NULL,
                input_tokens INTEGER DEFAULT 0,
                output_tokens INTEGER DEFAULT 0,
                cached_input_tokens INTEGER DEFAULT 0,
                cache_write_input_tokens INTEGER DEFAULT 0,
                reasoning_tokens INTEGER DEFAULT 0,
                total_tokens INTEGER DEFAULT 0,
                timestamp TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
ALTER TABLE chat_threads ADD COLUMN workspace_id TEXT REFERENCES workspaces(id) ON DELETE SET NULL;
ALTER TABLE workspaces ADD COLUMN is_session INTEGER NOT NULL DEFAULT 0;
CREATE INDEX idx_usage_records_message_id ON usage_records(message_id);
CREATE INDEX idx_usage_records_thread_id ON usage_records(thread_id);
CREATE INDEX idx_usage_records_timestamp ON usage_records(timestamp);
CREATE INDEX idx_aux_usage_records_date ON aux_usage_records(date);
CREATE INDEX idx_aux_usage_records_timestamp ON aux_usage_records(timestamp);
"""
CLAUDE, CODEX, GPU, OLLAMA, AGENT = ("anthropic-main", "plugin:openai-codex-auth:openai-codex", "home-gpu", "local-ollama",
                                     "claude-code-1")
PROVIDERS = ((CLAUDE, "anthropic"), (GPU, "custom"), (OLLAMA, "ollama"), (AGENT, "acp"))
WORKSPACES = (("ws-atlas", "/Users/dev/projects/atlas", 0, 0), ("ws-beta", "C:\\work\\beta\\", 0, 0),
              ("ws-temp", "/Users/dev/alma-temp/k3f9", 1, 0), ("ws-session", "/Users/dev/Documents/Alma/2026-12-29", 0, 1))


class Db:
    """Writes one Alma database."""

    def __init__(self, path, tables=TRACES + CHATS + REST, wal=False, keep=False):
        self.path = Path(path)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        if not keep and self.path.exists():
            os.remove(self.path)
        self.db = sqlite3.connect(str(self.path))
        if keep:
            return
        self.db.execute("PRAGMA page_size = 1024")
        if wal:
            self.db.execute("PRAGMA journal_mode = WAL")
        self.db.executescript(tables)
        if "CREATE TABLE providers" in tables:
            stamp = iso(at(0, day=-90))
            for provider, kind in PROVIDERS:
                self.insert("providers", id=provider, name="(name, never read)", type=kind, api_key="(key, never read)",
                            models="[]", created_at=stamp, updated_at=stamp)
            for workspace, folder, temporary, session in WORKSPACES:
                self.insert("workspaces", id=workspace, path=folder, name="(name, never read)", is_temporary=temporary,
                            is_session=session, created_at=stamp, updated_at=stamp)

    def insert(self, table, **values):
        self.db.execute("INSERT INTO %s (%s) VALUES (%s)" % (table, ", ".join(values), ", ".join("?" * len(values))),
                        list(values.values()))

    def thread(self, thread, workspace=None, metadata=None):
        self.insert("chat_threads", id=thread, title="(title, never read)", metadata=json.dumps(metadata or {}),
                    created_at=iso(at(0)), updated_at=iso(at(0)), workspace_id=workspace)

    def op(self, thread, message, started, model, provider, surface="chat"):
        """The row Alma inserts before a turn's first request."""
        self.insert("agent_op_traces", id="op_" + message, message_id=message, thread_id=thread, surface=surface,
                    model=model, provider_id=provider, started_at=iso(started), created_at=iso(started),
                    updated_at=iso(started))

    def step(self, message, end, duration, kind, counts, finish="stop"):
        """A finished request: its row, and the op's running totals."""
        op = "op_" + message
        thread, n = self.db.execute("SELECT thread_id, step_count + 1 FROM agent_op_traces WHERE id = ?", (op,)).fetchone()
        tools = 1 if kind == "call_tool" else 0
        self.insert("agent_op_trace_steps", id="%s__%d" % (op, n), op_id=op, message_id=message, thread_id=thread, seq=n,
                    step_number=n - 1, step_type=kind, finish_reason="tool-calls" if tools else finish,
                    input_tokens=counts[0], output_tokens=counts[1], cached_input_tokens=counts[2],
                    cache_write_input_tokens=counts[3], reasoning_tokens=counts[4], total_tokens=counts[0] + counts[1],
                    tool_call_count=tools, tool_names='["(name, never read)"]' if tools else None,
                    text_preview="(preview, never read)", duration_ms=duration, created_at=iso(end))
        self.db.execute("UPDATE agent_op_traces SET step_count = step_count + 1, input_tokens = input_tokens + ?, "
                        "output_tokens = output_tokens + ?, cached_input_tokens = cached_input_tokens + ?, "
                        "cache_write_input_tokens = cache_write_input_tokens + ?, "
                        "reasoning_tokens = reasoning_tokens + ?, updated_at = ? WHERE id = ?",
                        (*counts, iso(end), op))

    def end(self, message, status, ended, updated=None):
        self.db.execute("UPDATE agent_op_traces SET status = ?, ended_at = ?, updated_at = ? WHERE id = ?",
                        (status, None if ended is None else iso(ended), iso(ended if updated is None else updated),
                         "op_" + message))

    def usage(self, message, thread, model, counts, timestamp, created):
        self.insert("usage_records", id="usage_" + message, message_id=message, thread_id=thread, model=model,
                    provider_id=model.split(":")[0] if ":" in model else None, date=iso(timestamp)[:10],
                    **self.counts(counts), timestamp=iso(timestamp), created_at=iso(created))

    def aux(self, row, purpose, model, thread, counts, timestamp):
        self.insert("aux_usage_records", id=row, purpose=purpose, model=model, thread_id=thread,
                    provider_id=model.split(":")[0] if model and ":" in model else None, date=iso(timestamp)[:10],
                    **self.counts(counts), timestamp=iso(timestamp), created_at=iso(timestamp))

    @staticmethod
    def counts(counts):
        return dict(input_tokens=counts[0], output_tokens=counts[1], cached_input_tokens=counts[2],
                    cache_write_input_tokens=counts[3], reasoning_tokens=counts[4], total_tokens=counts[0] + counts[1])

    def close(self):
        self.db.commit()
        self.db.execute("PRAGMA wal_checkpoint(TRUNCATE)")
        self.db.close()
        for suffix in ("-wal", "-shm"):
            if os.path.exists(str(self.path) + suffix):
                os.remove(str(self.path) + suffix)


def call(row, agent, end, inp, out, cached=0, write=0, reasoning=0, model=None, provider=None, start=None, requests=1):
    return dict(key="alma:" + row, startMs=start, endMs=end, firstMs=None, input=inp, cachedInput=cached,
                cacheWriteInput=write, cacheWrite1hInput=0, output=out, reasoning=reasoning, model=model,
                provider=provider, final=True, fast=False, requestCount=requests, agentId=agent)


def ordered(calls):
    return sorted(calls, key=lambda r: (r["endMs"], r["key"]))


def view(project, cwd, model, phase, last, calls, in_flight=None, parent=None, subagent=False, malformed=0):
    return dict(project=project, cwdPath=cwd, model=model, isSubagent=subagent, parentId=parent, phase=phase,
                inFlightStartMs=in_flight, lastLineMs=last, malformedLines=malformed, responses=ordered(calls))


ATLAS = "/Users/dev/projects/atlas"
OPUS, SOL, OSS = CLAUDE + ":claude-opus-5-6", CODEX + ":gpt-6.2-sol", GPU + ":gpt-oss:20b"


def write_data(base):
    """Every kind of row. Returns its label, the agents and the calls without a tracked agent of the startup read."""
    db = Db(base / "data" / "chat_threads.db", wal=True)
    label = "alma/data/chat_threads.db"
    agents, others = {}, []

    # th-atlas: a turn with tools, a sub-agent and side calls; then a turn the user stopped.
    a1, sub = label + "#th-atlas", label + "#op_sub_task-1"
    db.thread("th-atlas", "ws-atlas", {"titleSource": "auto"})
    db.op("th-atlas", "th-atlas--m1", at(10), OPUS, CLAUDE)
    db.aux("aux_see", "vision", CLAUDE + ":claude-sonnet-5-6", "th-atlas", (1500, 60, 0, 0, 0), at(10, 0, 1))
    db.op("th-atlas", "sub_task-1", at(10, 0, 2), "gpt-oss:20b", "ollama", surface="subagent")
    db.step("sub_task-1", at(10, 0, 3), 1000, "call_tool", (2000, 40, 0, 0, 0))
    db.step("sub_task-1", at(10, 0, 5, 200), 2200, "call_llm", (2100, 110, 0, 0, 30))
    db.end("sub_task-1", "completed", at(10, 0, 5, 210))
    db.aux("aux_run", "subagent", OLLAMA + ":gpt-oss:20b", "th-atlas", (4100, 150, 0, 0, 30), at(10, 0, 5, 220))
    db.step("th-atlas--m1", at(10, 0, 6, 500), 6500, "call_tool", (12000, 300, 9000, 2000, 120))
    db.step("th-atlas--m1", at(10, 0, 9), 2500, "call_llm", (12400, 500, 11000, 400, 200))
    db.end("th-atlas--m1", "completed", at(10, 0, 9, 40))
    db.usage("th-atlas--m1", "th-atlas", OPUS, (24400, 800, 20000, 2400, 320), at(10), at(10, 0, 9, 100))
    db.aux("aux_title", "tool", OSS, "th-atlas", (800, 12, 0, 0, 0), at(10, 0, 10))
    db.aux("aux_memory", "tool", CLAUDE + ":claude-haiku-5-5", None, (3000, 80, 1000, 0, 0), at(10, 0, 12))
    db.aux("aux_empty", "tool", OSS, None, (0, 0, 0, 0, 0), at(10, 0, 13))
    db.op("th-atlas", "th-atlas--m2", at(10, 5), OPUS, CLAUDE)
    db.step("th-atlas--m2", at(10, 5, 4), 4000, "call_tool", (12900, 90, 12000, 0, 0))
    db.end("th-atlas--m2", "aborted", at(10, 5, 6))
    db.aux("aux_stop", "turn", OPUS, "th-atlas", (12900, 90, 12000, 0, 0), at(10, 5, 6, 50))
    agents[a1] = view("atlas", ATLAS, "claude-opus-5-6", "idle", at(10, 5, 6), [
        call("aux_see", a1, at(10, 0, 1), 1500, 60, model="claude-sonnet-5-6", provider="anthropic"),
        call("op_th-atlas--m1__1", a1, at(10, 0, 6, 500), 12000, 300, 9000, 2000, 120, "claude-opus-5-6", "anthropic"),
        call("op_th-atlas--m1__2", a1, at(10, 0, 9), 12400, 500, 11000, 400, 200, "claude-opus-5-6", "anthropic",
             start=at(10, 0, 6, 500)),
        call("aux_title", a1, at(10, 0, 10), 800, 12, model="gpt-oss:20b", provider="custom"),
        call("op_th-atlas--m2__1", a1, at(10, 5, 4), 12900, 90, 12000, model="claude-opus-5-6", provider="anthropic")])
    agents[sub] = view("atlas", ATLAS, "gpt-oss:20b", "idle", at(10, 0, 5, 210), [
        call("op_sub_task-1__1", sub, at(10, 0, 3), 2000, 40, model="gpt-oss:20b", provider="ollama"),
        call("op_sub_task-1__2", sub, at(10, 0, 5, 200), 2100, 110, reasoning=30, model="gpt-oss:20b", provider="ollama",
             start=at(10, 0, 3))], parent=a1, subagent=True)
    others.append(call("aux_memory", label + "#background", at(10, 0, 12), 3000, 80, 1000, model="claude-haiku-5-5",
                       provider="anthropic"))

    # th-side: a side chat of th-atlas on a plugin's model; a failed request without counts, one without a duration.
    a2 = label + "#th-side"
    db.thread("th-side", "ws-beta", {"side": {"parent": "th-atlas", "base": 4, "run": True}})
    db.op("th-side", "th-side--m1", at(10, 10), SOL, CODEX)
    db.step("th-side--m1", at(10, 10, 3), 3000, "call_llm", (5000, 700, 0, 0, 640))
    db.end("th-side--m1", "completed", at(10, 10, 3, 50))
    db.op("th-side", "th-side--m2", at(10, 12), SOL, CODEX)
    db.step("th-side--m2", at(10, 12, 1), 1000, "call_llm", (0, 0, 0, 0, 0), finish="error")
    db.step("th-side--m2", at(10, 12, 5), 0, "call_llm", (5200, 10, 0, 0, 0), finish=None)
    db.end("th-side--m2", "error", None, updated=at(10, 12, 5, 20))
    agents[a2] = view("beta", "C:\\work\\beta\\", "gpt-6.2-sol", "idle", at(10, 12, 5, 20), [
        call("op_th-side--m1__1", a2, at(10, 10, 3), 5000, 700, reasoning=640, model="gpt-6.2-sol", start=at(10, 10)),
        call("op_th-side--m2__2", a2, at(10, 12, 5), 5200, 10, model="gpt-6.2-sol")], parent=a1)

    # th-steered: steered after two requests; the turn's total is on the new reply, the op stays `running`.
    a3 = label + "#th-steered"
    db.thread("th-steered", "ws-session")
    db.op("th-steered", "th-steered--m1", at(10, 20), OSS, GPU)
    db.step("th-steered--m1", at(10, 20, 4), 4000, "call_tool", (1000, 50, 0, 0, 0))
    db.step("th-steered--m1", at(10, 20, 8), 4000, "call_tool", (1100, 60, 200, 0, 10))
    db.usage("th-steered--m2", "th-steered", OSS, (4600, 260, 900, 0, 30), at(10, 20, 9), at(10, 20, 20))
    agents[a3] = view("Alma", None, "gpt-oss:20b", "idle", at(10, 20, 20), [
        call("op_th-steered--m1__1", a3, at(10, 20, 4), 1000, 50, model="gpt-oss:20b", provider="custom"),
        call("op_th-steered--m1__2", a3, at(10, 20, 8), 1100, 60, 200, reasoning=10, model="gpt-oss:20b",
             provider="custom"),
        call("usage_th-steered--m2", a3, at(10, 20, 9), 2500, 150, 700, reasoning=20, model="gpt-oss:20b",
             provider="custom")])

    # th-before: steered before 0.4.3005, so the reply's row holds the last request only.
    a4 = label + "#th-before"
    db.thread("th-before", "ws-atlas")
    db.op("th-before", "th-before--m1", at(10, 30), OPUS, CLAUDE)
    db.step("th-before--m1", at(10, 30, 2), 2000, "call_tool", (9000, 100, 0, 0, 0))
    db.step("th-before--m1", at(10, 30, 4), 2000, "call_tool", (9100, 200, 0, 0, 0))
    db.usage("th-before--m2", "th-before", OPUS, (9300, 40, 0, 0, 0), at(10, 30, 5), at(10, 30, 8))
    # The next turn's reply was written without a trace: the row belongs to another turn than the last op.
    db.op("th-before", "th-before--m3", at(10, 32), OPUS, CLAUDE)
    db.step("th-before--m3", at(10, 32, 3), 3000, "call_llm", (100, 10, 0, 0, 0))
    db.end("th-before--m3", "completed", at(10, 32, 3, 30))
    db.usage("th-before--m3", "th-before", OPUS, (100, 10, 0, 0, 0), at(10, 32), at(10, 32, 3, 60))
    db.usage("th-before--m4", "th-before", OPUS, (150, 15, 0, 0, 0), at(10, 33), at(10, 33, 4))
    agents[a4] = view("atlas", ATLAS, "claude-opus-5-6", "idle", at(10, 33, 4), [
        call("op_th-before--m1__1", a4, at(10, 30, 2), 9000, 100, model="claude-opus-5-6", provider="anthropic"),
        call("op_th-before--m1__2", a4, at(10, 30, 4), 9100, 200, model="claude-opus-5-6", provider="anthropic"),
        call("usage_th-before--m2", a4, at(10, 30, 5), 9300, 40, model="claude-opus-5-6", provider="anthropic"),
        call("op_th-before--m3__1", a4, at(10, 32, 3), 100, 10, model="claude-opus-5-6", provider="anthropic",
             start=at(10, 32)),
        call("usage_th-before--m4", a4, at(10, 33), 150, 15, model="claude-opus-5-6", provider="anthropic")])

    # th-cut: steered, then stopped: the total is a `turn` row. th-retry: a `turn` row of a first attempt.
    a5, a6 = label + "#th-cut", label + "#th-retry"
    db.thread("th-cut", "ws-temp", {"side": {"parent": "agent:local:s-1"}, "sideChat": {"host": "local", "session": "s-1"}})
    db.op("th-cut", "th-cut--m1", at(10, 40), OPUS, CLAUDE)
    db.step("th-cut--m1", at(10, 40, 5), 5000, "call_tool", (500, 20, 0, 0, 0))
    db.aux("aux_cut", "turn", OPUS, "th-cut", (1500, 60, 0, 0, 0), at(10, 40, 30))
    db.thread("th-retry", None, {"side": "not an object"})
    db.op("th-retry", "th-retry--m1", at(10, 45), OPUS, CLAUDE)
    db.step("th-retry--m1", at(10, 45, 3), 3000, "call_tool", (700, 30, 0, 0, 0))
    db.aux("aux_retry", "turn", OPUS, "th-retry", (700, 30, 0, 0, 0), at(10, 45, 4))
    db.step("th-retry--m1", at(10, 46), 50000, "call_llm", (710, 40, 0, 0, 0))
    db.end("th-retry--m1", "completed", at(10, 46, 0, 10))
    agents[a5] = view("Alma", None, "claude-opus-5-6", "generating", at(10, 40, 5), [
        call("op_th-cut--m1__1", a5, at(10, 40, 5), 500, 20, model="claude-opus-5-6", provider="anthropic"),
        call("aux_cut", a5, at(10, 40, 30), 1000, 40, model="claude-opus-5-6", provider="anthropic")],
        in_flight=at(10, 40, 5))
    agents[a6] = view("Alma", None, "claude-opus-5-6", "idle", at(10, 46, 0, 10), [
        call("op_th-retry--m1__1", a6, at(10, 45, 3), 700, 30, model="claude-opus-5-6", provider="anthropic"),
        call("op_th-retry--m1__2", a6, at(10, 46), 710, 40, model="claude-opus-5-6", provider="anthropic",
             start=at(10, 45, 10))])

    # th-acp: Claude Code over ACP, with a side call and a sub-agent of its own, then Codex over one of Alma's own entries,
    # whose provider was deleted since. Nothing of it counts.
    db.thread("th-acp", "ws-atlas")
    db.op("th-acp", "th-acp--m1", at(10, 50), AGENT + ":default", AGENT)
    db.step("th-acp--m1", at(10, 50, 9), 9000, "call_tool", (0, 0, 0, 0, 0))
    db.step("th-acp--m1", at(10, 50, 12), 3000, "call_llm", (50000, 900, 40000, 0, 0))
    db.end("th-acp--m1", "completed", at(10, 50, 12, 10))
    db.usage("th-acp--m2", "th-acp", AGENT + ":default", (90000, 1800, 80000, 0, 0), at(10, 51), at(10, 51, 9))
    db.aux("aux_acp", "tool", AGENT + ":default", "th-acp", (700, 7, 0, 0, 0), at(10, 51, 10))
    db.op("th-acp", "sub_task-2", at(10, 50, 1), "default", "acp", surface="subagent")
    db.step("sub_task-2", at(10, 50, 2), 1000, "call_llm", (4000, 90, 0, 0, 0))
    db.op("th-acp", "th-acp--m3", at(10, 52), "codex-acp:gpt-6.3-astra", "codex-acp")
    db.step("th-acp--m3", at(10, 52, 8), 8000, "call_llm", (6000, 120, 5000, 0, 60))
    db.end("th-acp--m3", "completed", at(10, 52, 8, 10))
    db.usage("th-acp--m4", "th-acp", "codex-acp:gpt-6.3-astra", (9000, 180, 8000, 0, 0), at(10, 53), at(10, 53, 9))
    db.aux("aux_acp-2", "tool", "codex-acp:gpt-6.3-astra", "th-acp", (800, 8, 0, 0, 0), at(10, 53, 10))

    # th-deleted: deleted in Alma (no thread row), counts of an old version, broken times.
    a7 = label + "#th-deleted"
    db.op("th-deleted", "th-deleted--m1", at(11), OPUS, CLAUDE)
    db.step("th-deleted--m1", at(11, 0, 2), 2000, "call_llm", (100, 50, 3000, 200, 80))
    db.step("th-deleted--m1", "soon", 10, "call_llm", (10, 10, 0, 0, 0))
    db.end("th-deleted--m1", "completed", at(11, 0, 2, 30))
    db.op("th-deleted", "th-deleted--m2", "soon", "x:y", "x")
    agents[a7] = view("Alma", None, "claude-opus-5-6", "idle", at(11, 0, 2, 30), [
        call("op_th-deleted--m1__1", a7, at(11, 0, 2), 3300, 50, 3000, 200, 50, "claude-opus-5-6", "anthropic",
             start=at(11))], malformed=2)

    # th-night: a turn that began before the startup window and ended in it.
    a8 = label + "#th-night"
    db.thread("th-night", "ws-atlas")
    db.op("th-night", "th-night--m1", at(23, 30, day=-1), "claude-opus-5-6", CLAUDE)
    db.step("th-night--m1", at(23, 40, day=-1), 600_000, "call_tool", (300, 10, 0, 0, 0))
    db.step("th-night--m1", at(0, 5), 1_500_000, "call_llm", (310, 20, 0, 0, 0))
    db.end("th-night--m1", "completed", at(0, 5, 0, 10))
    agents[a8] = view("atlas", ATLAS, "claude-opus-5-6", "idle", at(0, 5, 0, 10), [
        call("op_th-night--m1__2", a8, at(0, 5), 310, 20, model="claude-opus-5-6", provider="anthropic",
             start=at(23, 40, day=-1))])

    # Rows without a trace, and purposes this version does not know.
    db.usage("th-plain--m1", "th-plain", "legacy-model", (200, 20, 0, 0, 0), at(9), at(9, 0, 5))
    db.aux("aux_bot", "channel", None, None, (90, 5, 0, 0, 0), at(12))
    db.aux("aux_later", "somethingNew", OSS, "th-plain", (60, 6, 0, 0, 0), at(12, 1))
    db.aux("aux_yesterday", "tool", OSS, None, (40, 4, 0, 0, 0), at(20, day=-1))
    db.aux("aux_broken", "tool", OSS, None, (40, 4, 0, 0, 0), "soon")
    others += [call("usage_th-plain--m1", label + "#th-plain", at(9), 200, 20, model="legacy-model"),
               call("aux_bot", label + "#background", at(12), 90, 5),
               call("aux_later", label + "#th-plain", at(12, 1), 60, 6, model="gpt-oss:20b", provider="custom")]
    db.close()
    return label, agents, others


def write_copy(base):
    """An older copy of th-atlas that went on by itself, a side call `data` has too, and rows of its own."""
    db = Db(base / "copy" / "chat_threads.db")
    label = "alma/copy/chat_threads.db"
    db.thread("th-atlas", "ws-atlas")
    db.op("th-atlas", "th-atlas--m1", at(10), OPUS, CLAUDE)
    db.step("th-atlas--m1", at(10, 0, 6, 500), 6500, "call_tool", (12000, 300, 9000, 2000, 120))
    db.op("th-atlas", "th-atlas--m9", at(13), OPUS, CLAUDE)
    db.step("th-atlas--m9", at(13, 0, 2), 2000, "call_llm", (70, 7, 0, 0, 0))
    db.aux("aux_memory", "tool", CLAUDE + ":claude-haiku-5-5", None, (3000, 80, 1000, 0, 0), at(10, 0, 12))
    db.aux("aux_own", "tool", OSS, None, (30, 3, 0, 0, 0), at(13, 1))
    db.thread("th-work", "ws-atlas", {"side": {"parent": "th-atlas"}})
    db.op("th-work", "th-work--m1", at(13, 5), OPUS, CLAUDE)
    db.close()
    a1, a2, back = label + "#th-atlas", label + "#th-work", label + "#background"
    own = call("aux_own", back, at(13, 1), 30, 3, model="gpt-oss:20b", provider="custom")
    second = ({a2: view("atlas", ATLAS, "claude-opus-5-6", "generating", at(13, 5), [], in_flight=at(13, 5))}, [own])
    alone = ({
        a1: view("atlas", ATLAS, "claude-opus-5-6", "idle", at(13, 0, 2), [
            call("op_th-atlas--m1__1", a1, at(10, 0, 6, 500), 12000, 300, 9000, 2000, 120, "claude-opus-5-6", "anthropic"),
            call("op_th-atlas--m9__1", a1, at(13, 0, 2), 70, 7, model="claude-opus-5-6", provider="anthropic",
                 start=at(13))]),
        a2: view("atlas", ATLAS, "claude-opus-5-6", "generating", at(13, 5), [], in_flight=at(13, 5), parent=a1),
    }, [call("aux_memory", back, at(10, 0, 12), 3000, 80, 1000, model="claude-haiku-5-5", provider="anthropic"), own])
    return label, second, alone


def write_small(base):
    """Only the trace tables. Without the providers a chat's provider is unknown and a sub-agent's is its label."""
    db = Db(base / "small" / "chat_threads.db", tables=TRACES)
    label = "alma/small/chat_threads.db"
    db.op("th-small", "th-small--m1", at(14), OPUS, CLAUDE)
    db.step("th-small--m1", at(14, 0, 4), 4000, "call_llm", (80, 8, 0, 0, 0))
    db.end("th-small--m1", "completed", at(14, 0, 4, 5))
    db.op("", "sub_task-3", at(14, 1), "qwen3-coder:30b", "ollama", surface="subagent")
    db.step("sub_task-3", at(14, 1, 2), 2000, "call_llm", (90, 9, 0, 0, 0))
    db.close()
    a1, a2 = label + "#th-small", label + "#op_sub_task-3"
    return label, {
        a1: view("Alma", None, "claude-opus-5-6", "idle", at(14, 0, 4, 5), [
            call("op_th-small--m1__1", a1, at(14, 0, 4), 80, 8, model="claude-opus-5-6", start=at(14))]),
        a2: view("Alma", None, "qwen3-coder:30b", "idle", at(14, 1, 2), [
            call("op_sub_task-3__1", a2, at(14, 1, 2), 90, 9, model="qwen3-coder:30b", provider="ollama",
                 start=at(14, 1))], subagent=True)}


def next_state(states, number):
    path = states / ("state-%d.db" % number)
    shutil.copyfile(states / ("state-%d.db" % (number - 1)), path)
    return Db(path, keep=True)


def write_live(base):
    """Successive states of one database, read in turn (METRICS 4.25 *Reading*)."""
    states = base / "live-states"
    states.mkdir(parents=True)
    label = "alma/live/chat_threads.db"
    a1, sub, a2, back = (label + "#" + s for s in ("th-live", "op_sub_task-9", "th-next", "background"))
    opus = dict(model="claude-opus-5-6", provider="anthropic")

    # 1: a running turn after its first request; older rows before the startup window.
    db = Db(states / "state-1.db")
    db.op("th-old", "th-old--m1", at(12, day=-2), OPUS, CLAUDE)
    db.step("th-old--m1", at(12, 0, 5, day=-2), 5000, "call_llm", (10, 1, 0, 0, 0))
    db.end("th-old--m1", "completed", at(12, 0, 5, 9, day=-2))
    db.aux("aux_old", "tool", OSS, None, (20, 2, 0, 0, 0), at(12, 1, day=-2))
    db.thread("th-live", "ws-atlas")
    db.op("th-live", "th-live--m1", at(9), OPUS, CLAUDE)
    db.step("th-live--m1", at(9, 0, 5), 5000, "call_tool", (100, 10, 0, 0, 0))
    db.close()
    c1 = call("op_th-live--m1__1", a1, at(9, 0, 5), 100, 10, **opus)
    steps = [dict(agents={a1: view("atlas", ATLAS, "claude-opus-5-6", "generating", at(9, 0, 5), [c1],
                                   in_flight=at(9, 0, 5))}, others=[])]

    # 2: its last request; the turn has not ended yet. A title call.
    db = next_state(states, 2)
    db.step("th-live--m1", at(9, 0, 8), 3000, "call_llm", (120, 60, 0, 0, 0))
    db.aux("aux_t1", "tool", OSS, None, (30, 3, 0, 0, 0), at(9, 0, 9))
    db.close()
    c2 = call("op_th-live--m1__2", a1, at(9, 0, 8), 120, 60, start=at(9, 0, 5), **opus)
    t1 = call("aux_t1", back, at(9, 0, 9), 30, 3, model="gpt-oss:20b", provider="custom")
    live = view("atlas", ATLAS, "claude-opus-5-6", "idle", at(9, 0, 8), [c1, c2])
    steps.append(dict(agents={a1: live}, others=[t1]))

    # 3: the turn has ended, which an idle agent does not read again; the next one runs with a sub-agent.
    db = next_state(states, 3)
    db.end("th-live--m1", "completed", at(9, 0, 8, 30))
    db.usage("th-live--m1", "th-live", OPUS, (220, 70, 0, 0, 0), at(9), at(9, 0, 8, 60))
    db.op("th-live", "th-live--m2", at(9, 2), SOL, CODEX)
    db.op("th-live", "sub_task-9", at(9, 2, 4), "claude-haiku-5-5", "anthropic", surface="subagent")
    db.close()
    steps.append(dict(agents={
        a1: view("atlas", ATLAS, "gpt-6.2-sol", "generating", at(9, 2), [c1, c2], in_flight=at(9, 2)),
        sub: view("atlas", ATLAS, "claude-haiku-5-5", "generating", at(9, 2, 4), [], in_flight=at(9, 2, 4), parent=a1,
                  subagent=True)}, others=[t1]))

    # 4: the sub-agent was stopped without a step; the turn went on, was steered and ended under the new reply.
    db = next_state(states, 4)
    db.end("sub_task-9", "aborted", at(9, 2, 9))
    db.step("th-live--m2", at(9, 2, 10), 10000, "call_tool", (200, 20, 0, 0, 0))
    db.usage("th-live--m3", "th-live", SOL, (450, 55, 100, 0, 0), at(9, 2, 11), at(9, 2, 30))
    db.close()
    c3 = call("op_th-live--m2__1", a1, at(9, 2, 10), 200, 20, model="gpt-6.2-sol")
    c4 = call("usage_th-live--m3", a1, at(9, 2, 11), 250, 35, 100, model="gpt-6.2-sol")
    done = view("atlas", ATLAS, "claude-haiku-5-5", "idle", at(9, 2, 9), [], parent=a1, subagent=True)
    steps.append(dict(agents={a1: view("atlas", ATLAS, "gpt-6.2-sol", "idle", at(9, 2, 30), [c1, c2, c3, c4]), sub: done},
                      others=[t1]))

    # 5: the old rows are gone and the others renumbered, as after a clean-up and a VACUUM; a new thread.
    db = next_state(states, 5)
    db.db.execute("DELETE FROM agent_op_trace_steps WHERE op_id = 'op_th-old--m1'")
    db.db.execute("DELETE FROM aux_usage_records WHERE id = 'aux_old'")
    for table in ("agent_op_trace_steps", "aux_usage_records"):
        db.db.execute("UPDATE %s SET rowid = rowid - 1" % table)
    db.thread("th-next", None)
    db.op("th-next", "th-next--m1", at(9, 10), OSS, GPU)
    db.step("th-next--m1", at(9, 10, 6), 6000, "call_tool", (70, 7, 0, 0, 0))
    db.close()
    c5 = call("op_th-next--m1__1", a2, at(9, 10, 6), 70, 7, model="gpt-oss:20b", provider="custom")
    steps.append(dict(agents=dict(steps[-1]["agents"], **{
        a2: view("Alma", None, "gpt-oss:20b", "generating", at(9, 10, 6), [c5], in_flight=at(9, 10, 6))}), others=[t1]))

    # 6: th-live was deleted with its usage rows (its calls stay); th-next failed.
    db = next_state(states, 6)
    db.db.execute("DELETE FROM usage_records WHERE thread_id = 'th-live'")
    db.db.execute("DELETE FROM chat_threads WHERE id = 'th-live'")
    db.end("th-next--m1", "error", at(9, 10, 20))
    db.aux("aux_t2", "tool", OSS, None, (40, 4, 0, 0, 0), at(9, 11))
    db.close()
    t2 = call("aux_t2", back, at(9, 11), 40, 4, model="gpt-oss:20b", provider="custom")
    before = steps[-1]["agents"]
    steps.append(dict(agents={
        a1: dict(before[a1], project="Alma", cwdPath=None), sub: dict(before[sub], project="Alma", cwdPath=None),
        a2: view("Alma", None, "gpt-oss:20b", "idle", at(9, 10, 20), [c5])}, others=[t1, t2]))

    (base / "live").mkdir()
    shutil.copyfile(states / "state-1.db", base / "live" / "chat_threads.db")
    return dict(database=label, sinceMs=SINCE, states=["state-%d.db" % n for n in range(1, len(steps) + 1)], steps=steps)


def date_entry(ops, step_count, steps, aux, usage, calls):
    return dict(ops=ops, stepCount=step_count, steps=steps, aux=aux, usage=usage, responses=ordered(calls))


def write_history(base):
    """A database before and after Alma deleted old steps and aux rows and the user a thread (4.25 *History*)."""
    states = base / "history-states"
    states.mkdir(parents=True)
    label = "alma/history/chat_threads.db"
    a1, a2, a3, back = (label + "#" + s for s in ("th-long", "th-gone", "th-late", "background"))
    old, eve, today = "2026-11-20", "2026-12-28", "2026-12-29"
    opus = dict(model="claude-opus-5-6", provider="anthropic")

    db = Db(states / "state-1.db")
    db.thread("th-long", "ws-atlas")
    db.op("th-long", "th-long--m1", at(10, day=-39), OPUS, CLAUDE)
    db.step("th-long--m1", at(10, 0, 5, day=-39), 5000, "call_tool", (100, 10, 0, 0, 0))
    db.step("th-long--m1", at(10, 0, 9, day=-39), 4000, "call_tool", (200, 20, 50, 0, 0))
    db.step("th-long--m1", at(10, 0, 12, day=-39), 3000, "call_llm", (300, 90, 60, 0, 30))
    db.end("th-long--m1", "completed", at(10, 0, 12, 10, day=-39))
    db.aux("aux_h1", "tool", OSS, None, (40, 4, 0, 0, 0), at(10, 1, day=-39))
    db.usage("th-gone--m1", "th-gone", OPUS, (500, 50, 0, 0, 0), at(11, day=-39), at(11, 0, 4, day=-39))
    # A turn over midnight belongs to the date it started on, with all its steps.
    db.op("th-long", "th-long--m2", at(23, 59, 50, day=-1), OPUS, CLAUDE)
    db.step("th-long--m2", at(23, 59, 58, day=-1), 8000, "call_tool", (400, 40, 0, 0, 0))
    db.step("th-long--m2", at(0, 0, 4), 6000, "call_llm", (410, 41, 0, 0, 0))
    db.end("th-long--m2", "completed", at(0, 0, 4, 10))
    db.aux("aux_h2", "subagent", OSS, "th-long", (77, 7, 0, 0, 0), at(12))
    db.close()
    s1 = call("op_th-long--m1__1", a1, at(10, 0, 5, day=-39), 100, 10, **opus)
    s2 = call("op_th-long--m1__2", a1, at(10, 0, 9, day=-39), 200, 20, 50, **opus)
    s3 = call("op_th-long--m1__3", a1, at(10, 0, 12, day=-39), 300, 90, 60, reasoning=30, start=at(10, 0, 9, day=-39), **opus)
    u1 = call("usage_th-gone--m1", a2, at(11, day=-39), 500, 50, **opus)
    first = {
        old: date_entry(1, 3, 3, 1, 1, [s1, s2, s3, u1, call("aux_h1", back, at(10, 1, day=-39), 40, 4,
                                                            model="gpt-oss:20b", provider="custom")]),
        eve: date_entry(1, 2, 2, 0, 0, [
            call("op_th-long--m2__1", a1, at(23, 59, 58, day=-1), 400, 40, **opus),
            call("op_th-long--m2__2", a1, at(0, 0, 4), 410, 41, start=at(23, 59, 58, day=-1), **opus)]),
        today: date_entry(0, 0, 0, 1, 0, []),
    }

    db = next_state(states, 2)
    db.db.execute("DELETE FROM agent_op_trace_steps WHERE id IN ('op_th-long--m1__1', 'op_th-long--m1__2')")
    db.db.execute("DELETE FROM aux_usage_records WHERE id = 'aux_h1'")
    db.db.execute("DELETE FROM usage_records WHERE thread_id = 'th-gone'")
    db.op("th-late", "th-late--m1", at(13), OPUS, CLAUDE)
    db.step("th-late--m1", at(13, 0, 6), 6000, "call_llm", (600, 60, 0, 0, 0))
    db.close()
    now = date_entry(1, 1, 1, 1, 0, [call("op_th-late--m1__1", a3, at(13, 0, 6), 600, 60, start=at(13), **opus)])
    # An analysis that starts here has only the op's totals for its deleted steps.
    rest = call("op_th-long--m1", a1, at(10, 0, 12, 10, day=-39), 300, 30, 50, requests=2, **opus)
    fresh = {old: date_entry(1, 3, 1, 0, 0, [s3, rest]), eve: first[eve], today: now}

    (base / "history").mkdir()
    shutil.copyfile(states / "state-1.db", base / "history" / "chat_threads.db")
    return dict(database=label, states=["state-1.db", "state-2.db"], steps=[first, dict(first, **{today: now})],
                fresh=fresh)


def write_old(base):
    db = Db(base / "old" / "chat_threads.db", tables=CHATS)
    db.close()
    return "alma/old/chat_threads.db"


def automatic():
    mac, linux, windows = "/Users/dev", "/home/dev", "C:\\Users\\dev"
    roaming = "C:\\Users\\dev\\AppData\\Roaming"

    def case(platform, home, folders, **env):
        return dict(platform=platform, home=home, env=env, folders=folders)
    return [
        case("macos", mac, ["/Users/dev/Library/Application Support/alma"]),
        case("macos", mac, ["/srv/alma-data"], ALMA_DATA_DIR="/srv/alma-data"),
        case("macos", mac, ["/Users/dev/Library/Application Support/alma"], ALMA_DATA_DIR=""),
        case("windows", windows, [roaming + "\\alma"], APPDATA=roaming),
        case("windows", windows, [roaming + "\\alma"], APPDATA=""),
        case("windows", windows, ["D:\\alma"], ALMA_DATA_DIR="D:\\alma", APPDATA=roaming),
        case("linux", linux, ["/home/dev/.config/alma", "/home/dev/.local/share/alma"]),
        case("linux", linux, ["/cfg/alma", "/data/alma"], XDG_CONFIG_HOME="/cfg", XDG_DATA_HOME="/data"),
        case("linux", linux, ["/home/dev/.config/alma", "/home/dev/.local/share/alma"], XDG_CONFIG_HOME="",
             XDG_DATA_HOME=""),
        case("linux", linux, ["/srv/alma-data"], ALMA_DATA_DIR="/srv/alma-data", XDG_CONFIG_HOME="/cfg"),
    ]


MODELS = {
    "openai:gpt-6.2-sol": ["gpt-6.2-sol", "openai"],
    " home-gpu:gpt-oss:20b ": ["gpt-oss:20b", "home-gpu"],
    "plugin:openai-codex-auth:openai-codex:gpt-6.2-sol": ["gpt-6.2-sol", "plugin:openai-codex-auth:openai-codex"],
    "plugin:a:b:model:free": ["model:free", "plugin:a:b"],
    "plugin:a:b": ["plugin:a:b", None],
    "plugin:a:b:": ["plugin:a:b:", None],
    ":model": [":model", None],
    "provider:": ["provider:", None],
    "bare-model": ["bare-model", None],
    "  ": [None, None],
}


def main(root):
    base = Path(root) / "alma"
    if base.exists():
        shutil.rmtree(base)
    data_label, data_agents, data_others = write_data(base)
    copy_label, second, alone = write_copy(base)
    small_label, small_agents = write_small(base)
    old_label = write_old(base)
    expected = {
        "_comment": "Written by spec/tools/alma_fixtures.py; checked by spec/tools/alma_reference.py (METRICS 4.25). Times "
                    "are Unix ms (2026-12-29 UTC). `automatic`: the folders of the automatic entry for a platform, an "
                    "environment and a home. `models`: [model id, provider id] of a `model` value. `scenarios`: the startup "
                    "read of a location list; `others` are the calls whose agent is not tracked. `live`: each state is "
                    "copied over `database` in turn and read again by the same reader. `history`: likewise for the "
                    "analysis, keeping what it stored; `fresh` is an analysis that starts with the last state. Responses "
                    "are in the order of endMs, then key.",
        "automatic": automatic(),
        "models": MODELS,
        "scenarios": {
            "startup": dict(locations=["alma/data", "alma/copy", "alma/data", "alma/none"], sinceMs=SINCE,
                            databases=[data_label, copy_label], unsupported=[], agents=dict(data_agents, **second[0]),
                            others=ordered(data_others + second[1])),
            "copyAlone": dict(locations=["alma/copy"], sinceMs=SINCE, databases=[copy_label], unsupported=[],
                              agents=alone[0], others=ordered(alone[1])),
            "fewTables": dict(locations=["alma/old", "alma/small"], sinceMs=SINCE, databases=[old_label, small_label],
                              unsupported=[old_label], agents=small_agents, others=[]),
        },
        "live": write_live(base),
        "history": write_history(base),
    }
    (Path(root) / "alma-expected.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n",
                                                   encoding="utf-8")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..",
                                                            "fixtures"))
