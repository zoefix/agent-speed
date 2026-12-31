#!/usr/bin/env python3
"""Reference reader for Alma (METRICS 4.25): the database `chat_threads.db`.

`Database.read` is one read of 4.25 *Reading*: the first one is the startup read, later ones read what changed, as the
running app does. `read_dates` is the analysis of 4.25 *History* and `merge_dates` decides which stored dates it
replaces. Speed, history days and pricing are left to reference.py.

  python3 spec/tools/alma_reference.py          checks spec/fixtures/alma-expected.json
"""
import json
import ntpath
import os
import posixpath
import re
import sqlite3
import sys
from collections import OrderedDict
from datetime import datetime, timezone
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from devin_reference import CAP, columns, finite_ms, is_regular, loads, open_database, resolved, token  # noqa: E402
from openbitfun_reference import blank, parse_ts, saturate, text_value  # noqa: E402

SOURCE = "alma"
DB_NAME = "chat_threads.db"
BACKGROUND = "background"
ACP = "acp"
MAX_METADATA = 1024 * 1024
MAX_REQUESTS = 100_000
DATE = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}")
COUNTS = "input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens"
OPS, STEPS, AUX, USAGE = "agent_op_traces", "agent_op_trace_steps", "aux_usage_records", "usage_records"
ROW_TABLES = (OPS, STEPS, AUX, USAGE)
COLUMNS = {
    OPS: "id, message_id, thread_id, surface, model, provider_id, status, step_count, %s, started_at, ended_at, "
         "updated_at" % COUNTS,
    STEPS: "id, op_id, step_type, %s, duration_ms, created_at" % COUNTS,
    AUX: "id, purpose, model, thread_id, %s, timestamp" % COUNTS,
    USAGE: "id, message_id, thread_id, model, %s, timestamp, created_at" % COUNTS,
    "providers": "id, type",
    "chat_threads": "id, workspace_id, metadata",
    "workspaces": "id, path, is_temporary",
}
REQUIRED = (OPS, STEPS)
UNTRACED = "NOT EXISTS (SELECT 1 FROM agent_op_traces o WHERE o.id = 'op_' || r.message_id)"


# --- Roots ------------------------------------------------------------------------------------------------------


def automatic_folders(platform, env=None, home=None):
    """The data folders of the automatic entry (METRICS 4.25): one, on Linux the desktop app's and the server's."""
    env = os.environ if env is None else env
    home = home or os.path.expanduser("~")
    if env.get("ALMA_DATA_DIR"):
        return [env["ALMA_DATA_DIR"]]
    if platform == "windows":
        return [ntpath.join(env.get("APPDATA") or ntpath.join(home, "AppData", "Roaming"), "alma")]
    if platform == "macos":
        return [posixpath.join(home, "Library", "Application Support", "alma")]
    return [posixpath.join(env.get("XDG_CONFIG_HOME") or posixpath.join(home, ".config"), "alma"),
            posixpath.join(env.get("XDG_DATA_HOME") or posixpath.join(home, ".local", "share"), "alma")]


def this_platform():
    return "windows" if os.name == "nt" else "macos" if sys.platform == "darwin" else "linux"


def roots_of(locations, env=None, home=None):
    """The databases of a location list (`"@auto"` = the automatic entry), each once, in list order."""
    databases = []
    for location in locations:
        for folder in automatic_folders(this_platform(), env, home) if location == "@auto" else [location]:
            path = os.path.join(folder, DB_NAME)
            if is_regular(path) and resolved(path) not in map(resolved, databases):
                databases.append(path)
    return databases


# --- Values ------------------------------------------------------------------------------------------------------


def split_model(raw):
    """(model id, provider id) of `<provider id>:<model id>` (METRICS 4.25 *Model*)."""
    value = text_value(raw)
    if value is None:
        return None, None
    parts = value.split(":")
    cut = 3 if value.startswith("plugin:") else 1
    provider, model = ":".join(parts[:cut]), ":".join(parts[cut:])
    return (model, provider) if len(parts) > cut and provider and model else (value, None)


def last_component(path):
    return path.replace("\\", "/").rstrip("/").rsplit("/", 1)[-1]


