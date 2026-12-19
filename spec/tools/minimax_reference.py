#!/usr/bin/env python3
"""Reference reader for MiniMax Code (METRICS 4.24): the runtime database `v2/sqlite/runtime-state.sqlite`.

`Database.read` is one read of 4.24 *Reading*: the first one is the startup read (`since_ms`, else every session, the
history rule), later ones read what changed, as the running app does. `collect` reads a list of locations once.
Speed, history days and pricing are left to reference.py.

  python3 spec/tools/minimax_reference.py          checks spec/fixtures/minimax-expected.json
"""
import hashlib
import json
import math
import os
import re
import sqlite3
import stat as stat_module
import sys
from collections import OrderedDict
from pathlib import Path

SOURCE = "minimaxCode"
CAP = 10 ** 12
MAX_ROW = 32 * 1024 * 1024
MAX_ADVISOR_RESULT = 1024 * 1024
INT64 = (-(2 ** 63), 2 ** 63 - 1)
DB_NAME = "runtime-state.sqlite"
PROFILE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")
SURROGATE = re.compile(r"[\ud800-\udfff]")
ENDED = ("completed", "failed", "aborted")
SESSION_COLUMNS = {"session_id", "parent_session_id", "workspace_dir", "extra_data_json", "updated_at_ms"}
MESSAGE_COLUMNS = {"id", "session_id", "msg_id", "role", "turn_id", "created_at_ms", "data_json"}
TOKEN_COLUMNS = {"id", "session_id", "turn_id", "model", "ts", "input_tokens", "output_tokens", "cache_read_tokens",
                 "cache_write_tokens"}
INGRESS_COLUMNS = {"turn_id", "session_id", "status", "completed_at_ms"}


def token(value):
    """A token value of METRICS 3.2."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return 0
    if isinstance(value, float) and math.isnan(value):
        return 0
    if isinstance(value, float) and math.isinf(value):
        return CAP if value > 0 else 0
    return max(0, min(CAP, int(value)))


def finite_ms(value):
    """A finite number truncated and saturated to Int64 (METRICS 3.6), else None."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    if isinstance(value, float) and not math.isfinite(value):
        return None
    return max(INT64[0], min(INT64[1], int(value)))


def sat(value):
    return max(INT64[0], min(INT64[1], value))


def loads(text, max_bytes=None):
    def refuse(name):
        raise ValueError(name)

    def integer(literal):
        # Beyond Int64 only the sign and finiteness matter. Avoid converting unbounded literals to big integers.
        return int(literal) if len(literal) <= 20 else float(literal)

    if not isinstance(text, str):
        return None
    try:
        if max_bytes is not None and (len(text) > max_bytes or len(text.encode("utf-8")) > max_bytes):
            return None
        value = json.loads(text, parse_constant=refuse, parse_int=integer)
    except (ValueError, RecursionError, UnicodeError):
        return None
    return value if isinstance(value, dict) else None


def valid_string(raw):
    """A JSON string that can be emitted as UTF-8, without lone surrogate escapes."""
    return isinstance(raw, str) and not SURROGATE.search(raw)


def text_value(raw):
    return (raw.strip() or None) if valid_string(raw) else None


def is_regular(path):
    try:
        return stat_module.S_ISREG(os.lstat(path).st_mode)
    except OSError:
        return False


def resolved(path):
    return os.path.realpath(path) if os.path.exists(path) else os.path.normpath(path)


def sha16(text):
    return hashlib.sha256(text.encode("utf-8", "surrogatepass")).hexdigest()[:16]


# --- Roots ------------------------------------------------------------------------------------------------------


def automatic_folders(env=None, home=None):
    """The data folders of the automatic entry (METRICS 4.24): the runtime's folder, then every profile folder."""
    env = os.environ if env is None else env
    home = home or os.path.expanduser("~")
    first = text_value(env.get("MINIMAX_DATA_DIR")) or text_value(env.get("MAVIS_DATA_DIR"))
    folders = [first or os.path.join(home, ".minimax")]
    try:
        names = sorted(os.listdir(home))
    except OSError:
        names = []
    for name in names:
        profile = name[len(".minimax-"):] if name.startswith(".minimax-") else None
        if profile and PROFILE.match(profile) and ".." not in profile and not profile.endswith("."):
            folders.append(os.path.join(home, name))
    return folders


def database_of(folder):
    return os.path.join(folder, "v2", "sqlite", DB_NAME)


