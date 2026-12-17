#!/usr/bin/env python3
"""Reference reader for Qianwen Go (METRICS 4.23): the thread logs of the Qianwen desktop app's local agent tasks.

reference.py reads a thread log like any other transcript (`process_file`) and hands every parsed line to `line`;
speed, history days, pricing and the performance score are left to it. `check_fixtures` checks
spec/fixtures/qianwen-expected.json (written by qianwen_fixtures.py).

  python3 spec/tools/qianwen_reference.py --check-fixtures
"""
import json
import ntpath
import os
import posixpath
import sys
from collections import OrderedDict

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import execution_modes_reference as modes  # noqa: E402
from tool_actions import _last, _skip, digest  # noqa: E402

SOURCE = "qianwenGo"
FILE_NAME = "thread-events.jsonl"
SCHEMA = 2
HAN = ((0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xF900, 0xFAFF))


def engine():
    import reference
    return reference


# ----------------------------------------------------------------------------- locations (METRICS 2, 4.23)

def automatic_root(platform, env=None, home=None):
    """The automatic entry: Windows `%LOCALAPPDATA%\\Qianwen\\User Data\\qwen-agent`, macOS
    `~/Library/Application Support/Qianwen/qwen-agent`; None on Linux, which has no Qianwen app."""
    env = os.environ if env is None else env
    if platform == "windows":
        local = env.get("LOCALAPPDATA") or ntpath.join(home or "", "AppData", "Local")
        return ntpath.join(local, "Qianwen", "User Data", "qwen-agent")
    if platform == "macos":
        return posixpath.join(home or os.path.expanduser("~"), "Library", "Application Support", "Qianwen",
                              "qwen-agent")
    return None


def is_projects(root):
    """A location named `projects` (any case) is one account's projects folder; anything else is a data root."""
    return os.path.basename(os.path.normpath(root)).lower() == "projects"


def _named(path, name):
    """Whether `path` holds an entry called exactly `name` (also where the file system ignores case)."""
    try:
        return name in os.listdir(path)
    except OSError:
        return False


def _folders(path, name=None):
    """The real folders in `path` (no symbolic links): the one called exactly `name`, or every one not starting with
    `.`."""
    try:
        names = sorted(os.listdir(path))
    except OSError:
        return []
    out = []
    for n in names:
        if (n != name) if name is not None else n.startswith("."):
            continue
        p = os.path.join(path, n)
        if not os.path.islink(p) and os.path.isdir(p):
            out.append(p)
    return out


def discover(root, limit=20_000):
    """`<account>/projects/<project>/sessions/<session>/thread-events.jsonl` under a data root, or
    `<project>/sessions/<session>/thread-events.jsonl` under a projects folder; newest first."""
    if not os.path.isdir(root):
        return []
    projects = [root] if is_projects(root) else [p for a in _folders(root) for p in _folders(a, "projects")]
    found = []
    for folder in projects:
        for project in _folders(folder):
            for sessions in _folders(project, "sessions"):
                for session in _folders(sessions):
                    path = os.path.join(session, FILE_NAME)
                    if _named(session, FILE_NAME) and not os.path.islink(path) and os.path.isfile(path):
                        found.append(path)
    found.sort(key=lambda p: (-os.path.getmtime(p), p))
    return found[:limit]


# ----------------------------------------------------------------------------- values

def text(obj, name):
    """A non-empty string member, else None."""
    value = obj.get(name)
    return value if isinstance(value, str) and value else None


def child(obj, name):
    value = obj.get(name)
    return value if isinstance(value, dict) else None


def stamp(obj, name):
    return engine().parse_ts(obj.get(name))


def weight(value):
    """The desktop app's relative text weight: 6 per Han character (U+3400–4DBF, U+4E00–9FFF, U+F900–FAFF), 1 per
    other UTF-16 code unit."""
    total = 0
    for ch in value:
        cp = ord(ch)
        total += 6 if any(a <= cp <= b for a, b in HAN) else 2 if cp > 0xFFFF else 1
    return total


