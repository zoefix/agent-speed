#!/usr/bin/env python3
"""Reference reader for OpenBitFun (METRICS 4.21): the usage ledger and the session folders.

Speed, history days and pricing are left to reference.py. `collect` reads a list of locations completely (the history
rule: no waiting); `since_ms` gives the startup read of `--dump-today` instead, at `now_ms`. `Reader.cycle` replays the
live updates of 4.21 *Updates*, one read cycle at a time.
"""
import json
import math
import ntpath
import os
import posixpath
import re
import stat as stat_module
import sys
import time
from collections import OrderedDict
from datetime import datetime, timezone
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from devin_reference import is_regular, loads, resolved, token  # noqa: E402

if hasattr(sys, "set_int_max_str_digits"):
    sys.set_int_max_str_digits(0)  # integer literals of any length are numbers (METRICS 3.6)

SOURCE = "openbitfun"
LEDGER = ("data", "token_usage", "records")
RECORD_FOLDER = "model-attempts"
MAX_LEDGER_FILE = 64 * 1024 * 1024
MAX_METADATA = 16 * 1024 * 1024
MAX_TURN = 64 * 1024 * 1024
WINDOW_MS = 15 * 60_000
DATE_FILE = re.compile(r"([0-9]{4}-[0-9]{2}-[0-9]{2})\.json")
TURN_FILE = re.compile(r"turn-([0-9]{4,})\.json")
INT64_MIN, INT64_MAX = -2 ** 63, 2 ** 63 - 1
TS_RE = re.compile(r"([0-9]{4})-([0-9]{2})-([0-9]{2})[Tt ]([0-9]{2}):([0-9]{2}):([0-9]{2})(?:\.([0-9]+))?"
                   r"(?:[Zz]|([+-])([0-9]{2}):?([0-9]{2}))")
FINAL = ("exact", "none", "settled")


# --- Values ------------------------------------------------------------------------------------------------------


def blank(value):
    """Not a string, or empty or whitespace only (METRICS 4.9 *Blank*)."""
    return not isinstance(value, str) or not value.strip()


def text_value(raw):
    return None if blank(raw) else raw.strip()