def resolve_location(folder):
    """The database a user location names (None when it names none)."""
    return next((p for p in (database_of(folder), os.path.join(folder, "sqlite", DB_NAME), os.path.join(folder, DB_NAME))
                 if is_regular(p)), None)


def roots_of(locations, env=None, home=None):
    """The databases of a location list (`"@auto"` = the automatic entry), each once, in list order."""
    databases = []
    for location in locations:
        paths = [database_of(f) for f in automatic_folders(env, home)] if location == "@auto" \
            else [resolve_location(location)]
        for path in paths:
            if path and is_regular(path) and resolved(path) not in map(resolved, databases):
                databases.append(path)
    return databases


# --- Rows ----------------------------------------------------------------------------------------------------------


def open_database(path):
    with open(path, "rb") as handle:
        header = handle.read(20)
    wal = len(header) >= 20 and header[18] == 2 and header[19] == 2
    mode = "immutable=1" if wal and not os.path.exists(path + "-wal") else "mode=ro"
    return sqlite3.connect("file:%s?%s" % (path, mode), uri=True)


def columns(db, table):
    return {row[1] for row in db.execute("SELECT * FROM pragma_table_info(?)", (table,))}


MESSAGE_SELECT = ("SELECT id, session_id, msg_id, role, turn_id, created_at_ms, CASE WHEN length(CAST(data_json AS BLOB)) "
                  "<= %d THEN data_json END, typeof(data_json) FROM local_runtime_message_rows " % MAX_ROW)
TOKEN_SELECT = ("SELECT id, session_id, turn_id, model, ts, input_tokens, output_tokens, cache_read_tokens, "
                "cache_write_tokens FROM local_runtime_token_usage ")
INGRESS_SELECT = "SELECT turn_id, session_id, status, completed_at_ms FROM local_runtime_turn_ingress "


def split_model(raw):
    """(model, provider) of a model key `<provider>/<model>` (METRICS 4.24 *Model*)."""
    value = text_value(raw)
    if value is None:
        return None, None
    slash = value.find("/")
    if 0 < slash < len(value) - 1:
        return value[slash + 1:], value[:slash]
    return value, None


class Step:
    """A finished step's fields (a step row of 4.24)."""

    def __init__(self, obj):
        usage = obj["usage"]
        self.counts = (token(usage.get("input_tokens")), token(usage.get("output_tokens")),
                       token(usage.get("cache_read")), token(usage.get("cache_write")))
        raw_input, self.output, self.read, self.write = self.counts
        self.input = min(CAP, raw_input + self.read + self.write)
        tools = obj.get("tool_calls")
        self.tool_calls = tools if isinstance(tools, list) else []
        self.has_tools = isinstance(tools, list) and len(tools) > 0
        r = finite_ms(usage.get("request_duration_ms"))
        self.r = r if r is not None and r > 0 else None
        d = finite_ms(usage.get("decode_duration_ms"))
        self.d = d if d is not None and d >= 0 else None


def classify(role, obj):
    """'user', 'step', 'pending', 'review' or None (other rows) for a message row whose `data_json` parsed."""
    no_kind = not isinstance(obj.get("kind"), str)
    if role == "user" and no_kind:
        return "user"
    if role == "assistant" and no_kind:
        return "step" if isinstance(obj.get("usage"), dict) else "pending"
    if role == "assistant" and obj.get("kind") == "advisor_review":
        return "review"
    return None


class Actions:
    def __init__(self):
        self.actions = []
        self.ids = set()


