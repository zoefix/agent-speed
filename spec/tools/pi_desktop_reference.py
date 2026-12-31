#!/usr/bin/env python3
"""Reference reader for PI-Desktop's transcripts (METRICS 4.13 *PI-Desktop*), a part of the source `pi`.

reference.py reads a transcript like any other Pi file (`process_file`) and hands its lines to `line` when the file's
first line shows PI-Desktop's format. Speed, history days, pricing and the performance score are left to it.
`check_fixtures` checks spec/fixtures/pi-desktop-expected.json (written by pi_desktop_fixtures.py) and the file rules
of the relocation pointer on a scratch folder.

  python3 spec/tools/pi_desktop_reference.py --check-fixtures
"""
import json
import ntpath
import os
import posixpath
import sys
import tempfile
from collections import OrderedDict

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import execution_modes_reference as modes  # noqa: E402
from tool_actions import _elements, _last, _skip, digest  # noqa: E402

SOURCE = "pi"
DATABASE = "pi.sqlite"
RETIRED = ".revisions.jsonl"
NO_PROJECT = "pi-desktop"
POINTER = ("PI-Desktop", "storage-location.json")
PLATFORMS = {"macos": "darwin", "windows": "win32", "linux": "linux"}
FAILED = ("error", "aborted", "deferred", "pending")
COPY_MS = 2000
PROJECT_SQL = "SELECT p.path FROM sessions s JOIN projects p ON p.id = s.project_id WHERE s.id = ?"
LEVEL_SQL = "SELECT thinking_level FROM sessions WHERE id = ?"


def engine():
    import reference
    return reference


# ----------------------------------------------------------------------------- locations (METRICS 2, 4.13)

def absolute(path, platform):
    """An absolute path of the platform: on Windows a drive or a UNC path."""
    if platform != "win32":
        return path.startswith("/")
    p = path.replace("/", "\\")
    return p.startswith("\\\\") or (len(p) >= 3 and p[0].isascii() and p[0].isalpha() and p[1:3] == ":\\")


def pointer_path(platform, env=None, home=None):
    """The relocation pointer in Electron's app data folder."""
    paths = ntpath if platform == "win32" else posixpath
    return paths.join(engine().orca_data_folder(env, home, platform), *POINTER)


def pointed_folder(document, platform):
    """`roots.data` of the pointer's document when it is an absolute path, else None."""
    roots = document.get("roots") if isinstance(document, dict) else None
    folder = roots.get("data") if isinstance(roots, dict) else None
    return folder if isinstance(folder, str) and absolute(folder, platform) else None


def data_folder(platform, env=None, home=None, document=None):
    """`<data>`: the variable, else the pointer's folder, else `~/.pi-desktop`."""
    env = os.environ if env is None else env
    paths = ntpath if platform == "win32" else posixpath
    chosen = (env.get("PI_DESKTOP_DATA_DIR") or "").strip()
    if chosen and absolute(chosen, platform):
        return chosen
    return pointed_folder(document, platform) or paths.join(home or os.path.expanduser("~"), ".pi-desktop")


def automatic_root(platform=None, env=None, home=None):
    """The automatic root on this computer: `<data>/sessions`."""
    platform = platform or sys.platform
    document = engine().config_json(pointer_path(platform, env, home))
    paths = ntpath if platform == "win32" else posixpath
    return paths.normpath(paths.join(data_folder(platform, env, home, document), "sessions"))


def location_root(path):
    """What a user location names: a folder that holds `pi.sqlite` is a data folder; any other is itself the root."""
    database = os.path.join(path, DATABASE)
    return os.path.join(path, "sessions") if os.path.isfile(database) and not os.path.islink(database) else path


def is_transcript(path):
    """Whether the file's first line is PI-Desktop's header."""
    ref = engine()
    try:
        with open(path, "rb") as f:
            return is_header(ref.loads(f.readline(ref.MAX_LINE)))
    except (OSError, ValueError, UnicodeDecodeError, RecursionError):
        return False


def is_header(obj):
    if not isinstance(obj, dict):
        return False
    return obj.get("type") == "storage" or (obj.get("type") == "session" and isinstance(obj.get("sessionId"), str))


# ----------------------------------------------------------------------------- values