def text_weight(obj, name):
    value = obj.get(name)
    return weight(value) if isinstance(value, str) else 0


def raw_input(raw):
    """The JSON text of `payload.item.input` exactly as the line stores it (a repeated member: its last value)."""
    s = raw.decode("utf-8", "surrogatepass") if isinstance(raw, bytes) else raw
    if s.startswith("\ufeff"):
        s = s[1:]
    start = _skip(s, 0)
    payload = _last(s, start, "payload")
    if payload is None or s[payload[0]] != "{":
        return None
    item = _last(s, payload[0], "item")
    if item is None or s[item[0]] != "{":
        return None
    span = _last(s, item[0], "input")
    return None if span is None else s[span[0]:span[1]]


def reasoning_count(usage):
    """The provider's reasoning count: a nonnegative integer `reasoning_tokens`, else `thinking_tokens`, in `usage`,
    then `output_tokens_details`, then `completion_tokens_details`; None when none has one."""
    ordinal = engine().ordinal
    for obj in (usage, child(usage, "output_tokens_details"), child(usage, "completion_tokens_details")):
        if obj is None:
            continue
        for name in ("reasoning_tokens", "thinking_tokens"):
            if ordinal(obj.get(name)) is not None:
                return obj[name]
    return None


# ----------------------------------------------------------------------------- events

class Event:
    __slots__ = ("kind", "time", "turn", "model", "cwd", "effort", "rid", "tokens", "latency", "has_tools",
                 "call", "result", "item_id", "weight", "reasoning")

    def __init__(self, kind, time, turn=None, **fields):
        self.kind, self.time, self.turn = kind, time, turn
        for name in self.__slots__[3:]:
            setattr(self, name, fields.get(name))


def response_id(item):
    return text(item, "llmId") or text(item, "reqId")


def read_event(obj, raw):
    """One parsed line as an event, or None when the line adds nothing (not malformed)."""
    ref = engine()
    if ref.ordinal(obj.get("schemaVersion")) != SCHEMA:
        return None
    at = ref.parse_ts(obj.get("timestamp"))
    payload = child(obj, "payload")
    if at is None or payload is None:
        return None
    turn = text(obj, "turnId")
    kind = text(obj, "type")
    if kind == "session_meta":
        session = child(payload, "session")
        if session is None:
            return None
        return Event("session", at, model=text(session, "model"), cwd=text(session, "cwd"),
                     effort=text(session, "effort"))
    if kind == "turn_started":
        created = stamp(payload, "createdAt")
        return Event("start", created if created is not None else at, turn, model=text(payload, "model"))
    if kind == "turn_completed":
        finished = stamp(payload, "finishedAt")
        return Event("end", finished if finished is not None else at, turn)
    item = child(payload, "item") if kind == "canonical_item" else None
    return None if item is None else read_item(item, turn or text(item, "turnId"), at, raw)


def read_item(item, turn, at, raw=None):
    ref = engine()
    finished = stamp(item, "finishedAt")
    end = finished if finished is not None else at
    kind = text(item, "kind")
    if kind == "reasoning" or (kind == "message" and text(item, "role") == "assistant"):
        return Event(kind, end, turn, rid=response_id(item), item_id=text(item, "id"),
                     weight=text_weight(item, "text"))
    if kind == "usage" and text(item, "usageSource") == "provider" and child(item, "usage") is not None:
        usage = item["usage"]
        read, write = ref.num(usage.get("cache_read_input_tokens")), ref.num(usage.get("cache_creation_input_tokens"))
        tokens = dict(input=ref.cap(ref.num(usage.get("input_tokens")) + read + write), cachedInput=read,
                      cacheWriteInput=write, output=ref.num(usage.get("output_tokens")), reasoning=0)
        return Event("usage", end, turn, model=text(item, "model"), rid=response_id(item), tokens=tokens,
                     latency=ref.ordinal(item.get("first_content_ms")),
                     has_tools=text(item, "stopReason") == "tool_use", reasoning=reasoning_count(usage))
    if kind == "tool-call" and text(item, "callId") and ref.ordinal(item.get("revision")) in (None, 0):
        created = stamp(item, "createdAt")
        call_weight = text_weight(item, "toolName")
        dig = digest(None, None)
        if "input" in item:
            source = raw_input(raw) if raw is not None else None
            if source is None:
                source = json.dumps(item["input"], ensure_ascii=False, separators=(",", ":"))
            dig = digest(item["input"], source)
            call_weight += weight(source)
        return Event("tool", created if created is not None else at, turn, rid=response_id(item),
                     call=(item["callId"], text(item, "toolName"), dig), item_id=item["callId"], weight=call_weight)
    if kind == "tool-output" and text(item, "callId"):
        failed = item.get("isError") if isinstance(item.get("isError"), bool) else None
        return Event("result", end, turn, result=(item["callId"], failed))
    return None