def finite_ms(value):
    """A finite number (METRICS 3.6) truncated and saturated to Int64, else None."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    if isinstance(value, int):
        try:
            float(value)
        except OverflowError:
            return None
    elif not math.isfinite(value):
        return None
    return max(INT64_MIN, min(INT64_MAX, int(value)))


def saturate(value):
    return max(INT64_MIN, min(INT64_MAX, value))


def integer(value):
    return isinstance(value, int) and not isinstance(value, bool)


def days_from_civil(y, m, d):
    y = y - 1 if m <= 2 else y
    era = y // 400
    yoe = y - era * 400
    doy = (153 * (m + (-3 if m > 2 else 9)) + 2) // 5 + d - 1
    return era * 146_097 + yoe * 365 + yoe // 4 - yoe // 100 + doy - 719_468


def parse_ts(value):
    """A timestamp string of METRICS 3.1 -> Unix ms, else None (the parser of reference.py)."""
    if not isinstance(value, str) or len(value) > 64:
        return None
    m = TS_RE.fullmatch(value)
    if not m:
        return None
    y, mo, d, h, mi, s = (int(g) for g in m.groups()[:6])
    frac, sign, oh, om = m.groups()[6:]
    month_days = (29 if y % 4 == 0 and (y % 100 != 0 or y % 400 == 0) else 28) if mo == 2 else \
        30 if mo in (4, 6, 9, 11) else 31
    if not (1 <= mo <= 12 and 1 <= d <= month_days and h <= 23 and mi <= 59 and s <= 59):
        return None
    offset = 0
    if sign:
        if int(oh) > 23 or int(om) > 59:
            return None
        offset = (int(oh) * 3600 + int(om) * 60) * (1 if sign == "+" else -1)
    seconds = days_from_civil(y, mo, d) * 86_400 + h * 3600 + mi * 60 + s - offset
    return seconds * 1000 + int((frac or "0")[:3].ljust(3, "0"))


def read_document(path, limit):
    """The JSON object of a regular file of at most `limit` bytes; None when it is absent or does not parse."""
    try:
        if not stat_module.S_ISREG(os.lstat(path).st_mode):
            return None
        with open(path, "rb") as handle:
            data = handle.read(limit + 1)
    except OSError:
        return None
    if len(data) > limit:
        return None
    try:
        return loads(data.decode("utf-8"))
    except UnicodeDecodeError:
        return None


def identity(path):
    """(size, mtime ms) of a regular file, else None."""
    try:
        st = os.lstat(path)
    except OSError:
        return None
    return (st.st_size, st.st_mtime_ns // 1_000_000) if stat_module.S_ISREG(st.st_mode) else None


def last_component(path):
    parts = [p for p in re.split(r"[\\/]", path or "") if p]
    return parts[-1] if parts else None


# --- Roots ------------------------------------------------------------------------------------------------------


def path_module(platform):
    return ntpath if platform.startswith("win") else posixpath


def user_folder(env=None, home=None, platform=None):
    """`<U>` of METRICS 4.21: `$OPENBITFUN_USER_ROOT` when not blank (as it is), else `<config>/openbitfun`."""
    env = os.environ if env is None else env
    home = home or os.path.expanduser("~")
    platform = platform or sys.platform
    paths = path_module(platform)
    if not blank(env.get("OPENBITFUN_USER_ROOT")):
        return env["OPENBITFUN_USER_ROOT"]
    if platform.startswith("win"):
        config = env.get("APPDATA") or paths.join(home, "AppData", "Roaming")
    elif platform in ("darwin", "macos"):
        config = paths.join(home, "Library", "Application Support")
    else:
        xdg = env.get("XDG_CONFIG_HOME") or ""
        config = xdg if xdg.startswith("/") else paths.join(home, ".config")
    return paths.join(config, "openbitfun")


def automatic(env=None, home=None, platform=None):
    """(ledger, home) of the automatic entry, whether they exist or not."""
    env = os.environ if env is None else env
    home = home or os.path.expanduser("~")
    platform = platform or sys.platform
    paths = path_module(platform)
    obf_home = env["OPENBITFUN_HOME"] if not blank(env.get("OPENBITFUN_HOME")) else paths.join(home, ".openbitfun")
    return paths.join(user_folder(env, home, platform), *LEDGER), obf_home


def resolve_location(folder):
    """(ledger, home) a user location names; either is None when the folder is not one."""
    ledger = next((p for p in (os.path.join(folder, *LEDGER), os.path.join(folder, "records")) if os.path.isdir(p)),
                  None)
    return ledger, folder if os.path.isdir(os.path.join(folder, "projects")) else None


def roots_of(locations, env=None, home=None, platform=None):
    """(ledgers, homes) of a location list (`"@auto"` = the automatic entry), each once (resolved), in list order."""
    ledgers, homes = [], []
    for location in locations:
        if location == "@auto":
            ledger, obf_home = automatic(env, home, platform)
            ledger, obf_home = (p if os.path.isdir(p) else None for p in (ledger, obf_home))
        else:
            ledger, obf_home = resolve_location(location)
        for path, found in ((ledger, ledgers), (obf_home, homes)):
            if path and resolved(path) not in map(resolved, found):
                found.append(path)
    return ledgers, homes


def ledger_files(ledger):
    """(date, path) of a ledger's files in reading order: by date, the record file before the projection."""
    found = []
    for rank, folder in enumerate((os.path.join(ledger, RECORD_FOLDER), ledger)):
        if rank == 0 and not plain_folder(folder):
            continue
        try:
            names = os.listdir(folder)
        except OSError:
            continue
        for name in names:
            match = DATE_FILE.fullmatch(name)
            if match and is_regular(os.path.join(folder, name)):
                found.append((match.group(1), rank, os.path.join(folder, name)))
    return [(date, path) for date, _, path in sorted(found)]


def session_index(homes):
    """session id -> its folder: `<home>/projects/<key>/sessions/<id>/` with a regular metadata.json whose `sessionId`
    is the folder name (or that does not parse); the first home in list order, then the first key (ordinal), has it."""
    index = {}
    for obf_home in homes:
        projects = os.path.join(obf_home, "projects")
        for key in sorted(names_in(projects)):
            sessions = os.path.join(projects, key, "sessions")
            for sid in sorted(names_in(sessions)):
                folder = os.path.join(sessions, sid)
                metadata = os.path.join(folder, "metadata.json")
                if sid in index or not is_regular(metadata):
                    continue
                doc = read_document(metadata, MAX_METADATA)
                if doc is not None and doc.get("sessionId") != sid:
                    continue
                index[sid] = folder
    return index


def plain_folder(path):
    """A folder that is not a symbolic link (METRICS 2: links are never followed below a root)."""
    return os.path.isdir(path) and not os.path.islink(path)


