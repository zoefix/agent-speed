"""Alma desktop (METRICS 4.25). One SQLite statement = one snapshot, including the live WAL."""
import json
import os
import sqlite3
import sys
from contextlib import closing
from pathlib import Path

NAME = "chat_threads.db"


def automatic(env, home, platform):
    if env.get("ALMA_DATA_DIR"):
        return Path(env["ALMA_DATA_DIR"])
    if platform == "darwin":
        return home / "Library/Application Support/alma"
    if platform == "win32":
        return Path(env.get("APPDATA") or home / "AppData/Roaming") / "alma"
    data = Path(env.get("XDG_DATA_HOME") or home / ".local/share") / "alma"
    config = Path(env.get("XDG_CONFIG_HOME") or home / ".config") / "alma"
    return config if not (data / NAME).is_file() and (config / NAME).is_file() else data


# Trace headers can change in place. Only the three append streams have rowid watermarks.
QUERY = """
WITH cutoff AS (SELECT coalesce(strftime('%Y-%m-%dT%H:%M:%fZ', ?1/1000.0, 'unixepoch'), '') AS stamp),
acp AS (SELECT lower(id) AS id FROM providers WHERE lower(type)='acp'
        UNION SELECT lower(name) FROM providers WHERE lower(type)='acp' AND name<>''),
events(kind, cursor, id, thread, model, provider, stamp, duration, input, output, cached, written, reasoning) AS (
    SELECT 'step', s.rowid, s.id, t.thread_id, t.model, t.provider_id, s.created_at,
           CASE WHEN s.step_type='call_llm' AND s.tool_call_count=0 THEN s.duration_ms END,
           s.input_tokens, s.output_tokens, s.cached_input_tokens, s.cache_write_input_tokens, s.reasoning_tokens
    FROM agent_op_trace_steps s JOIN agent_op_traces t ON t.id=s.op_id
    WHERE s.rowid>?2 AND s.created_at >= (SELECT stamp FROM cutoff)
    UNION ALL
    SELECT CASE WHEN status='running' THEN 'running' ELSE 'trace' END, 0, id, thread_id, model, provider_id,
           CASE WHEN status='running' THEN updated_at ELSE ended_at END, NULL,
           CASE WHEN status<>'running' AND NOT EXISTS (SELECT 1 FROM agent_op_trace_steps WHERE op_id=t.id)
                THEN input_tokens END, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM agent_op_traces t WHERE status='running' OR ended_at >= (SELECT stamp FROM cutoff)
    UNION ALL
    SELECT 'usage', u.rowid, id, thread_id, model, provider_id, timestamp, NULL,
           input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM usage_records u WHERE u.rowid>?3 AND timestamp >= (SELECT stamp FROM cutoff)
      AND NOT EXISTS (SELECT 1 FROM agent_op_traces WHERE message_id=u.message_id)
    UNION ALL
    SELECT 'aux', rowid, id, thread_id, model, provider_id, timestamp, NULL,
           input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens
    FROM aux_usage_records WHERE rowid>?4 AND timestamp >= (SELECT stamp FROM cutoff)
      AND purpose NOT IN ('subagent','turn')
),
candidates AS (
    SELECT *, lower(trim(coalesce(provider,''))) AS p, lower(trim(coalesce(model,''))) AS m FROM events
)
SELECT kind, cursor, e.id, coalesce(nullif(thread,''),'@aux'), e.model, stamp, duration, input, output, cached, written, reasoning,
       w.path, nullif(c.parent_thread_id,'')
FROM candidates e LEFT JOIN chat_threads c ON c.id=e.thread LEFT JOIN workspaces w ON w.id=c.workspace_id
WHERE p NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
  AND substr(m,1,instr(m||':',':')-1) NOT IN (SELECT id FROM acp WHERE id IS NOT NULL)
  AND ':'||p||':'||m||':' NOT LIKE '%-acp:%'
  AND ':'||p||':'||m||':' NOT LIKE '%:acp-%'
  AND ':'||p||':'||m||':' NOT LIKE '%:acp:%'
ORDER BY stamp, kind='running', kind, e.id
"""