class Agent:
    """One session (METRICS 4.24), with the fields reference.py's performance rows read."""
    source = SOURCE

    def __init__(self, agent_id, session_id, project, cwd, parent, session_model):
        self.id = self.path = agent_id
        self.session_id = session_id
        self.project = project
        self.cwd = cwd
        self.parent_session = parent
        self.parent_id = None
        self.session_model = session_model
        self.model = None
        self.phase = "idle"
        self.phase_since = None
        self.in_flight = None
        self.last_line = None
        self.malformed = 0
        self.responses = OrderedDict()
        self.tools = Actions()
        self.completions = []

    def note(self, ms):
        if ms is not None and (self.last_line is None or ms > self.last_line):
            self.last_line = ms

    def set_phase(self, phase, ms):
        if self.phase_since is not None and ms < self.phase_since:
            return False
        self.phase, self.phase_since = phase, ms
        self.in_flight = ms if phase == "generating" else None
        return True

    def respond(self, key, start, end, first, inp, read, write, out, model, provider, sets_model=True):
        if key not in self.responses:
            self.completions.append(("response", key))
        self.responses[key] = dict(key=key, startMs=start, endMs=end, firstMs=first, input=inp, cachedInput=read,
                                   cacheWriteInput=write, cacheWrite1hInput=0, output=out, reasoning=0, model=model,
                                   provider=provider, final=True, fast=False, agentId=self.id)
        if sets_model and model is not None:
            self.model = model

    def view(self):
        model = self.model if self.model is not None else split_model(self.session_model)[0]
        return dict(project=self.project, cwdPath=self.cwd, model=model, isSubagent=self.parent_session is not None,
                    parentId=self.parent_id, phase=self.phase, inFlightStartMs=self.in_flight,
                    lastLineMs=self.last_line, malformedLines=self.malformed,
                    responses=list(self.responses.values()), actions=list(self.tools.actions))