def names_in(folder):
    if not plain_folder(folder):
        return []
    try:
        return [n for n in os.listdir(folder) if not os.path.islink(os.path.join(folder, n))
                and os.path.isdir(os.path.join(folder, n))]
    except OSError:
        return []


# --- Records -------------------------------------------------------------------------------------------------------


def context_of(element):
    details = element.get("token_details")
    ctx = details.get("openbitfunModelRequest") if isinstance(details, dict) else None
    if not isinstance(ctx, dict) or blank(ctx.get("attemptId")):
        return None
    version = ctx.get("version")
    return ctx if not isinstance(version, bool) and isinstance(version, (int, float)) and version == 1 else None


def parse_record(element):
    """The fields of one ledger element that METRICS 4.21 reads, or None when it is malformed."""
    if not isinstance(element, dict) or blank(element.get("session_id")):
        return None
    sid, ctx, stamp = element["session_id"], context_of(element), element.get("timestamp")
    if ctx is None and not isinstance(stamp, str):
        return None
    start = parse_ts(ctx.get("startedAt")) if ctx is not None else None
    start = start if start is not None else parse_ts(stamp)
    if start is None:
        return None
    inp = token(element.get("input_tokens"))
    cached = min(token(element.get("cached_tokens")), inp)
    out = token(element.get("output_tokens"))
    details = element.get("token_details")
    reasoning = token(details.get("reasoningTokenCount")) if isinstance(details, dict) else 0
    ctx = ctx or {}
    attempt = ctx.get("attemptIndex")
    return dict(
        key="openbitfun:" + (ctx["attemptId"] if ctx else sid + "@" + stamp), sid=sid, context=bool(ctx),
        turn=element.get("turn_id") if isinstance(element.get("turn_id"), str) else None,
        round=ctx.get("roundId") if isinstance(ctx.get("roundId"), str) else None,
        attempt=attempt if integer(attempt) and attempt >= 1 else None,
        outcome=ctx.get("outcome"), start=start, raw_input=element.get("input_tokens"),
        raw_output=element.get("output_tokens"),
        empty=ctx.get("usageKnown") is False or (inp == 0 and out == 0),
        model=next((text_value(m) for m in (ctx.get("responseModel"), ctx.get("requestedModel"),
                                            element.get("effective_model_name")) if not blank(m)), None),
        tokens=dict(input=inp, cachedInput=cached,
                    cacheWriteInput=min(token(element.get("cache_write_tokens")), inp - cached),
                    cacheWrite1hInput=0, output=out, reasoning=min(reasoning, out)))


def response(record, agent_id, start, end, first):
    return dict(key=record["key"], agentId=agent_id, startMs=start, endMs=end, firstMs=first,
                model=record["model"], provider=None, final=True, fast=False, **record["tokens"])


# --- Sessions ------------------------------------------------------------------------------------------------------


def session_identity(folder):
    """The identity of a session folder: its metadata.json and its turn files."""
    turns = os.path.join(folder, "turns")
    try:
        names = sorted(n for n in os.listdir(turns) if TURN_FILE.fullmatch(n)) if plain_folder(turns) else []
    except OSError:
        names = []
    return identity(os.path.join(folder, "metadata.json")), tuple((n, identity(os.path.join(turns, n))) for n in names)


class Session:
    """One session folder: its metadata (None when it does not parse) and its turn files."""

    def __init__(self, folder):
        self.folder = folder
        self.meta = read_document(os.path.join(folder, "metadata.json"), MAX_METADATA)

    def turn_files(self):
        turns = os.path.join(self.folder, "turns")
        if not plain_folder(turns):
            return []
        try:
            names = os.listdir(turns)
        except OSError:
            return []
        found = [(int(m.group(1)), name) for name in names for m in [TURN_FILE.fullmatch(name)] if m]
        return [os.path.join(turns, name) for _, name in sorted(found, reverse=True)
                if is_regular(os.path.join(turns, name))]

    def turn(self, turn_id):
        """The turn file whose `turnId` is `turn_id`, searched from the highest index down."""
        if not isinstance(turn_id, str):
            return None
        for path in self.turn_files():
            doc = read_document(path, MAX_TURN)
            if doc is not None and doc.get("turnId") == turn_id:
                return doc
        return None

    def field(self, *names):
        value = self.meta
        for name in names:
            value = value.get(name) if isinstance(value, dict) else None
        return value

    def phase(self):
        """(phase, since) from `lastTurn` (METRICS 4.21 *Sessions*)."""
        last = self.field("lastTurn")
        last = last if isinstance(last, dict) else {}
        if last.get("status") == "inprogress":
            turn = self.turn(last.get("turnId"))
            rounds = turn.get("modelRounds") if turn is not None else None
            rounds = [r for r in rounds if isinstance(r, dict)] if isinstance(rounds, list) else []
            if rounds and rounds[-1].get("status") in ("streaming", "pending"):
                phase, at = "generating", finite_ms(rounds[-1].get("startTime"))
            elif rounds:
                phase, at = "tools", finite_ms(rounds[-1].get("endTime"))
            else:
                usage = self.field("currentContextUsage")
                times = [finite_ms(turn.get("startTime")) if turn is not None else None,
                         finite_ms(usage.get("timestamp")) if isinstance(usage, dict)
                         and usage.get("turnId") == last.get("turnId") else None]
                times = [t for t in times if t is not None]
                phase, at = "generating", max(times) if times else None
        else:
            at = finite_ms(last.get("endTime"))
            phase, at = "idle", at if at is not None else finite_ms(self.field("lastFinishedAt"))
        return phase, at if at is not None else finite_ms(self.field("lastActiveAt"))