# ----------------------------------------------------------------------------- the parser

class Parts:
    """The weights of one model call's reasoning and other output, each item id once per kind."""

    def __init__(self):
        self.items = set()
        self.reasoning = 0
        self.other = 0

    def add(self, event):
        if event.item_id is not None:
            if (event.kind, event.item_id) in self.items:
                return
            self.items.add((event.kind, event.item_id))
        if event.kind == "reasoning":
            self.reasoning += event.weight
        else:
            self.other += event.weight

    def estimate(self, output):
        """output × R / (R + V), rounded to nearest with ties up; 0 without reasoning."""
        if self.reasoning == 0:
            return 0
        whole, rest = divmod(output * self.reasoning, self.reasoning + self.other)
        return whole + (1 if 2 * rest >= self.reasoning + self.other else 0)


class Context:
    """Per-file state between lines: lengths and ids only."""

    def __init__(self):
        self.pending = set()  # call ids of original tool calls without a result in the current turn
        self.seen = set()  # response ids whose usage was read
        self.parts = {}  # (turn, response id) -> Parts
        self.turn = None
        self.start = None


def context(state):
    if not hasattr(state, "qianwen"):
        state.qianwen = Context()
    return state.qianwen


def line(state, obj, dedupe, raw=None):
    """One line of a thread log (METRICS 4.23)."""
    event = read_event(obj, raw)
    if event is None:
        return
    ref = engine()
    ctx = context(state)
    ref.omp_touch(state, event.time)
    kind = event.kind
    if kind == "session":
        project = ref.basename(event.cwd)
        if project:
            state.project = project
        if event.model is not None and event.model != "default":
            state.model = event.model
        fact = modes.normalize("effort", event.effort, None, "selected", "session") if event.effort else None
        state.facts = [fact] if fact is not None else []
    elif kind == "start":
        ctx.parts.clear()
        ctx.turn = event.turn
        ctx.pending.clear()
        if event.model is not None and event.model != "default":
            state.model = event.model
        ctx.start = event.time
        state.phase, state.in_flight = "generating", event.time
    elif kind in ("reasoning", "message"):
        add_part(ctx, event)
    elif kind == "tool":
        call_id, tool, dig = event.call
        if call_id not in ctx.pending:
            ctx.pending.add(call_id)
            add_part(ctx, event)
            if state.tools is not None:
                state.tools.call(state, call_id, event.time, tool, dig)
    elif kind == "usage":
        usage(state, ctx, event, dedupe)
    elif kind == "result":
        call_id, failed = event.result
        if state.tools is not None:
            state.tools.result(call_id, event.time, failed)
        if call_id in ctx.pending:
            ctx.pending.discard(call_id)
            if not ctx.pending:
                ctx.turn = event.turn
                ctx.start = event.time
                state.phase, state.in_flight = "generating", event.time
    elif kind == "end" and (ctx.turn is None or event.turn == ctx.turn):
        ctx.parts.clear()
        ctx.turn = ctx.start = None
        ctx.pending.clear()
        state.phase, state.in_flight = "idle", None


def add_part(ctx, event):
    if event.weight <= 0 or event.rid is None or event.rid in ctx.seen:
        return
    ctx.parts.setdefault((event.turn, event.rid), Parts()).add(event)