class Database:
    def __init__(self, path):
        self.path = path
        self.cursors = dict(step=0, usage=0, aux=0)
        self.agents = {}

    def read(self, since_ms=None):
        from reference import FileState, basename, emit, num, parse_ts

        wal = Path(str(self.path) + "-wal")
        if wal.exists() and not Path(str(self.path) + "-shm").exists():
            raise sqlite3.OperationalError("WAL index not ready")
        mode = "mode=ro" if wal.exists() else "immutable=1"
        with closing(sqlite3.connect(self.path.absolute().as_uri() + "?" + mode, uri=True, timeout=2)) as db:
            rows = list(db.execute(QUERY, (since_ms, *self.cursors.values())))
        added = []
        for kind, cursor, rid, thread, raw, stamp, duration, inp, out, read, write, reason, cwd, parent in rows:
            if kind in self.cursors:
                self.cursors[kind] = max(self.cursors[kind], cursor)
            end = parse_ts(stamp)
            if end is None or not thread or not rid:
                continue
            model = (raw.rsplit(":", 1)[-1].strip() or None) if isinstance(raw, str) else None
            if thread not in self.agents:
                agent = FileState(str(self.path) + "#" + thread, "alma")
                agent.id = agent.path
                agent.parent_id = str(self.path) + "#" + parent if parent else None
                agent.is_subagent = bool(parent)
                agent.cwd = cwd
                agent.project = basename(cwd)
                self.agents[thread] = agent
            agent = self.agents[thread]
            if agent.last_line is None or end >= agent.last_line:
                agent.last_line = end
                agent.model = model or agent.model
                agent.phase = "generating" if kind == "running" else "idle"
                agent.in_flight = end if kind == "running" else None
            # NULL input on a header marks phase only: never emit a running or already itemized total.
            if kind in ("running", "trace") and inp is None:
                continue
            inp, out = num(inp), num(out)
            key = "alma:" + kind + ":" + rid
            if not (inp or out) or key in agent.responses:
                continue
            cached = min(inp, num(read))
            tokens = dict(input=inp, output=out, cachedInput=cached, cacheWriteInput=min(inp - cached, num(write)),
                          reasoning=min(out, num(reason)))
            start = end - duration if type(duration) is int and 0 < duration <= 900000 else None
            emit(agent, key, start, end, tokens, model)
            added.append(agent.responses[key])
        return added


def collect(locations, since_ms=None):
    agents, seen, keys = {}, set(), set()
    databases = set()
    for location in locations:
        root = automatic(os.environ, Path.home(), sys.platform) if location == "@auto" else Path(location)
        path = (root if root.name == NAME else root / NAME).resolve()
        if path in databases or not path.is_file():
            continue
        databases.add(path)
        db = Database(path)
        try:
            db.read(since_ms)
        except (OSError, sqlite3.Error):
            continue
        for thread, agent in db.agents.items():
            if thread in seen and thread != "@aux":
                continue
            seen.add(thread)
            agent.responses = {k: r for k, r in agent.responses.items() if k not in keys}
            agent.completions = [item for item in agent.completions if item[1] in agent.responses]
            keys.update(agent.responses)
            agents[agent.id] = agent
    return agents


def check_fixtures(root):
    root = Path(root)
    expected = json.loads((root / "alma-expected.json").read_text())
    path = root / "alma" / NAME
    db = Database(path)
    failures = []
    if db.read() != expected["history"]:
        failures.append("Alma history")
    if (set(db.agents) != {"main", "child", "@aux"} or db.agents["main"].project != "Atlas"
            or db.agents["child"].parent_id != db.agents["main"].id or not db.agents["child"].is_subagent):
        failures.append("Alma threads and workspace")
    if sum(len(a.responses) for a in collect([path.parent, path]).values()) != len(expected["history"]):
        failures.append("Alma overlapping locations")
    if db.read():
        failures.append("Alma repeated read")
    live = Database(path)
    for i, want in enumerate(expected["live"]):
        live.path = root / "alma" / f"state-{i}.db"
        if live.read(expected["sinceMs"]) != want or live.agents["main"].phase != expected["phases"][i]:
            failures.append(f"Alma live state {i}")
    if Database(live.path).read(expected["sinceMs"]) != expected["restart"]:
        failures.append("Alma restart")
    home = root / "alma"
    for platform, env, want in [
        ("darwin", {}, home / "Library/Application Support/alma"),
        ("win32", {"APPDATA": str(home)}, home / "alma"),
        ("win32", {}, home / "AppData/Roaming/alma"),
        ("linux", {}, home / ".local/share/alma"),
        ("linux", {"XDG_DATA_HOME": str(root)}, home),
        ("linux", {"XDG_CONFIG_HOME": str(root)}, home),
        ("linux", {"ALMA_DATA_DIR": str(home), "XDG_DATA_HOME": str(home)}, home),
    ]:
        if automatic(env, home, platform) != want:
            failures.append(f"Alma automatic directory: {platform} {env}")
    return failures