def text(obj, name):
    """A non-empty string member, else None."""
    value = obj.get(name)
    return value if isinstance(value, str) and value else None


def child(obj, name):
    """An object member; anything else is an empty object."""
    value = obj.get(name)
    return value if isinstance(value, dict) else {}


def duration(value):
    """A finite number >= 0 in whole milliseconds, else None."""
    ref = engine()
    return ref.trunc64(value) if ref.finite(value) and value >= 0 else None


def later(at, ms):
    return min(at + ms, engine().INT64_MAX)


def tokens_of(usage):
    """PI-Desktop's counts normalized (METRICS 3.2), or None when all four are 0."""
    ref = engine()
    fresh, read, write, output = (ref.num(usage.get(k)) for k in ("inputTokens", "cacheReadTokens", "cacheWriteTokens",
                                                                  "outputTokens"))
    if fresh + read + write + output == 0:
        return None
    return dict(input=ref.cap(fresh + read + write), cachedInput=read, cacheWriteInput=write, output=output,
                reasoning=ref.num(usage.get("reasoningTokens")))


def calls_of(meta):
    """The row's calls: a rollup's identified operations, else the usage itself."""
    if not isinstance(meta.get("usage"), dict):
        return []
    usage = meta["usage"]
    operations = usage.get("operations") if isinstance(usage.get("operations"), list) else []
    named = [o for o in operations if isinstance(o, dict) and text(o, "operationId")]
    return named or [usage]


def stop_reason(call, meta):
    reason = child(call, "modelCall").get("stopReason") if call is not None else None
    if isinstance(reason, str):
        return reason
    return meta.get("status") if meta.get("status") in ("error", "aborted") else None


def raw_args(raw, index):
    """The JSON text of `blocks[index].args` exactly as the line stores it (a repeated member: its last value)."""
    s = raw.decode("utf-8", "surrogatepass") if isinstance(raw, bytes) else raw
    blocks = _last(s, _skip(s, 0), "blocks")
    span = _last(s, _elements(s, blocks[0])[index][0], "args")
    return None if span is None else s[span[0]:span[1]]


# ----------------------------------------------------------------------------- work state

class Lanes:
    """The session's own lane (key None) and one per sub-agent, each (phase, since) while it works."""

    def __init__(self):
        self.open = OrderedDict()
        self.settled = set()
        self.ended = None

    def set(self, lane, phase, since):
        if lane not in self.settled:
            self.open[lane] = (phase, since)

    def end(self, lane, at):
        if lane not in self.settled:
            self.open.pop(lane, None)
            self.ended = at if self.ended is None else max(self.ended, at)

    def settle(self, lane, at):
        self.end(lane, at)
        self.settled.add(lane)

    def end_delegates(self):
        for lane in [k for k in self.open if k is not None]:
            del self.open[lane]

    def show(self, state):
        for phase in ("generating", "tools"):
            since = [at for p, at in self.open.values() if p == phase]
            if since:
                state.phase, state.phase_since = phase, max(since)
                state.in_flight = state.phase_since if phase == "generating" else None
                return
        state.phase, state.phase_since, state.in_flight = "idle", self.ended, None


class Context:
    def __init__(self):
        self.header_seen = False
        self.lanes = Lanes()


def context(state):
    if not hasattr(state, "pi_desktop"):
        state.pi_desktop = Context()
        state.phase_since = None
    return state.pi_desktop


# ----------------------------------------------------------------------------- lines

def read_header(state):
    """Reading that starts mid-file takes the first line first (METRICS 5)."""
    ref = engine()
    with open(state.path, "rb") as f:
        header(state, ref.loads(f.readline(ref.MAX_LINE)))


def header(state, obj):
    ref = engine()
    context(state).header_seen = True
    state.is_subagent = False
    if obj.get("type") == "session":
        state.file_created = ref.parse_ts(obj.get("createdAt"))
        if state.file_created is not None:
            ref.omp_touch(state, state.file_created)