def timing(record, session, now_ms):
    """(kind, startMs, endMs, firstMs) of a record (METRICS 4.21 *Timing*): kind exact, usage, waiting or untimed.
    `now_ms` None is the analysis, which has no waiting."""
    start = record["start"]
    if not record["context"]:
        return "untimed", None, start, None
    turn = session.turn(record["turn"]) if session is not None else None
    rounds = turn.get("modelRounds") if turn is not None else None
    found = next((r for r in rounds if isinstance(r, dict) and r.get("id") == record["round"]), None) \
        if isinstance(rounds, list) and record["round"] is not None else None
    if found is not None and record["attempt"] is not None and integer(found.get("attemptCount")) \
            and found["attemptCount"] == record["attempt"]:
        ttft, visible, stream = (finite_ms(found.get(k)) for k in ("ttftMs", "firstVisibleOutputMs",
                                                                     "streamDurationMs"))
        if None not in (ttft, visible, stream) and 0 <= visible <= ttft and stream >= visible:
            return "exact", start, saturate(start + ttft - visible + stream), saturate(start + ttft)
    completed = record["outcome"] == "completed"
    usage = session.field("currentContextUsage") if session is not None else None
    if completed and isinstance(usage, dict) and usage.get("source") == "model_request" \
            and record["turn"] is not None and usage.get("turnId") == record["turn"] \
            and integer(usage.get("inputTokens")) and integer(record["raw_input"]) \
            and usage["inputTokens"] == record["raw_input"] \
            and integer(usage.get("outputTokens")) and integer(record["raw_output"]) \
            and usage["outputTokens"] == record["raw_output"]:
        at = finite_ms(usage.get("timestamp"))
        if at is not None and at >= start:
            return "usage", start, at, None
    last = session.field("lastTurn") if session is not None else None
    if now_ms is not None and completed and isinstance(last, dict) and record["turn"] is not None \
            and last.get("turnId") == record["turn"] and last.get("status") == "inprogress" \
            and start >= now_ms - WINDOW_MS:
        return "waiting", None, None, None
    return "untimed", None, start, None


# --- Agents --------------------------------------------------------------------------------------------------------


class Agent:
    """One session, with the fields reference.py's performance rows read (`path`, `source`, `tools`, `completions`)."""
    source = SOURCE
    tools = None

    def __init__(self, agent_id, sid, session=None):
        self.id = agent_id
        self.path = agent_id
        self.sid = sid
        self.session = session
        self.parent_id = None
        self.model = None
        self.phase = "idle"
        self.phase_since = None
        self.in_flight = None
        self.last_line = None
        self.responses = OrderedDict()

    @property
    def is_subagent(self):
        return self.session is not None and "subagent" in (self.session.field("sessionKind"),
                                                           self.session.field("relationship", "kind"))

    @property
    def project(self):
        return last_component(self.cwd) or self.sid

    @property
    def cwd(self):
        path = self.session.field("workspacePath") if self.session is not None else None
        return None if blank(path) else path

    @property
    def completions(self):
        return [("response", key) for key in self.responses]

    def refresh(self):
        """Phase and lastLineMs from the session folder and the responses."""
        if self.session is not None:
            self.phase, self.phase_since = self.session.phase()
        times = [self.phase_since] + [r["endMs"] for r in self.responses.values()]
        if self.session is not None:
            times.append(finite_ms(self.session.field("lastActiveAt")))
        times = [t for t in times if t is not None]
        self.last_line = max(times) if times else None
        self.in_flight = self.phase_since if self.phase == "generating" else None

    def view(self):
        return dict(project=self.project, cwdPath=self.cwd, model=self.model, isSubagent=self.is_subagent,
                    parentId=self.parent_id, phase=self.phase, phaseSinceMs=self.phase_since,
                    inFlightStartMs=self.in_flight, lastLineMs=self.last_line, responses=list(self.responses.values()))