class Database:
    """One runtime database read as the running app reads it (METRICS 4.24 *Reading*)."""

    def __init__(self, path, owners, claimed, label=lambda p: p):
        self.path = path
        self.label = label(path)
        self.owners = owners                # response key -> database label, across databases (3.4)
        self.claimed = claimed              # session ids earlier databases of the list read
        self.agents = OrderedDict()         # session id -> Agent
        self.sessions = {}                  # session id -> (parent, cwd, session model)
        self.msg_owner = {}                 # msg_id -> session of its lowest row id
        self.tokens = OrderedDict()         # token row id -> dict
        self.paired = set()                 # token row ids a step matched
        self.applied = set()                # (session, turn, counts) of step rows applied
        self.pending = {}                   # message row id -> (session id, turn id)
        self.max_message = 0
        self.max_token = 0
        self.started = False
        self.supported = True

    # .. reading ....................................................................................................

    def read(self, since_ms=None):
        try:
            db = open_database(self.path)
            db.execute("BEGIN")
            if not (SESSION_COLUMNS <= columns(db, "local_runtime_sessions")
                    and MESSAGE_COLUMNS <= columns(db, "local_runtime_message_rows")
                    and TOKEN_COLUMNS <= columns(db, "local_runtime_token_usage")):
                self.supported = False
                db.rollback()
                db.close()
                return
            ingress = INGRESS_COLUMNS <= columns(db, "local_runtime_turn_ingress")
            rows = self._fetch(db, since_ms, ingress)
            db.rollback()
            db.close()
        except sqlite3.Error:
            return
        self._apply(*rows)

    def _fetch(self, db, since_ms, ingress):
        for sid, parent, cwd, extra, updated in db.execute(
                "SELECT session_id, parent_session_id, workspace_dir, extra_data_json, updated_at_ms "
                "FROM local_runtime_sessions"):
            if isinstance(sid, str) and sid not in self.claimed and sid not in self.sessions:
                extra_obj = loads(extra)
                model = extra_obj.get("effectiveModel") if extra_obj else None
                self.sessions[sid] = dict(parent=text_value(parent),
                                          cwd=cwd if isinstance(cwd, str) and cwd else None,
                                          model=model if isinstance(model, str) else None,
                                          updated=finite_ms(updated))
        if not self.started:
            self.started = True
            for row_id, msg_id, sid in db.execute(
                    "SELECT id, msg_id, session_id FROM local_runtime_message_rows ORDER BY id"):
                self.msg_owner.setdefault(msg_id, sid)
            chosen = [s for s, v in self.sessions.items()
                      if since_ms is None or (v["updated"] is not None and v["updated"] >= since_ms)]
            marks = ",".join("?" * len(chosen))
            messages = list(db.execute(MESSAGE_SELECT + "WHERE session_id IN (%s) ORDER BY id" % marks, chosen))
            tokens = list(db.execute(TOKEN_SELECT + "WHERE session_id IN (%s) ORDER BY id" % marks, chosen))
            turns = list(db.execute(INGRESS_SELECT + "WHERE session_id IN (%s)" % marks, chosen)) if ingress else []
            self.max_message = db.execute("SELECT coalesce(max(id), 0) FROM local_runtime_message_rows").fetchone()[0]
            self.max_token = db.execute("SELECT coalesce(max(id), 0) FROM local_runtime_token_usage").fetchone()[0]
            return messages, [], tokens, turns, {}
        messages = list(db.execute(MESSAGE_SELECT + "WHERE id > ? ORDER BY id", (self.max_message,)))
        for row in messages:
            self.msg_owner.setdefault(row[2], row[1])
        ids = sorted(self.pending)
        again = list(db.execute(MESSAGE_SELECT + "WHERE id IN (%s) ORDER BY id" % ",".join("?" * len(ids)), ids))
        tokens = list(db.execute(TOKEN_SELECT + "WHERE id > ? ORDER BY id", (self.max_token,)))
        busy = [sid for sid, agent in self.agents.items() if agent.phase != "idle"]
        busy += [row[1] for row in messages + tokens if row[1] not in self.agents]
        busy = list(OrderedDict.fromkeys(busy))
        turns = list(db.execute(INGRESS_SELECT + "WHERE session_id IN (%s)" % ",".join("?" * len(busy)), busy)) \
            if ingress and busy else []
        status = {}
        if ingress and self.pending:
            wanted = sorted({turn for _, turn in self.pending.values() if turn is not None})
            status = dict(db.execute("SELECT turn_id, status FROM local_runtime_turn_ingress WHERE turn_id IN (%s)"
                                     % ",".join("?" * len(wanted)), wanted))
        if messages:
            self.max_message = max(self.max_message, messages[-1][0])
        if tokens:
            self.max_token = max(self.max_token, tokens[-1][0])
        return messages, again, tokens, turns, status

    # .. applying ...................................................................................................

    def agent(self, sid):
        agent = self.agents.get(sid)
        if agent is None:
            info = self.sessions[sid]
            cwd = info["cwd"]
            project = cwd.replace("\\", "/").rstrip("/").rsplit("/", 1)[-1] if cwd else None
            agent = self.agents[sid] = Agent(self.label + "#" + sid, sid, project or sid, cwd, info["parent"],
                                             info["model"])
        return agent

    def _apply(self, messages, again, tokens, turns, status):
        events = []
        present = {row[0] for row in again}
        for row_id in list(self.pending):
            if row_id not in present:
                del self.pending[row_id]
        # Decode one message at a time after sorting, so the queue never retains parsed content or tool results.
        for batch, first in ((messages, True), (again, False)):
            for row in batch:
                if row[1] not in self.sessions:
                    continue
                agent = self.agent(row[1])
                ms = finite_ms(row[5])
                if ms is not None:
                    events.append(((ms, 0, row[0]), "row", (agent, row, ms, first)))
                elif first:
                    agent.malformed += 1
        for row in tokens:
            if row[1] not in self.sessions:
                continue
            ts = finite_ms(row[4])
            if ts is None:
                continue
            record = dict(id=row[0], session=row[1], turn=row[2], model=row[3], ts=ts,
                          counts=(token(row[5]), token(row[6]), token(row[7]), token(row[8])))
            self.tokens[row[0]] = record
            self.agent(row[1])
            events.append(((ts, 1, row[0]), "token", record))
        for turn_id, sid, state, completed in turns:
            done = finite_ms(completed)
            if sid in self.agents and state in ENDED and done is not None and isinstance(turn_id, str):
                events.append(((done, 2, turn_id), "ingress", (sid, done)))
        events.sort(key=lambda e: e[0])
        for _, kind, item in events:
            if kind == "token":
                self._token(item)
            elif kind == "ingress":
                agent = self.agents[item[0]]
                if agent.set_phase("idle", item[1]):
                    agent.note(item[1])
            else:
                self._message(*item, status)

    def _message(self, agent, row, ms, first, status):
        row_id, sid, msg_id, role, turn, _, text, kind = row
        obj = loads(text) if kind == "text" else None
        if obj is None:
            if first:
                agent.malformed += 1
                agent.note(ms)
            return
        agent.note(ms)
        if not isinstance(msg_id, str) or self.msg_owner.get(msg_id, sid) != sid:
            self.pending.pop(row_id, None)
            return
        what = classify(role, obj)
        if what == "pending":
            if first or status.get(turn) in (None, "accepted"):
                self.pending[row_id] = (sid, turn)
            else:
                self.pending.pop(row_id, None)
            return
        self.pending.pop(row_id, None)
        if what is not None:
            self._row(agent, what, msg_id, turn, ms, obj)

    def _token(self, record):
        agent = self.agents[record["session"]]
        if record["turn"] is not None and (record["session"], record["turn"], record["counts"]) in self.applied:
            return
        if agent.set_phase("tools", record["ts"]):
            agent.note(record["ts"])

    def _match(self, sid, turn, counts):
        if turn is None:
            return None
        for row_id, record in self.tokens.items():
            if row_id not in self.paired and record["session"] == sid and record["turn"] == turn \
                    and record["counts"] == counts:
                self.paired.add(row_id)
                return record
        return None

    def _turn_model(self, sid, turn):
        if turn is None:
            return None
        return next((r["model"] for r in self.tokens.values() if r["session"] == sid and r["turn"] == turn), None)

    def _row(self, agent, what, msg_id, turn, ms, obj):
        sid = agent.session_id
        if what == "user":
            agent.set_phase("generating", ms)
            return
        key = "minimaxCode:%s" % msg_id
        if what == "review":
            self._advisors(agent, key, ms, obj.get("tool_calls"), "advisor_review")
            return
        if self.owners.get(key, self.label) != self.label:
            return
        step = Step(obj)
        self.applied.add((sid, turn, step.counts))
        match = self._match(sid, turn, step.counts)
        if step.input or step.output:
            self.owners.setdefault(key, self.label)
            self._call(agent, key, step, match, turn, ms)
        self._advisors(agent, key, ms, step.tool_calls, "advisor")
        agent.set_phase("generating" if step.has_tools else "idle", ms)

    def _advisors(self, agent, prefix, ms, tools, name):
        """Settled consultations have their own usage and interval, independent of the step and its actions."""
        if not isinstance(tools, list):
            return
        for element in tools:
            if not isinstance(element, dict) or element.get("tool_name") != name:
                continue
            call_id = element.get("tool_call_id")
            if not valid_string(call_id):
                continue
            result = loads(element.get("tool_call_result_data"), MAX_ADVISOR_RESULT)
            details = result.get("details") if result else None
            if not isinstance(details, dict):
                continue
            inp, out = token(details.get("inputTokens")), token(details.get("outputTokens"))
            if not (inp or out):
                continue
            key = prefix + "#" + call_id
            if self.owners.setdefault(key, self.label) != self.label:
                continue
            read = min(token(details.get("cacheReadTokens")), inp)
            write = min(token(details.get("cacheWriteTokens")), inp - read)
            model = text_value(details.get("modelId"))
            provider = text_value(details.get("providerId")) if model is not None else None
            duration = finite_ms(details.get("durationMs"))
            start = sat(ms - duration) if duration is not None and duration > 0 else None
            agent.respond(key, start, ms, None, inp, read, write, out, model, provider, sets_model=False)

    def _call(self, agent, key, step, match, turn, ms):
        ts = match["ts"] if match else None
        if not step.has_tools:
            end = ms
            start = sat(ms - step.r) if step.r else (ts if ts is not None and ts <= ms else None)
        elif match and step.r:
            start, end = ts, sat(ts + step.r)
        elif step.r:
            start, end = sat(ms - step.r), ms
        else:
            start, end = None, ms
        first = end - step.d if start is not None and step.d is not None and step.d <= end - start else None
        raw = match["model"] if match else None
        if text_value(raw) is None:
            raw = self._turn_model(agent.session_id, turn)
        if text_value(raw) is None:
            raw = agent.session_model
        model, provider = split_model(raw)
        agent.respond(key, start, end, first, step.input, step.read, step.write, step.output, model, provider)
        for element in step.tool_calls:
            if not isinstance(element, dict):
                continue
            call_id, tool = element.get("tool_call_id"), element.get("tool_name")
            if not valid_string(call_id) or not valid_string(tool) or call_id in agent.tools.ids \
                    or "parent_tool_call_id" in element and element["parent_tool_call_id"] is not None:
                continue
            args = element.get("tool_call_args")
            state = element.get("tool_call_status")
            done = state in (2, 3) and not isinstance(state, bool)
            action = {"tool": tool, "digest": sha16(args if isinstance(args, str) else ""), "callMs": end,
                      "resultMs": ms if done else None, "failed": (state == 3) if done else None, "model": model}
            agent.tools.ids.add(call_id)
            agent.tools.actions.append(action)
            if done:
                agent.completions.append(("action", action))

    def link_parents(self):
        for agent in self.agents.values():
            parent = self.agents.get(agent.parent_session) if agent.parent_session else None
            agent.parent_id = parent.id if parent is not None and parent is not agent else None