def line(state, obj, dedupe, raw=None):
    """One line of a transcript."""
    ref = engine()
    ctx = context(state)
    if not ctx.header_seen:
        header(state, obj)
        return
    kind = obj.get("type")
    if kind not in ("message", "compaction") or not isinstance(obj.get("id"), str):
        return
    at = ref.parse_ts(obj.get("createdAt"))
    if at is None or (state.file_created is not None and at < state.file_created - COPY_MS):
        return
    ref.omp_touch(state, at)
    if kind == "compaction":
        usage = child(obj, "usage")
        if ref.omp_has_usage(usage):
            side(state, "pi-desktop:" + obj["id"], at, ref.pi_tokens(usage), text(obj, "modelId"), dedupe)
        return
    meta = child(obj, "meta")
    parent, nested = text(meta, "parentToolCallId"), text(meta, "nestedParentToolCallId") is not None
    role = obj.get("role")
    if role == "user" and not nested:
        if parent is None:
            ctx.lanes.end_delegates()
        ctx.lanes.set(parent, "generating", at)
    elif role == "assistant":
        assistant(state, ctx.lanes, obj["id"], at, meta, parent, nested, dedupe)
    elif role == "tool":
        tool(state, ctx.lanes, obj, at, parent, nested, dedupe, raw)
    ctx.lanes.show(state)


def assistant(state, lanes, row_id, at, meta, parent, nested, dedupe):
    ref = engine()
    if meta.get("status") == "streaming":
        if not nested:
            lanes.set(parent, "generating", at)
        return
    calls = calls_of(meta)
    timing = child(calls[0], "modelCall") if len(calls) == 1 else {}
    measured = duration(timing.get("durationMs"))
    whole = measured if measured is not None else duration(meta.get("responseDurationMs"))
    known = [d for d in (whole, duration(meta.get("modelStreamDurationMs"))) if d is not None]
    end = later(at, min(known) if known else 0)
    start = end - whole if whole is not None else None
    token = duration(timing.get("firstTokenMs"))
    first = start + token if measured is not None and token is not None and token <= measured else None
    ref.omp_touch(state, end)
    owned = not calls
    for call in calls:
        key = "pi-desktop:" + (text(call, "operationId") or row_id)
        if dedupe.owner(key) not in (None, state.path):
            continue
        owned = True
        tokens = tokens_of(call)
        if tokens is None:
            continue
        dedupe.claim(key, state.path)
        timed = len(calls) == 1 and stop_reason(call, meta) not in FAILED
        model = text(call, "modelId") or text(meta, "modelId")
        ref.emit(state, key, start if timed else None, end, tokens, model, first=first if timed else None)
        state.response_facts[key] = []
        if parent is None and model is not None:
            state.model = model
    if not owned or nested:
        return
    if stop_reason(calls[-1] if calls else None, meta) == "toolUse":
        lanes.set(parent, "tools", end)
    else:
        lanes.end(parent, end)


def tool(state, lanes, obj, at, parent, nested, dedupe, raw):
    ref = engine()
    blocks = obj.get("blocks") if isinstance(obj.get("blocks"), list) else []
    index = next((i for i, b in enumerate(blocks) if isinstance(b, dict) and b.get("type") == "tool_call"), None)
    block = blocks[index] if index is not None else {}
    completed, took = ref.parse_ts(block.get("completedAt")), duration(block.get("durationMs"))
    end = completed if completed is not None else later(at, took or 0)
    ref.omp_touch(state, end)
    details = child(child(block, "result"), "details")
    for operation in details.get("operations") if isinstance(details.get("operations"), list) else []:
        usage = child(operation, "usage") if isinstance(operation, dict) else {}
        tokens = tokens_of(usage) if text(usage, "operationId") else None
        if tokens is not None:
            side(state, "pi-desktop:" + usage["operationId"], end, tokens, text(usage, "modelId"), dedupe)
    if nested:
        return
    call_id = text(block, "callId")
    if parent is None and block.get("name") == "Task" and call_id and isinstance(details.get("status"), str):
        if details["status"] == "running":
            lanes.set(call_id, "generating", end)
        else:
            lanes.settle(call_id, end)
    lanes.set(parent, "generating", end)
    if parent is None and (completed is not None or took is not None) and state.tools is not None:
        args = block.get("args")
        source = raw_args(raw, index) if raw is not None and isinstance(args, (dict, list)) else None
        state.tools.call(state, block.get("callId"), at, block.get("name"), digest(args, source))
        state.tools.result(block.get("callId"), end, obj.get("isError") is True or block.get("isError") is True
                           or block.get("status") in ("error", "denied"))