class Reader:
    """The source over one location list. `complete()` is the analysis, `startup()` the startup read, `cycle()` one
    live read cycle; `emitted` holds the upserts of the last call, in order."""

    def __init__(self, locations, env=None, home=None, platform=None, label=lambda p: p):
        self.locations, self.env, self.home, self.platform = locations, env, home, platform or sys.platform
        self.label = label
        self.owners = {}                  # key -> the ledger whose copy was read first (3.4)
        self.records = OrderedDict()      # key -> (ledger, date, record)
        self.state = {}                   # key -> exact, usage, untimed, waiting or none
        self.agents = OrderedDict()
        self.files = {}                   # ledger file -> identity when last read
        self.seen_sessions = {}           # session folder -> identity when last read
        self.malformed = OrderedDict()    # ledger -> malformed elements, each file as last read
        self.malformed_files = {}         # ledger file -> its malformed elements as last read
        self.unread = set()               # ledger files the startup window skipped, not read since
        self.since = None                 # the startup window's start
        self.known = (set(), set())       # the ledgers and homes read so far
        self.unreadable = []              # ledger files that did not parse (as last read)
        self.emitted = []
        self.ledgers, self.homes, self.index = [], [], {}

    def discover(self):
        self.ledgers, self.homes = roots_of(self.locations, self.env, self.home, self.platform)
        self.index = session_index(self.homes)

    def detected(self):
        return bool(self.ledgers or self.homes)

    def read_file(self, ledger, date, path):
        """Reads one ledger file whole; returns the keys not seen before."""
        self.files[path] = identity(path)
        self.unread.discard(path)
        self.malformed.setdefault(ledger, 0)
        self.malformed[ledger] -= self.malformed_files.pop(path, 0)
        doc = read_document(path, MAX_LEDGER_FILE)
        records = doc.get("records") if doc is not None else None
        if path in self.unreadable:
            self.unreadable.remove(path)
        if not isinstance(records, list):
            self.unreadable.append(path)
            return []
        new = []
        for element in records:
            record = parse_record(element)
            if record is None:
                self.malformed[ledger] += 1
                self.malformed_files[path] = self.malformed_files.get(path, 0) + 1
                continue
            if record["key"] in self.owners:
                continue
            self.owners[record["key"]] = ledger
            self.records[record["key"]] = (ledger, date, record)
            self.agent_of(ledger, record["sid"])
            new.append(record["key"])
        return new

    @staticmethod
    def can_improve(record, session):
        """Whether an untimed or usage-timed record may still get exact timing (METRICS 4.21 *Settled*): it has a
        context and a session folder, and its turn is still in progress."""
        last = session.field("lastTurn") if session is not None else None
        return bool(record["context"]) and isinstance(last, dict) and last.get("turnId") == record["turn"] \
            and last.get("status") == "inprogress"

    def agent_of(self, ledger, sid):
        folder = self.index.get(sid)
        agent_id = self.label(folder) if folder is not None else self.label(ledger) + "#" + sid
        agent = self.agents.get(agent_id)
        if agent is None:
            agent = self.agents[agent_id] = Agent(agent_id, sid, Session(folder) if folder is not None else None)
        return agent

    def track(self, folder, sid):
        """Tracks a session folder whose metadata.json is recent or changed; re-reads it when tracked already."""
        agent = self.agents.get(self.label(folder))
        if agent is None:
            self.agents[self.label(folder)] = Agent(self.label(folder), sid, Session(folder))
        else:
            agent.session = Session(folder)

    def remember_sessions(self):
        """Remembers the identity of every session folder; returns (folders whose metadata.json changed, folders
        whose metadata.json or turn files changed) since the last call."""
        meta, changed = set(), set()
        for folder in self.index.values():
            now = session_identity(folder)
            before = self.seen_sessions.get(folder)
            if before != now:
                changed.add(folder)
                if before is None or before[0] != now[0]:
                    meta.add(folder)
            self.seen_sessions[folder] = now
        return meta, changed

    def evaluate(self, key, now_ms, since_ms=None):
        """Applies one record's timing; emits it when it is new or gets exact timing (METRICS 4.21 *Updates*)."""
        before = self.state.get(key)
        if before in FINAL:
            return
        ledger, _, record = self.records[key]
        if record["empty"]:
            self.state[key] = "none"
            return
        agent = self.agent_of(ledger, record["sid"])
        kind, start, end, first = timing(record, agent.session, now_ms)
        if kind == "waiting":
            self.state[key] = before or "waiting"
            return
        if before not in (None, "waiting") and kind != "exact":
            return
        if before in (None, "waiting") and since_ms is not None and end < since_ms:
            self.state[key] = "none"
            return
        self.state[key] = kind if kind == "exact" or self.can_improve(record, agent.session) else "settled"
        agent.responses[key] = response(record, agent.id, start, end, first)
        agent.model = record["model"] or agent.model
        self.emitted.append(agent.responses[key])

    def finish(self):
        """Parents (METRICS 6.7) and every agent's phase."""
        by_sid = {agent.sid: agent for agent in self.agents.values() if agent.session is not None}
        for agent in self.agents.values():
            parent = agent.session.field("relationship", "parentSessionId") if agent.is_subagent else None
            agent.parent_id = by_sid[parent].id if not blank(parent) and parent in by_sid else None
        parents = {agent.id: agent.parent_id for agent in self.agents.values()}
        for agent in self.agents.values():
            seen, cur = set(), agent.id
            while cur is not None and cur not in seen:
                seen.add(cur)
                cur = parents.get(cur)
            if cur is not None:
                agent.parent_id = None  # METRICS 6.7: self references and cycles resolve to null
            agent.refresh()

    def complete(self):
        """The analysis (METRICS 8): every ledger file of every ledger, no waiting."""
        self.discover()
        self.emitted = []
        keys = [k for ledger in self.ledgers for date, path in ledger_files(ledger)
                for k in self.read_file(ledger, date, path)]
        for key in keys:
            self.evaluate(key, None)
        self.finish()
        return self.agents

    def startup(self, since_ms, now_ms):
        """The startup read (METRICS 4.21 *Reading*) with the window from `since_ms` (todayStartMs − 15 min)."""
        self.discover()
        self.remember_sessions()
        self.known = (set(self.ledgers), set(self.homes))
        self.emitted = []
        self.since = since_ms
        keys = []
        for ledger in self.ledgers:
            for date, path in ledger_files(ledger):
                if (identity(path) or (0, -1))[1] >= since_ms:
                    keys += self.read_file(ledger, date, path)
                else:
                    self.files[path] = identity(path)
                    self.unread.add(path)
        for sid, folder in self.index.items():
            mtime = (identity(os.path.join(folder, "metadata.json")) or (0, -1))[1]
            if mtime >= since_ms:
                self.track(folder, sid)
        for key in keys:
            self.evaluate(key, now_ms, since_ms)
        self.finish()
        return self.agents

    def cycle(self, now_ms):
        """One live read cycle, a rediscovery: changed ledger files are read again (one the startup window skipped
        keeps that window), a session folder whose metadata.json changed is tracked, a tracked session whose files
        changed is read again, and every record not yet final whose session changed, and every waiting record, is
        tried again."""
        self.discover()
        self.emitted = []
        fresh, windowed = set(), set()
        new_ledgers = [l for l in self.ledgers if l not in self.known[0]]
        new_homes = [h for h in self.homes if h not in self.known[1]]
        for ledger in new_ledgers:
            # A ledger found while running is read as at startup (METRICS 4.21 *Reading*): older files wait for a change.
            for date, path in ledger_files(ledger):
                if (identity(path) or (0, -1))[1] < self.since:
                    self.files[path] = identity(path)
                    self.unread.add(path)
        for ledger in self.ledgers:
            for date, path in ledger_files(ledger):
                if ledger in new_ledgers and path not in self.unread:
                    keys = self.read_file(ledger, date, path)
                    fresh.update(keys)
                    windowed.update(keys)
                elif self.files.get(path) != identity(path):
                    skipped = path in self.unread
                    keys = self.read_file(ledger, date, path)
                    fresh.update(keys)
                    if skipped:
                        windowed.update(keys)
        meta, changed = self.remember_sessions()
        for sid, folder in self.index.items():
            if any(folder.startswith(h + os.sep) for h in new_homes) and self.label(folder) not in self.agents and \
                    (identity(os.path.join(folder, "metadata.json")) or (0, -1))[1] < self.since:
                continue  # a home found while running tracks its sessions as at startup
            if folder in meta or (folder in changed and self.label(folder) in self.agents):
                self.track(folder, sid)
        self.known = (set(self.ledgers), set(self.homes))
        for key, (ledger, _, record) in self.records.items():
            if key in fresh or self.index.get(record["sid"]) in changed or self.state.get(key) == "waiting":
                self.evaluate(key, now_ms, self.since if key in windowed else None)
        self.finish()
        return self.agents