# --- The source ----------------------------------------------------------------------------------------------------


def collect(locations, since_ms=None, label=lambda p: p, env=None, home=None):
    """Every agent of a location list (METRICS 4.24), by agent id; a session an earlier database has is skipped."""
    owners, claimed, agents = {}, set(), OrderedDict()
    for path in roots_of(locations, env, home):
        database = Database(path, owners, claimed, label)
        database.read(since_ms)
        if not database.supported:
            continue
        database.link_parents()
        claimed.update(database.sessions)
        agents.update((agent.id, agent) for agent in database.agents.values())
    return agents


def records(locations, since_ms=None):
    """(source, agent id, response) of every MiniMax Code response, for reference.py's history."""
    return [(SOURCE, agent.id, dict(r)) for agent in collect(locations, since_ms).values()
            for r in agent.responses.values()]


# --- Fixtures ------------------------------------------------------------------------------------------------------


def views(agents):
    return {aid: agent.view() for aid, agent in agents.items()}


def compare(failures, name, got, want):
    if set(got) != set(want):
        failures.append("minimax %s agents: expected %r got %r" % (name, sorted(want), sorted(got)))
    for aid, fields in want.items():
        for field, value in fields.items():
            if got.get(aid, {}).get(field) != value:
                failures.append("minimax %s %s %s: expected %r got %r" % (name, aid, field, value,
                                                                           got.get(aid, {}).get(field)))