def side(state, key, at, tokens, model, dedupe):
    """Side usage: no times, and never the agent's model."""
    if dedupe.owner(key) not in (None, state.path):
        return
    dedupe.claim(key, state.path)
    engine().emit(state, key, None, at, tokens, model)
    state.response_facts[key] = []


# ----------------------------------------------------------------------------- pi.sqlite

def metadata(state):
    """The session's project and current effort, from the `pi.sqlite` beside the transcript's folder."""
    ref = engine()
    database = os.path.join(os.path.dirname(os.path.dirname(state.path)), DATABASE)
    session = os.path.basename(state.path)[:-len(".jsonl")]
    row = ref.sqlite_one(database, PROJECT_SQL, session)
    state.project = (ref.basename(row[0]) if row else None) or NO_PROJECT
    row = ref.sqlite_one(database, LEVEL_SQL, session)
    level = row[0] if row and row[0] != "omit" else None
    fact = modes.normalize("effort", level, None, "selected", "session") if level is not None else None
    state.session_facts = [fact] if fact is not None else []


# ----------------------------------------------------------------------------- fixtures

def rel(root, path):
    return os.path.relpath(path, root).replace(os.sep, "/")


def compare(failures, label, want, got):
    if json.loads(json.dumps(got)) != want:
        failures.append("pi-desktop %s: expected %s got %s" % (label, json.dumps(want)[:400], json.dumps(got)[:400]))


def read_file(root, name, dedupe, source=None, tools=None, **how):
    """The parser state of the file `name`, its lines taken from `source` when that is another file. `tools`: the
    actions read before the file was replaced."""
    ref = engine()
    state = ref.FileState(os.path.join(root, name), SOURCE)
    if tools is not None:
        state.tools = tools
    if source is None:
        ref.process_file(state, dedupe, **how)
        if hasattr(state, "pi_desktop"):
            metadata(state)
        return state
    shadow = ref.FileState(os.path.join(root, source), SOURCE)
    assert is_transcript(shadow.path)
    for raw in ref.read_lines(shadow.path):
        try:
            line(state, ref.loads(raw), dedupe, raw)
        except (ValueError, UnicodeDecodeError, RecursionError):
            state.malformed += 1
    return state


def file_view(state):
    ref = engine()
    view = dict(source=state.source, project=state.project, model=state.model, isSubagent=state.is_subagent,
                phase=state.phase, inFlightStartMs=state.in_flight, lastLineMs=state.last_line,
                malformedLines=state.malformed, responses=list(state.responses.values()),
                actions=state.tools.actions, **ref.mode_fields(state))
    if hasattr(state, "pi_desktop"):
        view["phaseSinceMs"] = state.phase_since
    return view


def read_order(root, order, until=None):
    """Every file of `order` (up to `until`) read completely with one shared dedupe set."""
    dedupe = engine().Deduper()
    states = OrderedDict()
    for name in order:
        if name == until:
            break
        states[name] = read_file(root, name, dedupe)
    return states, dedupe


def trace(root, order, name, after):
    """Phase and in-flight start after the first `after` lines of a file."""
    state = read_file(root, name, read_order(root, order, name)[1], max_lines=after)
    return {"phase": state.phase, "phaseSinceMs": state.phase_since, "inFlightStartMs": state.in_flight}


def tail(root, order, name, offset):
    """A file that starts being read at a byte offset."""
    state = read_file(root, name, read_order(root, order, name)[1], start_offset=offset)
    return {"phase": state.phase, "inFlightStartMs": state.in_flight, "lastLineMs": state.last_line,
            "responseKeys": list(state.responses)}


def rewrite(root, order, case):
    """A transcript replaced while the app runs: a fresh parser over the new lines, the same dedupe set, every response
    either version gave (METRICS 4.4, 5) and the actions carried on, so a result read twice counts once (4.13)."""
    _, dedupe = read_order(root, order, case["file"])
    before = read_file(root, case["file"], dedupe, case["before"])
    after = read_file(root, case["file"], dedupe, tools=before.tools)
    merged = OrderedDict(before.responses)
    merged.update(after.responses)
    results = sum(kind == "action" for kind, _ in before.completions)
    return {"phaseBefore": before.phase, "phase": after.phase, "model": after.model, "responses": list(merged.values()),
            "actions": after.tools.actions, "toolResults": results}