def collect(locations, since_ms=None, now_ms=None, label=lambda p: p, env=None, home=None, platform=None):
    """Every agent of a location list, by agent id: the analysis, or with `since_ms` the startup read at `now_ms`
    (default: the current time)."""
    reader = Reader(locations, env, home, platform, label)
    if since_ms is None:
        return reader.complete()
    return reader.startup(since_ms, now_ms if now_ms is not None else int(time.time() * 1000))


def records(locations, since_ms=None):
    """(source, agent id, response) of every OpenBitFun response, for reference.py's history."""
    return [(SOURCE, agent.id, dict(r)) for agent in collect(locations, since_ms).values()
            for r in agent.responses.values()]


def session_count(agents, today_start_ms):
    """Sessions with a response today, sub-agents not counted (METRICS 4.21 *Detected*)."""
    return sum(1 for agent in agents.values() if not agent.is_subagent
               and any(r["endMs"] >= today_start_ms for r in agent.responses.values()))


def contributions(reader):
    """The history contributions of METRICS 4.21 *History*, per `<ledger path>#<D>`: the identity of the date's files
    and of the metadata.json of every session folder its records name, and the keys whose responses it owns."""
    result = OrderedDict()
    for ledger in reader.ledgers:
        dates = OrderedDict()
        for date, path in ledger_files(ledger):
            dates.setdefault(date, []).append(path)
        for date, paths in dates.items():
            sessions = set()
            for path in paths:
                doc = read_document(path, MAX_LEDGER_FILE)
                elements = doc.get("records") if doc is not None else None
                for element in elements if isinstance(elements, list) else []:
                    if isinstance(element, dict) and not blank(element.get("session_id")) \
                            and element["session_id"] in reader.index:
                        sessions.add(os.path.join(reader.index[element["session_id"]], "metadata.json"))
            keys = [k for k, (l, d, _) in reader.records.items() if l == ledger and d == date
                    and reader.state.get(k) not in (None, "none", "waiting")]
            result[reader.label(ledger) + "#" + date] = dict(
                files={reader.label(p): list(identity(p)) for p in paths},
                sessions={reader.label(p): list(identity(p)) for p in sorted(sessions)}, keys=keys)
    return result