def check_fixtures(root):
    import shutil
    import tempfile
    root = Path(root)
    expected = json.loads((root / "minimax-expected.json").read_text(encoding="utf-8"))
    failures = []
    with tempfile.TemporaryDirectory() as tmp:
        copy = Path(tmp) / "fixtures"
        shutil.copytree(root / "minimax", copy / "minimax")
        label = lambda p: os.path.relpath(p, copy)  # noqa: E731
        home = str(copy / "minimax" / "home")
        for location, want in expected["resolve"].items():
            database = resolve_location(str(copy / location))
            if (label(database) if database else None) != want:
                failures.append("minimax resolve %s: expected %r got %r" % (location, want, database))
        for name, case in expected["automatic"].items():
            env = {k: (str(copy / v) if k.endswith("_DIR") and v.strip() else v) for k, v in case["env"].items()}
            got = [label(p) for p in roots_of(["@auto"], env=env, home=home)]
            if got != case["databases"]:
                failures.append("minimax automatic %s: expected %r got %r" % (name, case["databases"], got))
        for name, scenario in expected["scenarios"].items():
            locations = [str(copy / l) if l != "@auto" else l for l in scenario["locations"]]
            env = {"MINIMAX_DATA_DIR": "", "MAVIS_DATA_DIR": ""}
            if [label(p) for p in roots_of(locations, env=env, home=home)] != scenario["databases"]:
                failures.append("minimax %s databases: got %r" % (name, roots_of(locations, env=env, home=home)))
            agents = collect(locations, since_ms=scenario.get("sinceMs"), label=label, env=env, home=home)
            compare(failures, name, views(agents), scenario["agents"])
        live = expected["live"]
        path = copy / "minimax" / "live" / "v2" / "sqlite" / DB_NAME
        steps = [copy / "minimax" / "live-states" / s for s in live["states"]]
        database = None
        for index, state in enumerate(steps):
            shutil.copyfile(state, path)
            if database is None:
                database = Database(str(path), {}, set(), label)
            database.read(live.get("sinceMs") if index == 0 else None)
            database.link_parents()
            compare(failures, "live step %d" % index, views(OrderedDict((a.id, a) for a in database.agents.values())),
                    live["steps"][index])
            for agent in database.agents.values():
                completed = [key for kind, key in agent.completions if kind == "response"]
                if completed != list(agent.responses):
                    failures.append("minimax live step %d: expected one completion per response for %s" %
                                    (index, agent.id))
        created = sorted(str(p.relative_to(copy)) for p in copy.rglob("*")
                         if p.name.endswith(("-wal", "-shm", "-journal")))
        if created:
            failures.append("minimax: reading created %r" % created)
    return failures


if __name__ == "__main__":
    problems = check_fixtures(Path(__file__).resolve().parent.parent / "fixtures")
    print("\n".join(problems) if problems else "minimax reference matches minimax-expected.json")
    sys.exit(1 if problems else 0)