def normalized(counts):
    """The token fields of 3.2 from the five counts (METRICS 4.25 *Tokens*)."""
    total, output, cached, write, reasoning = counts
    if cached + write > total:
        total = min(CAP, total + cached + write)
    read = min(cached, total)
    return dict(input=total, cachedInput=read, cacheWriteInput=min(write, total - read), cacheWrite1hInput=0,
                output=output, reasoning=min(reasoning, output))


class Row:
    """A row by column name; the five counts are token values in `counts`."""

    def __init__(self, table, values):
        self.rowid = values[0]
        names = COLUMNS[table].split(", ")
        fields = dict(zip(names, values[1:]))
        self.counts = tuple(token(fields.pop(name)) for name in COUNTS.split(", "))
        self.__dict__.update(fields)


def select(table):
    return "SELECT r.rowid, %s FROM %s r " % (", ".join("r." + c for c in COLUMNS[table].split(", ")), table)


# --- One read ------------------------------------------------------------------------------------------------------


class Snapshot:
    """One read transaction: the rows and what the calls need to know about them."""

    def __init__(self, db):
        self.db = db
        self.present = {t for t, names in COLUMNS.items() if set(names.split(", ")) <= columns(db, t)}
        self.types = dict(db.execute("SELECT id, type FROM providers")) if "providers" in self.present else {}

    @property
    def supported(self):
        return all(t in self.present for t in REQUIRED)

    def rows(self, table, where, values=()):
        if table not in self.present:
            return []
        return [Row(table, v) for v in self.db.execute(select(table) + where + " ORDER BY r.rowid", values)
                if isinstance(v[1], str)]

    def ops(self, ids):
        ids = sorted(set(i for i in ids if isinstance(i, str)))
        return self.rows(OPS, "WHERE r.id IN (%s)" % ",".join("?" * len(ids)), ids) if ids else []

    def last(self, table):
        if table not in self.present:
            return 0, None
        return self.db.execute("SELECT rowid, id FROM %s ORDER BY rowid DESC LIMIT 1" % table).fetchone() or (0, None)

    def holds(self, table, rowid, row_id):
        if rowid == 0:
            return True
        return table in self.present and \
            self.db.execute("SELECT id FROM %s WHERE rowid = ?" % table, (rowid,)).fetchone() == (row_id,)

    def foreign(self, provider):
        """Another agent's requests (METRICS 4.25 *Other agents' requests are left out*)."""
        return isinstance(provider, str) and (provider == ACP or provider.endswith("-" + ACP)) \
            or self.types.get(provider) == ACP

    def provider_type(self, provider, otherwise=None):
        return text_value(self.types.get(provider)) or text_value(otherwise)

    def thread(self, thread):
        """(project, working directory, side chat parent) of a thread."""
        path = parent = None
        if thread is not None and "chat_threads" in self.present:
            found = self.db.execute("SELECT workspace_id, CASE WHEN length(CAST(metadata AS BLOB)) <= %d THEN metadata END "
                                    "FROM chat_threads WHERE id = ?" % MAX_METADATA, (thread,)).fetchone()
            if found:
                metadata = loads(found[1]) if isinstance(found[1], str) else None
                side = (metadata or {}).get("side")
                parent = side.get("parent") if isinstance(side, dict) and not blank(side.get("parent")) else None
                path = self._workspace(found[0])
        return (last_component(path) if path else "") or "Alma", path, parent

    def _workspace(self, workspace):
        if "workspaces" not in self.present:
            return None
        session = "is_session" if "is_session" in columns(self.db, "workspaces") else "0"
        found = self.db.execute("SELECT path, is_temporary, %s FROM workspaces WHERE id = ?" % session,
                                (workspace,)).fetchone()
        return found[0] if found and not blank(found[0]) and not found[1] and not found[2] else None

    def turn_total(self, row, usage):
        """The part of a turn total that no step holds (METRICS 4.25 *Turn totals*)."""
        base = None
        if not blank(row.thread_id):
            base = self.db.execute("SELECT message_id, %s FROM agent_op_traces WHERE thread_id = ? AND surface <> "
                                   "'subagent' AND started_at <= ? ORDER BY started_at DESC, rowid DESC LIMIT 1" % COUNTS,
                                   (row.thread_id, row.timestamp)).fetchone()
        if base is None:
            return row.counts
        if usage and self.db.execute("SELECT 1 FROM usage_records WHERE message_id = ? LIMIT 1", base[:1]).fetchone():
            return row.counts
        rest = tuple(a - token(b) for a, b in zip(row.counts, base[1:]))
        if min(rest) >= 0:
            return rest
        return row.counts if usage else (0,) * 5