def day_totals(responses):
    """UTC day totals of responses (METRICS 8): measured = final with a valid interval, widened to 500 ms."""
    days = {}
    for r in responses:
        day = datetime.fromtimestamp(r["endMs"] / 1000, tz=timezone.utc).strftime("%Y-%m-%d")
        row = days.setdefault(day, dict(requests=0, input=0, cachedInput=0, cacheWriteInput=0, output=0,
                                        reasoning=0, measuredOutput=0, measuredMs=0, agents=set(), models={}))
        model = row["models"].setdefault(r["model"] or "", dict(requests=0, output=0, measuredOutput=0, measuredMs=0))
        row["requests"] += 1
        model["requests"] += 1
        model["output"] += r["output"]
        for field in ("input", "cachedInput", "cacheWriteInput", "output", "reasoning"):
            row[field] += r[field]
        start, end = r["startMs"], r["endMs"]
        if start is not None and 0 <= end - start <= WINDOW_MS:
            for target in (row, model):
                target["measuredOutput"] += r["output"]
                target["measuredMs"] += max(500, end - start)
        row["agents"].add(r["agentId"])
    for row in days.values():
        row["agents"] = len(row["agents"])
    return days


# --- Fixtures ------------------------------------------------------------------------------------------------------


def compare(failures, name, want, got):
    if want != got:
        failures.append("openbitfun %s: expected %r got %r" % (name, want, got))


def check_agents(failures, name, want, agents):
    got = {aid: agent.view() for aid, agent in agents.items()}
    compare(failures, name + " agents", sorted(want), sorted(got))
    for aid, fields in want.items():
        for field, value in fields.items():
            compare(failures, "%s %s %s" % (name, aid, field), value, got.get(aid, {}).get(field))


def write_step(scratch, step):
    path = os.path.join(scratch, *step["write"].split("/"))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    text = step["text"] if "text" in step else json.dumps(step["doc"], separators=(",", ":"), ensure_ascii=False)
    with open(path, "w", encoding="utf-8", newline="") as handle:
        handle.write(text)
    os.utime(path, ns=(step["mtime"] * 1_000_000, step["mtime"] * 1_000_000))


