#!/usr/bin/env python3
"""Build the synthetic Alma WAL databases and independent expectations for METRICS 4.25."""
import json
import shutil
import sqlite3
import tempfile
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "fixtures"
DAY = 1798675200000  # 2026-12-31 00:00 UTC
COUNTS = "input_tokens INTEGER, output_tokens INTEGER, cached_input_tokens INTEGER, cache_write_input_tokens INTEGER, reasoning_tokens INTEGER"
PLUGIN = "plugin:openai-codex-auth:openai-codex"


def iso(ms):
    return datetime.fromtimestamp((DAY + ms) / 1000, timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def make(path):
    db = sqlite3.connect(path)
    db.executescript(f"""
        PRAGMA journal_mode=WAL;
        CREATE TABLE providers(id TEXT PRIMARY KEY, name TEXT, type TEXT);
        INSERT INTO providers VALUES ('external', 'Remote runner', 'acp');
        CREATE TABLE workspaces(id TEXT PRIMARY KEY, path TEXT);
        INSERT INTO workspaces VALUES ('ws','/home/test/Atlas');
        CREATE TABLE chat_threads(id TEXT PRIMARY KEY, workspace_id TEXT, parent_thread_id TEXT);
        INSERT INTO chat_threads VALUES ('main','ws',NULL), ('child','ws','main');
        CREATE TABLE agent_op_traces(id TEXT PRIMARY KEY, message_id TEXT, thread_id TEXT, provider_id TEXT,
            model TEXT, status TEXT, updated_at TEXT, ended_at TEXT, {COUNTS});
        CREATE TABLE agent_op_trace_steps(id TEXT PRIMARY KEY, op_id TEXT, step_type TEXT, tool_call_count INTEGER,
            duration_ms INTEGER, created_at TEXT, {COUNTS});
        CREATE TABLE usage_records(id TEXT PRIMARY KEY, message_id TEXT, thread_id TEXT, provider_id TEXT,
            model TEXT, timestamp TEXT, {COUNTS});
        CREATE TABLE aux_usage_records(id TEXT PRIMARY KEY, purpose TEXT, thread_id TEXT, provider_id TEXT,
            model TEXT, timestamp TEXT, {COUNTS});
    """)

    def trace(key, provider, model, end, thread="main"):
        db.execute("INSERT INTO agent_op_traces VALUES (?,?,?,?,?,?,?,?,100,40,50,0,2)",
                   (key, key, thread, provider, model, "running" if end is None else "completed",
                    iso(2000 if end is None else end), None if end is None else iso(end)))

    def step(key, op, end, duration, tool=0):
        db.execute("INSERT INTO agent_op_trace_steps VALUES (?,?,?,?,?,?,100,40,50,10,2)",
                   (key, op, "call_tool" if tool else "call_llm", tool, duration, iso(end)))

    def ledger(table, key, purpose, provider="openai", model="openai:gpt-4o-mini", thread="main", end=1000):
        db.execute(f"INSERT INTO {table} VALUES (?,?,?,?,?,?,20,5,25,-1,8)",
                   (key, purpose, thread, provider, model, iso(end)))

    trace("old", "openai", "gpt-4o", -1000000)
    step("old", "old", -1000000, 800)
    # Some pruned subagent traces have no thread id; keep the usage without inventing a session.
    trace("unassigned", "openai", "gpt-4o", -950000, thread="")
    trace("direct", "openai", "openai:gpt-4o", 501)
    step("midnight", "direct", 500, 1500)
    trace("multi", PLUGIN, PLUGIN + ":gpt-6.3-astra", None)
    step("tool", "multi", 1900, 1200, 1)
    ledger("usage_records", "mirror", "direct")
    ledger("usage_records", "legacy", "no-trace")
    ledger("aux_usage_records", "title", "tool", thread=None)
    ledger("aux_usage_records", "title2", "tool", thread=None)
    ledger("aux_usage_records", "sub", "subagent")
    ledger("aux_usage_records", "turn", "turn")
    trace("pruned", "openai", "gpt-4o", 1200)
    trace("custom", "mx123", "mx123:claude-sonnet-4-6", 1400, "child")
    step("custom", "custom", 1400, 0)
    for i, (provider, model) in enumerate([
            ("antigravity-acp", "gemini"), (None, "codex-acp:gpt-4o"), ("PI-ACP", "foo"),
            ("claude-acp", "sonnet"), ("external", "bar"), ("Remote runner", "test"), (None, "external:foo")]):
        key = "excluded" + str(i)
        trace(key, provider, model, 800)
        step(key, key, 800, 700)
        ledger("aux_usage_records", key, "tool", provider, model)
        ledger("usage_records", key, key + "-legacy", provider, model)
    db.commit()
    db.close()


def advance(path, index):
    db = sqlite3.connect(path)
    if index == 1:
        # Equal/older times, unrelated rowid streams, and another finished step on a still-running op.
        db.execute("INSERT INTO aux_usage_records VALUES ('late','tool',NULL,'openai','gpt-4o-mini',?,20,5,25,-1,8)",
                   (iso(1000),))
        db.execute("INSERT INTO agent_op_trace_steps VALUES ('tool2','multi','call_tool',1,100,?,100,40,50,10,2)",
                   (iso(2000),))
    else:
        db.execute("UPDATE agent_op_traces SET status='completed', updated_at=?, ended_at=? WHERE id='multi'",
                   (iso(4901), iso(4901)))
        db.execute("INSERT INTO agent_op_trace_steps VALUES ('answer','multi','call_llm',0,2900,?,100,40,50,10,2)",
                   (iso(4900),))
    db.commit()
    db.close()


def record(key, model, end, duration=None):
    ledger = key.startswith(("aux:", "usage:"))
    return dict(key="alma:" + key, model=model, startMs=DAY + end - duration if duration else None,
                endMs=DAY + end, firstMs=None, input=20 if ledger else 100, output=5 if ledger else 40,
                cachedInput=20 if ledger else 50, cacheWriteInput=0 if ledger or key.startswith("trace:") else 10,
                cacheWrite1hInput=0, reasoning=5 if ledger else 2, final=True, provider=None, fast=False)


def main():
    folder = ROOT / "alma"
    folder.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp) / "chat_threads.db"
        make(path)
        for index in range(3):
            if index:
                advance(path, index)
            shutil.copyfile(path, folder / f"state-{index}.db")
        shutil.copyfile(path, folder / path.name)
    mini, plugin = "gpt-4o-mini", "gpt-6.3-astra"
    seed = [record("step:midnight", "gpt-4o", 500, 1500), record("aux:title", mini, 1000),
            record("aux:title2", mini, 1000), record("usage:legacy", mini, 1000), record("trace:pruned", "gpt-4o", 1200),
            record("step:custom", "claude-sonnet-4-6", 1400), record("step:tool", plugin, 1900)]
    live = [seed, [record("aux:late", mini, 1000), record("step:tool2", plugin, 2000)],
            [record("step:answer", plugin, 4900, 2900)]]
    restart = sorted(sum(live, []), key=lambda row: (row["endMs"], row["key"]))
    older = [record("step:old", "gpt-4o", -1000000, 800), record("trace:unassigned", "gpt-4o", -950000)]
    expected = dict(sinceMs=DAY - 900000, live=live, phases=["generating", "generating", "idle"],
                    restart=restart, history=older + restart)
    (ROOT / "alma-expected.json").write_text(json.dumps(expected, indent=2) + "\n")


if __name__ == "__main__":
    main()