def step_call(step):
    """(startMs, endMs) of a step whose time is valid (METRICS 4.25 *Timing*)."""
    end = parse_ts(step.created_at)
    duration = finite_ms(step.duration_ms)
    return (saturate(end - duration) if step.step_type == "call_llm" and duration and duration > 0 else None), end


def op_model(snapshot, op):
    """(model, provider) of an op (METRICS 4.25 *Model*, *Provider*)."""
    if op.surface == "subagent":
        return text_value(op.model), snapshot.provider_type(op.provider_id, op.provider_id)
    return split_model(op.model)[0], snapshot.provider_type(op.provider_id)


def local_agent(op):
    """The part of an op's agent id after `<database path>#`."""
    return op.id if op.surface == "subagent" or blank(op.thread_id) else op.thread_id


def response(key, agent, counts, start, end, model, provider, requests=1):
    fields = normalized(counts)
    if not (fields["input"] or fields["output"]):
        return None
    return dict(key="alma:" + key, startMs=start, endMs=end, firstMs=None, **fields, model=model, provider=provider,
                final=True, fast=False, requestCount=requests, agentId=agent)


# --- The running app -----------------------------------------------------------------------------------------------


class Agent:
    """A thread or a sub-agent's run (METRICS 4.25), with the fields reference.py's performance rows read."""
    source = SOURCE
    tools = None

    def __init__(self, database, agent_id, subagent):
        self.database = database
        self.id = self.path = agent_id
        self.subagent = subagent
        self.thread = None
        self.side_parent = None
        self.parent_id = None
        self.project = self.cwd = None
        self.model = None
        self.model_time = None
        self.phase = "idle"
        self.phase_since = None
        self.phase_op = None
        self.in_flight = None
        self.last_line = None
        self.malformed = 0

    @property
    def responses(self):
        return OrderedDict((k, r) for k, r in self.database.responses.items() if r["agentId"] == self.id)

    @property
    def completions(self):
        return [("response", key) for key in self.responses]

    def event(self, phase, ms, op=None):
        self.last_line = ms if self.last_line is None else max(ms, self.last_line)
        if self.phase_since is None or ms >= self.phase_since:
            self.phase, self.phase_since, self.phase_op = phase, ms, op
            self.in_flight = ms if phase == "generating" else None

    def view(self):
        return dict(project=self.project, cwdPath=self.cwd, model=self.model, isSubagent=self.subagent,
                    parentId=self.parent_id, phase=self.phase, inFlightStartMs=self.in_flight,
                    lastLineMs=self.last_line, malformedLines=self.malformed, responses=ordered(self.responses.values()))