def check_live(live):
    """Replays `live` in a scratch folder (METRICS 4.21 *Updates*)."""
    import tempfile
    failures = []
    with tempfile.TemporaryDirectory() as tmp:
        scratch = os.path.join(tmp, "live")
        os.makedirs(scratch)
        label = lambda p: os.path.relpath(p, scratch).replace(os.sep, "/")  # noqa: E731
        reader = Reader([os.path.join(scratch, l) for l in live["locations"]], label=label)
        for n, step in enumerate(live["steps"], start=1):
            if "write" in step:
                write_step(scratch, step)
                continue
            if step["read"] == "startup":
                reader.startup(live["todayStartMs"] - WINDOW_MS, step["nowMs"])
            else:
                reader.cycle(step["nowMs"])
            compare(failures, "live step %d emitted" % n, step["emitted"], reader.emitted)
            if "malformed" in step:
                compare(failures, "live step %d malformed" % n, step["malformed"],
                        {label(k): v for k, v in reader.malformed.items()})
            for aid, fields in step["agents"].items():
                agent = reader.agents.get(aid)
                got = agent.view() if agent is not None else {}
                compare(failures, "live step %d %s" % (n, aid), fields, {k: got.get(k) for k in fields})
            compare(failures, "live step %d agent ids" % n, sorted(step["agents"]), sorted(reader.agents))
    return failures


def check_fixtures(root):
    import shutil
    import tempfile
    root = Path(root)
    expected = json.loads((root / "openbitfun-expected.json").read_text(encoding="utf-8"))
    failures = []
    for case in expected["automatic"]:
        ledger, obf_home = automatic(case["env"], case["home"], case["platform"])
        compare(failures, "automatic %r" % case, [case["ledger"], case["openbitfunHome"]], [ledger, obf_home])
    with tempfile.TemporaryDirectory() as tmp:
        copy = Path(tmp) / "fixtures"
        shutil.copytree(root / "openbitfun", copy / "openbitfun")
        for rel, ms in expected["mtimes"].items():
            os.utime(copy / rel, ns=(ms * 1_000_000, ms * 1_000_000))
        label = lambda p: os.path.relpath(p, copy).replace(os.sep, "/")  # noqa: E731
        for location, want in expected["resolve"].items():
            got = [label(p) if p else None for p in resolve_location(str(copy / location))]
            compare(failures, "resolve " + location, [want["ledger"], want["home"]], got)
        for name, scenario in expected["scenarios"].items():
            env = {"OPENBITFUN_USER_ROOT": "", "OPENBITFUN_HOME": "", "APPDATA": "", "XDG_CONFIG_HOME": ""}
            home = str(copy / scenario["home"])
            locations = [l if l == "@auto" else str(copy / l) for l in scenario["locations"]]
            reader = Reader(locations, env, home, "darwin", label)
            if "todayStartMs" in scenario:
                agents = reader.startup(scenario["todayStartMs"] - WINDOW_MS, scenario["nowMs"])
                compare(failures, name + " detected", scenario["detected"], reader.detected())
                compare(failures, name + " sessionCount", scenario["sessionCount"],
                        session_count(agents, scenario["todayStartMs"]))
                compare(failures, name + " waiting", scenario["waiting"],
                        [k for k in reader.records if reader.state.get(k) == "waiting"])
            else:
                agents = reader.complete()
                compare(failures, name + " contributions", scenario["contributions"],
                        json.loads(json.dumps(contributions(reader))))
                compare(failures, name + " history", scenario["history"],
                        day_totals([r for agent in agents.values() for r in agent.responses.values()]))
            compare(failures, name + " ledgers", scenario["ledgers"], [label(p) for p in reader.ledgers])
            compare(failures, name + " homes", scenario["homes"], [label(p) for p in reader.homes])
            compare(failures, name + " malformed", scenario["malformed"],
                    {label(k): v for k, v in reader.malformed.items()})
            compare(failures, name + " unreadable", scenario["unreadable"], [label(p) for p in reader.unreadable])
            check_agents(failures, name, scenario["agents"], agents)
        failures += check_live(expected["live"])
    return failures


if __name__ == "__main__":
    problems = check_fixtures(Path(__file__).resolve().parent.parent / "fixtures")
    print("\n".join(problems) if problems else "openbitfun reference matches openbitfun-expected.json")
    sys.exit(1 if problems else 0)