def usage(state, ctx, event, dedupe):
    ref = engine()
    if event.rid is None or event.rid in ctx.seen:
        return
    ctx.seen.add(event.rid)
    parts = ctx.parts.pop((event.turn, event.rid), None)
    key = "qianwenGo:" + event.rid
    if dedupe.owner(key) not in (None, state.path):
        return
    dedupe.claim(key, state.path)
    start = ctx.start if event.turn == ctx.turn and ctx.start is not None and ctx.start < event.time else None
    ctx.start = None
    ctx.turn = event.turn
    if event.model is not None:
        state.model = event.model
    tokens = event.tokens
    if tokens["input"] + tokens["output"] > 0:
        output = tokens["output"]
        explicit = event.reasoning
        tokens["reasoning"] = min(explicit, output) if explicit is not None else parts.estimate(output) if parts else 0
        first = start + event.latency if start is not None and event.latency is not None and \
            event.latency <= event.time - start else None
        ref.emit(state, key, start, event.time, tokens, event.model or state.model, first=first)
        state.responses[key]["estimatedReasoning"] = tokens["reasoning"] > 0 and explicit is None
        state.response_facts[key] = list(state.facts)
    state.phase, state.in_flight = ("tools" if event.has_tools or ctx.pending else "idle"), None


# ----------------------------------------------------------------------------- fixtures

def rel(root, path):
    return os.path.relpath(path, root).replace(os.sep, "/")


def compare(failures, label, want, got):
    if json.loads(json.dumps(got)) != want:
        failures.append("qianwenGo %s: expected %s got %s" % (label, json.dumps(want)[:400], json.dumps(got)[:400]))


def file_view(state):
    ref = engine()
    return dict(source=state.source, project=state.project, model=state.model, isSubagent=state.is_subagent,
                phase=state.phase, inFlightStartMs=state.in_flight, lastLineMs=state.last_line,
                malformedLines=state.malformed, responses=list(state.responses.values()),
                actions=state.tools.actions if state.tools is not None else [], **ref.mode_fields(state))


def read_fixture_files(root, order):
    """Every file of `order` read completely with one shared dedupe set, as the history analysis reads them."""
    ref = engine()
    dedupe = ref.Deduper()
    states = OrderedDict()
    for name in order:
        state = ref.FileState(os.path.join(root, name), SOURCE)
        ref.process_file(state, dedupe)
        states[name] = state
    return states


def check_fixtures(root):
    path = os.path.join(root, "qianwen-expected.json")
    if not os.path.exists(path):
        return ["qianwenGo: qianwen-expected.json is missing"]
    expected = json.load(open(path, encoding="utf-8"))
    failures = []
    for case in expected["automatic"]:
        compare(failures, "automatic %s" % case["platform"], case["root"],
                automatic_root(case["platform"], case.get("env", {}), case.get("home")))
    for location, want in expected["discover"].items():
        compare(failures, "discover " + location, want,
                sorted(rel(root, p) for p in discover(os.path.join(root, location))))
    for location, want in expected["projectsFolder"].items():
        compare(failures, "projects folder " + location, want, is_projects(os.path.join(root, location)))
    states = read_fixture_files(root, expected["order"])
    parents = engine().resolve_parents(list(states.values()))
    for name, state in states.items():
        want = expected["files"][name]
        got = file_view(state)
        got["parentFile"] = rel(root, parents[state.path]) if parents.get(state.path) else None
        for field, value in want.items():
            compare(failures, "%s %s" % (name, field), value, got[field])
    for name, want in expected["weights"].items():
        compare(failures, "weight %r" % name, want, weight(name))
    return failures


def main():
    if sys.argv[1:] != ["--check-fixtures"]:
        print(__doc__.strip())
        sys.exit(2)
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures")
    failures = check_fixtures(root)
    if failures:
        print("\n".join(failures))
        sys.exit(1)
    print("Qianwen Go reference matches qianwen-expected.json")


if __name__ == "__main__":
    main()