class Database:
    """One database read as the running app reads it (METRICS 4.25 *Reading*)."""

    def __init__(self, path, owners, claims, label=lambda p: p):
        self.path = path
        self.label = label(path)
        self.owners = owners                # response key -> database label, across databases (3.4)
        self.claims = claims                # thread or run id -> database label (2.1 *Databases*)
        self.agents = OrderedDict()         # thread or run id -> Agent
        self.responses = OrderedDict()      # response key -> response, of tracked agents or not
        self.completed = []                 # the keys in the order of their first emission
        self.ops = set()                    # op ids read so far
        self.seen = None                    # table -> (highest rowid, its id)
        self.supported = True

    def read(self, since_ms):
        """Reads the database at startup, or what changed since the last read; `since_ms` is the startup window."""
        try:
            db = open_database(self.path)
        except (OSError, sqlite3.Error):
            return
        try:
            db.execute("BEGIN")
            snapshot = Snapshot(db)
            self.supported = snapshot.supported
            if self.supported:
                self._read(snapshot, since_ms)
        except sqlite3.Error:
            pass
        finally:
            db.close()

    def _read(self, snapshot, since_ms):
        again = self.seen is not None and all(snapshot.holds(t, *self.seen[t]) for t in ROW_TABLES)
        if again:
            new = {t: ("WHERE r.rowid > ?", (self.seen[t][0],)) for t in ROW_TABLES}
        else:
            date = utc_date(since_ms)
            new = {t: ("WHERE r.%s >= ?" % c, (date,)) for t, c in
                   ((OPS, "started_at"), (STEPS, "created_at"), (AUX, "timestamp"), (USAGE, "timestamp"))}

        def within(time):
            ms = parse_ts(time)
            return again or ms is None or ms >= since_ms
        steps = [s for s in snapshot.rows(STEPS, *new[STEPS]) if within(s.created_at)]
        ops = [o for o in snapshot.rows(OPS, *new[OPS]) if within(o.started_at)]
        aux = [a for a in snapshot.rows(AUX, *new[AUX]) if within(a.timestamp)]
        where, values = new[USAGE]
        usage = [u for u in snapshot.rows(USAGE, where + " AND " + UNTRACED, values) if within(u.timestamp)]
        have = {o.id for o in ops}
        busy = {a.phase_op for a in self.agents.values() if a.phase != "idle"} if again else set()
        ops += snapshot.ops(({s.op_id for s in steps} | busy) - have)
        self._apply(snapshot, ops, steps, aux, usage)
        self.seen = {t: snapshot.last(t) for t in ROW_TABLES}

    def _owns(self, local):
        return self.claims.setdefault(local, self.label) == self.label

    def _agent(self, snapshot, op):
        local = local_agent(op)
        agent = self.agents.get(local)
        if agent is None:
            agent = self.agents[local] = Agent(self, "%s#%s" % (self.label, local), op.surface == "subagent")
        agent.thread = None if blank(op.thread_id) else op.thread_id
        agent.project, agent.cwd, agent.side_parent = snapshot.thread(agent.thread)
        return agent

    def _apply(self, snapshot, ops, steps, aux, usage):
        events = []
        by_id = {}
        for op in ops:
            if snapshot.foreign(op.provider_id) or not self._owns(local_agent(op)):
                continue
            by_id[op.id] = op
            agent = self._agent(snapshot, op)
            started = parse_ts(op.started_at)
            if op.id not in self.ops:
                self.ops.add(op.id)
                if started is None:
                    agent.malformed += 1
                else:
                    events.append(((started, 0, op.rowid), agent, "generating", op.id))
            model, _ = op_model(snapshot, op)
            if model is not None and started is not None and (agent.model_time or (started, 0)) <= (started, op.rowid):
                agent.model, agent.model_time = model, (started, op.rowid)
            ended = parse_ts(op.ended_at) if parse_ts(op.ended_at) is not None else parse_ts(op.updated_at)
            if op.status != "running" and ended is not None:
                events.append(((ended, 3, op.rowid), agent, "idle", op.id))
        for step in steps:
            op = by_id.get(step.op_id)
            if op is None:
                continue
            agent = self.agents[local_agent(op)]
            start, end = step_call(step) if parse_ts(step.created_at) is not None else (None, None)
            if end is None:
                agent.malformed += 1
                continue
            events.append(((end, 1, step.rowid), agent, "generating" if step.step_type == "call_tool" else "idle", op.id))
            self._respond(step.id, local_agent(op), step.counts, start, end, *op_model(snapshot, op))
        for row in aux:
            if row.purpose == "subagent":
                continue
            self._record(snapshot, row, snapshot.turn_total(row, False) if row.purpose == "turn" else row.counts)
        for row in usage:
            if self._record(snapshot, row, snapshot.turn_total(row, True)) and row.thread_id in self.agents:
                written = parse_ts(row.created_at)
                if written is not None:
                    events.append(((written, 2, row.rowid), self.agents[row.thread_id], "idle", None))
        for (ms, _, _), agent, phase, op_id in sorted(events, key=lambda e: e[0]):
            agent.event(phase, ms, op_id)

    def _record(self, snapshot, row, counts):
        """An aux or usage row's call; False when the row is not this database's or another agent's."""
        model, provider = split_model(row.model)
        local = BACKGROUND if blank(row.thread_id) else row.thread_id
        if snapshot.foreign(provider) or local != BACKGROUND and not self._owns(local):
            return False
        if parse_ts(row.timestamp) is not None:
            self._respond(row.id, local, counts, None, parse_ts(row.timestamp), model, snapshot.provider_type(provider))
        return True

    def _respond(self, row_id, local, counts, start, end, model, provider):
        record = response(row_id, "%s#%s" % (self.label, local), counts, start, end, model, provider)
        if record is None or self.owners.setdefault(record["key"], self.label) != self.label:
            return
        if record["key"] not in self.responses:
            self.completed.append(record["key"])
        self.responses[record["key"]] = record

    def others(self):
        """The responses whose agent is not tracked."""
        tracked = {a.id for a in self.agents.values()}
        return [r for r in self.responses.values() if r["agentId"] not in tracked]

    def link_parents(self):
        for local, agent in self.agents.items():
            named = agent.thread if agent.subagent else agent.side_parent
            parent = self.agents.get(named) if named != local else None
            agent.parent_id = parent.id if parent else None