def check_fixtures(root):
    path = os.path.join(root, "pi-desktop-expected.json")
    if not os.path.exists(path):
        return ["pi-desktop: pi-desktop-expected.json is missing"]
    expected = json.load(open(path, encoding="utf-8"))
    ref = engine()
    failures = []
    for case in expected["dataFolders"]:
        platform = PLATFORMS[case["platform"]]
        compare(failures, "data folder %s" % case["why"], case["data"],
                data_folder(platform, case["env"], case["home"], case["pointer"]))
        compare(failures, "pointer %s" % case["why"], case["pointerPath"], pointer_path(platform, case["env"], case["home"]))
    for location, want in expected["locations"].items():
        compare(failures, "location " + location, want, rel(root, location_root(os.path.join(root, location))))
    for location, want in expected["discover"].items():
        compare(failures, "discover " + location, want,
                sorted(rel(root, p) for p in ref.discover_pi(location_root(os.path.join(root, location)))))
    for name, want in expected["formats"].items():
        compare(failures, "format " + name, want, is_transcript(os.path.join(root, name)))
    order = expected["order"]
    states, _ = read_order(root, order)
    parents = ref.resolve_parents(list(states.values()))
    for name, state in states.items():
        got = file_view(state)
        got["parentFile"] = rel(root, parents[state.path]) if parents.get(state.path) else None
        for field, value in expected["files"][name].items():
            compare(failures, "%s %s" % (name, field), value, got[field])
    for t in expected["traces"]:
        got = trace(root, order, t["file"], t["afterLine"])
        compare(failures, "%s after line %d" % (t["file"], t["afterLine"]), {k: t[k] for k in got}, got)
    for t in expected["tailReads"]:
        got = tail(root, order, t["file"], t["offset"])
        compare(failures, "%s from byte %d" % (t["file"], t["offset"]), {k: t[k] for k in got}, got)
    for case in expected["rewrites"]:
        got = rewrite(root, order, case)
        compare(failures, "%s rewritten" % case["file"], {k: case[k] for k in got}, got)
    return failures + check_pointer_file()


def check_pointer_file():
    """The pointer counts only as a regular file of at most 1 MiB; the folder it left is never read beside the new one."""
    failures = []
    with tempfile.TemporaryDirectory() as tmp:
        home = os.path.realpath(tmp)
        env = {"XDG_CONFIG_HOME": os.path.join(home, "cfg")}
        moved, default = os.path.join(home, "moved"), os.path.join(home, ".pi-desktop", "sessions")
        pointer = pointer_path("linux", env, home)
        os.makedirs(os.path.dirname(pointer))
        os.makedirs(default)
        document = json.dumps({"version": 1, "roots": {"data": moved, "browser": moved}, "backups": []})

        def check(why, want, content=None):
            if content is not None:
                with open(pointer, "w", encoding="utf-8") as f:
                    f.write(content)
            got = automatic_root("linux", env, home)
            if got != want:
                failures.append("pi-desktop pointer, %s: expected %r got %r" % (why, want, got))
        check("none", default)
        check("a moved folder", os.path.join(moved, "sessions"), document)
        check("not JSON", default, document[:-1])
        check("too large", default, document + " " * (1024 * 1024))
        os.remove(pointer)
        target = os.path.join(home, "elsewhere.json")
        with open(target, "w", encoding="utf-8") as f:
            f.write(document)
        try:
            os.symlink(target, pointer)
        except OSError:
            return failures
        check("a symbolic link", default)
    return failures


def main():
    if sys.argv[1:] != ["--check-fixtures"]:
        print(__doc__.strip())
        sys.exit(2)
    root = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
    failures = check_fixtures(root)
    if failures:
        print("\n".join(failures))
        sys.exit(1)
    print("PI-Desktop reference matches pi-desktop-expected.json")


if __name__ == "__main__":
    main()