def collect(locations, since_ms, label=lambda p: p, env=None, home=None):
    """The startup read of a location list: its databases, in list order."""
    owners, claims, databases = {}, {}, []
    for path in roots_of(locations, env, home):
        database = Database(path, owners, claims, label)
        database.read(since_ms)
        database.link_parents()
        databases.append(database)
    return databases


# --- History ---------------------------------------------------------------------------------------------------------


def read_dates(path, label=lambda p: p):
    """{UTC date: {identity, responses}} of one database (METRICS 4.25 *History*), empty when it is unsupported."""
    db = open_database(path)
    try:
        db.execute("BEGIN")
        snapshot = Snapshot(db)
        if not snapshot.supported:
            return OrderedDict()
        name = label(path)
        dates = {}

        def entry(time):
            found = DATE.fullmatch(time[:10]) if parse_ts(time) is not None else None
            return dates.setdefault(time[:10], dict(ops=0, stepCount=0, steps=0, aux=0, usage=0, responses=[])) \
                if found else None

        def add(day, record):
            if record is not None:
                day["responses"].append(record)
        for op in snapshot.rows(OPS, ""):
            day = entry(op.started_at)
            if day is None:
                continue
            steps = snapshot.rows(STEPS, "WHERE r.op_id = ?", (op.id,))
            count = token(op.step_count)
            day["ops"] += 1
            day["stepCount"] += count
            day["steps"] += len(steps)
            if snapshot.foreign(op.provider_id):
                continue
            agent, model = "%s#%s" % (name, local_agent(op)), op_model(snapshot, op)
            for step in steps:
                if parse_ts(step.created_at) is not None:
                    add(day, response(step.id, agent, step.counts, *step_call(step), *model))
            ended = parse_ts(op.ended_at) if parse_ts(op.ended_at) is not None else parse_ts(op.updated_at)
            if count > len(steps) and ended is not None:
                rest = tuple(max(0, c - sum(s.counts[i] for s in steps)) for i, c in enumerate(op.counts))
                add(day, response(op.id, agent, rest, None, ended, *model,
                                  requests=min(count - len(steps), MAX_REQUESTS)))
        for kind, rows in (("aux", snapshot.rows(AUX, "")), ("usage", snapshot.rows(USAGE, "WHERE " + UNTRACED))):
            for row in rows:
                day = entry(row.timestamp)
                if day is None:
                    continue
                day[kind] += 1
                model, provider = split_model(row.model)
                purpose = "turn" if kind == "usage" else row.purpose
                if purpose == "subagent" or snapshot.foreign(provider):
                    continue
                counts = snapshot.turn_total(row, kind == "usage") if purpose == "turn" else row.counts
                add(day, response(row.id, "%s#%s" % (name, BACKGROUND if blank(row.thread_id) else row.thread_id), counts,
                                  None, parse_ts(row.timestamp), model, snapshot.provider_type(provider)))
        return OrderedDict(sorted(dates.items()))
    finally:
        db.close()


def row_count(day):
    return day["steps"] + day["aux"] + day["usage"]


def merge_dates(stored, found):
    """The dates after an analysis: a stored date that now has fewer rows, or none, keeps what it had."""
    merged = dict(stored)
    for date, day in found.items():
        if date not in stored or row_count(day) >= row_count(stored[date]):
            merged[date] = day
    return OrderedDict(sorted(merged.items()))


def records(locations):
    """(source, agent id or None, response) of every response of the history, for reference.py. A call without a thread
    has no agent."""
    owned, out = set(), []
    for path in roots_of(locations):
        for day in read_dates(path).values():
            for r in day["responses"]:
                if r["key"] not in owned:
                    owned.add(r["key"])
                    out.append((SOURCE, None if r["agentId"].endswith("#" + BACKGROUND) else r["agentId"], dict(r)))
    return out


def utc_date(ms):
    """`YYYY-MM-DD` of a Unix time in UTC."""
    return datetime.fromtimestamp(ms / 1000, tz=timezone.utc).strftime("%Y-%m-%d")


# --- Fixtures ------------------------------------------------------------------------------------------------------


def ordered(responses):
    return sorted(responses, key=lambda r: (r["endMs"], r["key"]))


def result(databases):
    """The view of a read that `scenarios` and `live` expect."""
    agents = OrderedDict((a.id, a.view()) for d in databases for a in d.agents.values())
    return dict(agents=agents, others=ordered(r for d in databases for r in d.others()))


def compare(failures, name, got, want):
    if set(got["agents"]) != set(want["agents"]):
        failures.append("alma %s agents: expected %r got %r" % (name, sorted(want["agents"]), sorted(got["agents"])))
    for aid, fields in want["agents"].items():
        for field, value in fields.items():
            found = got["agents"].get(aid, {}).get(field)
            if found != value:
                failures.append("alma %s %s %s: expected %r got %r" % (name, aid, field, value, found))
    if got["others"] != want["others"]:
        failures.append("alma %s others: expected %r got %r" % (name, want["others"], got["others"]))


def compare_dates(failures, name, dates, want):
    got = {date: dict(day, responses=ordered(day["responses"])) for date, day in dates.items()}
    for date in sorted(set(got) | set(want)):
        if got.get(date) != want.get(date):
            failures.append("alma history %s %s: expected %r got %r" % (name, date, want.get(date), got.get(date)))


def check_fixtures(root):
    import shutil
    import tempfile
    root = Path(root)
    expected = json.loads((root / "alma-expected.json").read_text(encoding="utf-8"))
    failures = []
    for case in expected["automatic"]:
        got = automatic_folders(case["platform"], case["env"], case["home"])
        if got != case["folders"]:
            failures.append("alma automatic %r: got %r" % (case, got))
    for raw, want in expected["models"].items():
        if list(split_model(raw)) != want:
            failures.append("alma model %s: expected %r got %r" % (raw, want, split_model(raw)))
    with tempfile.TemporaryDirectory() as tmp:
        copy = Path(tmp).resolve() / "fixtures"
        shutil.copytree(root / "alma", copy / "alma")
        label = lambda p: os.path.relpath(p, copy).replace(os.sep, "/")  # noqa: E731
        for name, scenario in expected["scenarios"].items():
            locations = [str(copy / location) for location in scenario["locations"]]
            databases = collect(locations, scenario["sinceMs"], label=label)
            if [d.label for d in databases] != scenario["databases"]:
                failures.append("alma %s databases: got %r" % (name, [d.label for d in databases]))
            if [d.label for d in databases if not d.supported] != scenario["unsupported"]:
                failures.append("alma %s: expected the unsupported databases %r" % (name, scenario["unsupported"]))
            compare(failures, name, result(databases), scenario)

        live, states = expected["live"], copy / "alma" / "live-states"
        database = None
        for index, state in enumerate(live["states"]):
            shutil.copyfile(states / state, copy / live["database"])
            if database is None:
                database = Database(str(copy / live["database"]), {}, {}, label)
            database.read(live["sinceMs"])
            database.link_parents()
            compare(failures, "live step %d" % index, result([database]), live["steps"][index])
            if database.completed != list(database.responses):
                failures.append("alma live step %d: expected one completion per response" % index)

        history = expected["history"]
        stored = OrderedDict()
        for index, state in enumerate(history["states"]):
            shutil.copyfile(copy / "alma" / "history-states" / state, copy / history["database"])
            stored = merge_dates(stored, read_dates(str(copy / history["database"]), label))
            compare_dates(failures, "step %d" % index, stored, history["steps"][index])
        compare_dates(failures, "fresh", read_dates(str(copy / history["database"]), label), history["fresh"])
        created = sorted(str(p.relative_to(copy)) for p in copy.rglob("*")
                         if p.name.endswith(("-wal", "-shm", "-journal")))
        if created:
            failures.append("alma: reading created %r" % created)
    return failures


if __name__ == "__main__":
    problems = check_fixtures(Path(__file__).resolve().parent.parent / "fixtures")
    print("\n".join(problems) if problems else "alma reference matches alma-expected.json")
    sys.exit(1 if problems else 0)
