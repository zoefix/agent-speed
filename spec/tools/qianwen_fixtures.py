#!/usr/bin/env python3
"""Qianwen Go fixtures (METRICS 4.23).

  python3 -E -s spec/tools/qianwen_fixtures.py [FIXTURES_DIR]

FIXTURES_DIR/qianwen/qwen-agent plays a Qianwen data root (`%LOCALAPPDATA%\\Qianwen\\User Data\\qwen-agent`,
`~/Library/Application Support/Qianwen/qwen-agent`): two accounts' `projects` trees with three thread logs, plus files
and folders discovery must skip. Lines have the shape the desktop app 5.4 writes (schema 2 events as compact JSON,
`toISOString` times); every id, path and text is synthetic. Writes FIXTURES_DIR/qianwen-expected.json: the files'
agent state, responses and actions as the reference (qianwen_reference.py) reads them, after the hand-computed values
below are asserted against it.
"""
import json
import os
import shutil
import sys
from datetime import datetime, timezone

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import qianwen_reference as qianwen  # noqa: E402
from tool_actions import sha16  # noqa: E402

DAY = datetime(2026, 11, 30, tzinfo=timezone.utc)
ROOT = "qianwen/qwen-agent"
ACCOUNT = ROOT + "/u-5f2c9e/projects"
FILE_A = ACCOUNT + "/p-atlas/sessions/s-0001/thread-events.jsonl"
FILE_B = ACCOUNT + "/p-beta/sessions/s-0002/thread-events.jsonl"
FILE_C = ROOT + "/anonymous/projects/p-notes/sessions/s-0003/thread-events.jsonl"
STRAYS = [
    ROOT + "/thread-events.jsonl",
    ACCOUNT + "/p-atlas/thread-events.jsonl",
    ACCOUNT + "/p-atlas/sessions/s-0001/shell-runtime.jsonl",
    ACCOUNT + "/p-atlas/sessions/s-0001/media/thread-events.jsonl",
    ACCOUNT + "/p-atlas/sessions/s-0004/thread-events.json",
    ACCOUNT + "/p-atlas/sessions/.s-tmp/thread-events.jsonl",
    ACCOUNT + "/.trash/sessions/s-0005/thread-events.jsonl",
    ROOT + "/u-5f2c9e/skills/s/sessions/s-0006/thread-events.jsonl",
    ROOT + "/.anonymous-guest-0f1e2d3c-4b5a-4978-8a9b-0c1d2e3f4a5b/projects/p/sessions/s-0007/thread-events.jsonl",
    # Names compare exactly, also where the file system ignores case (each in its own parent: no checkout collides).
    ROOT + "/u-case/Projects/p/sessions/s-0008/thread-events.jsonl",
    ACCOUNT + "/p-case1/Sessions/s-0009/thread-events.jsonl",
    ACCOUNT + "/p-case2/sessions/s-0010/Thread-Events.jsonl",
]
PLUS, MAX = "qwen3.6-plus", "qwen3.6-max"


def ms(clock):
    """'02:00:01.050' on the fixture day -> Unix ms."""
    h, m, s = clock.split(":")
    return int(DAY.timestamp() * 1000) + (int(h) * 3600 + int(m) * 60) * 1000 + round(float(s) * 1000)


def iso(clock):
    t = ms(clock)
    return datetime.fromtimestamp(t // 1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.") + "%03dZ" % (t % 1000)


class Log:
    """One thread log: events numbered as the app writes them."""

    def __init__(self, thread):
        self.thread, self.seq, self.lines = thread, 0, []

    def event(self, clock, kind, payload, turn=None, **extra):
        self.seq += 1
        event = {"schemaVersion": 2, "eventId": "%s-e%03d" % (self.thread, self.seq), "timestamp": iso(clock),
                 "threadId": self.thread, "seq": self.seq, "type": kind}
        event.update(extra)
        if turn is not None:
            event["turnId"] = turn
        event["payload"] = payload
        self.lines.append(json.dumps(event, ensure_ascii=False, separators=(",", ":")))
        return self

    def item(self, clock, item, turn=None, **extra):
        return self.event(clock, "canonical_item", {"item": item}, turn, promptSeq=1, scope="main",
                          visibility="visible", **extra)

    def raw(self, text):
        self.lines.append(text)
        return self

    def patch(self, old, new):
        """Rewrites the last line's text (an input with spaces, an escaped character): the bytes are the test."""
        assert old in self.lines[-1], old
        self.lines[-1] = self.lines[-1].replace(old, new)
        return self


def meta(cwd, model, effort=None):
    session = {"id": "session", "title": "<title>", "createdAt": iso("00:00:00.000"), "cwd": cwd, "model": model}
    if effort is not None:
        session["effort"] = effort
    return {"session": session}


def started(created=None, model=None):
    payload = {"projectId": "<project>", "messageCount": 1}
    if created is not None:
        payload["createdAt"] = iso(created)
    if model is not None:
        payload["model"] = model
    return payload


def completed(status, finished=None):
    return {"status": status, "assistantText": ""} | ({"finishedAt": iso(finished)} if finished else {})


def part(kind, item_id, call, text, clock, **extra):
    item = {"kind": kind, "id": item_id, "turnSeq": 0, "text": text, "createdAt": iso(clock), "finishedAt": iso(clock)}
    if kind == "message":
        item["role"] = "assistant"
    if call is not None:
        item["llmId" if not call.startswith("req-") else "reqId"] = call
    item.update(extra)
    return item


def tool_call(call_id, name, value, call, clock, revision=0, **extra):
    item = {"kind": "tool-call", "id": call_id + ":call", "turnSeq": 0, "callId": call_id, "toolName": name,
            "createdAt": iso(clock)}
    if revision is not None:
        item["revision"] = revision
    if value is not ...:
        item["input"] = value
    if call is not None:
        item["llmId"] = call
    item.update(extra)
    return item


def tool_output(call_id, clock, error=None):
    item = {"kind": "tool-output", "id": call_id + ":out", "turnSeq": 0, "callId": call_id,
            "result": {"type": "tool_result", "content": "<output>"}, "createdAt": iso(clock), "finishedAt": iso(clock)}
    if error is not None:
        item["isError"] = error
    return item


def usage(call, clock, inp, out, read=0, write=0, model=None, first=None, stop="end_turn", source="provider", **counts):
    body = {"input_tokens": inp, "output_tokens": out, "cache_read_input_tokens": read,
            "cache_creation_input_tokens": write}
    body.update(counts)
    item = {"kind": "usage", "usageSource": source, "id": "t0-usage", "turnSeq": 0, "usage": body}
    if call is not None:
        item["llmId" if not call.startswith("req-") else "reqId"] = call
    if first is not None:
        item["first_content_ms"] = first
    item["createdAt"] = item["finishedAt"] = iso(clock)
    if model is not None:
        item["model"] = model
    if stop is not None:
        item["stopReason"] = stop
    return item


def file_a():
    """Three prompts in one session: parallel tools, an interrupted prompt, a request-id fallback and rows to skip."""
    log = Log("th-a1")
    log.event("02:00:00.000", "session_meta", meta("/Users/dev/code/atlas", PLUS, "high"))
    log.event("02:00:01.050", "turn_started", started("02:00:01.000", PLUS), "turn-a", promptSeq=1)
    log.item("02:00:01.060", {"kind": "message", "id": "t0-u0", "role": "user", "text": "<prompt>"}, "turn-a")
    log.item("02:00:03.100", part("reasoning", "t0-r0", "llm-a1", "先看一下目录结构", "02:00:03.000",
                                  signature="c2lnbmF0dXJl"), "turn-a")
    log.item("02:00:03.150", part("message", "t0-m0", "llm-a1", "Let me look.", "02:00:03.100"), "turn-a")
    log.item("02:00:03.250", tool_call("call-1", "Read", {"path": "src/main.rs"}, "llm-a1", "02:00:03.200"), "turn-a")
    log.item("02:00:03.260", tool_call("call-2", "Glob", {"pattern": "**/*.rs"}, "llm-a1", "02:00:03.200",
                                       revision=None), "turn-a")
    log.item("02:00:03.320", usage("llm-a1", "02:00:03.300", 1200, 150, 3000, 200, PLUS, first=800, stop="tool_use"),
             "turn-a")
    log.item("02:00:03.400", tool_call("call-1", "Read", {"path": "src/main.rs"}, "llm-a1", "02:00:03.400",
                                       revision=1, approval="approved"), "turn-a")
    log.event("02:00:03.500", "agent_progress", {"stage": "tools"}, "turn-a")
    log.item("02:00:04.010", tool_output("call-1", "02:00:04.000", False), "turn-a")
    log.item("02:00:05.510", tool_output("call-2", "02:00:05.500", True), "turn-a")
    log.item("02:00:05.710", tool_output("call-2", "02:00:05.700", False), "turn-a")
    log.item("02:00:06.010", part("reasoning", "t1-r0", "llm-a2", "Found it.", "02:00:06.000"), "turn-a")
    log.item("02:00:07.010", part("message", "t1-m0", "llm-a2", "The bug is in main.rs.", "02:00:07.000"), "turn-a")
    log.item("02:00:08.010", usage("llm-a2", "02:00:08.000", 900, 90, 4200, 0, PLUS, first=300,
                                   output_tokens_details={"reasoning_tokens": 40}), "turn-a")
    log.item("02:00:08.510", usage("llm-a2", "02:00:08.500", 900, 95, 4200, 0, PLUS), "turn-a")
    log.event("02:00:08.210", "turn_completed", completed("completed", "02:00:08.200"), "turn-a")
    # The second prompt: item ids restart, an exact duplicate line, a tie, and an interruption with a tool pending.
    log.event("02:01:00.020", "turn_started", started("02:01:00.000", MAX), "turn-b", promptSeq=2)
    reasoning = part("reasoning", "t0-r0", "llm-b1", "ab", "02:01:01.000")
    log.item("02:01:01.010", reasoning, "turn-b").item("02:01:01.010", reasoning, "turn-b")
    log.item("02:01:01.020", part("message", "t0-m0", "llm-b1", "cd", "02:01:01.000"), "turn-b")
    log.item("02:01:01.500", tool_call("call-3", "Bash", "ls -la", "llm-b1", "02:01:01.500"), "turn-b")
    log.item("02:01:02.010", usage("llm-b1", "02:01:02.000", 800, 20, model=MAX, stop="tool_use"), "turn-b")
    log.event("02:01:05.010", "turn_completed", completed("aborted_streaming", "02:01:05.000"), "turn-b")
    log.item("02:01:06.010", tool_output("call-3", "02:01:06.000"), "turn-b")
    # The third prompt: no createdAt, the model `default`, a request id, a cap, a compaction and a zero row.
    log.event("02:02:00.000", "turn_started", started(model="default"), "turn-c", promptSeq=3)
    log.item("02:02:01.000", part("reasoning", "t0-r0", "req-c1", "xxxxxxxxxx", "02:02:01.000"), "turn-c")
    log.item("02:02:02.000", part("message", "t0-m0", "req-c1", "yyyyyyyyyy", "02:02:02.000"), "turn-c")
    log.item("02:02:03.010", usage("req-c1", "02:02:03.000", 100, 80, first=99999,
                                   completion_tokens_details={"reasoning_tokens": 500}), "turn-c")
    log.item("02:02:03.100", usage(None, "02:02:03.100", 99999, 77, source="compact-snapshot", stop=None) |
             {"id": "t1-usage-compact"}, "turn-c")
    log.event("02:02:03.200", "history_replacement", {"reason": "compact", "replacementItems": [
        part("reasoning", "t0-r0", "llm-old", "old thought", "01:59:00.000"),
        usage("llm-old", "01:59:01.000", 5000, 500, model=PLUS)]}, promptSeq=3)
    log.item("02:02:04.010", usage("llm-c0", "02:02:04.000", 0, 0, model=MAX), "turn-c")
    log.event("02:02:04.500", "turn_completed", completed("completed", "02:02:04.500"), "turn-zzz")
    log.event("02:02:05.010", "turn_completed", completed("completed", "02:02:05.000"), "turn-c")
    return log


def file_b():
    """A file read from the middle: malformed lines, a call without its start, a copy of another file's call."""
    log = Log("th-b1")
    log.raw("   ").raw("{").raw("[]")
    log.lines.append(b'{"schemaVersion":2,"type":"\xff"}')
    v3 = usage("llm-v3", "03:00:00.500", 10, 10)
    log.item("03:00:00.510", v3, "t-old")
    log.patch('"schemaVersion":2', '"schemaVersion":3')
    log.item("03:00:00.700", usage("llm-bad-time", "03:00:00.700", 10, 10), "t-old")
    log.patch('"timestamp":"%s"' % iso("03:00:00.700"), '"timestamp":"yesterday"')
    log.item("03:00:02.010", usage("llm-orphan", "03:00:02.000", 300, 60, model=PLUS, first=200), "t-old")
    log.item("03:00:02.500", usage("llm-a1", "02:00:03.300", 1200, 150, 3000, 200, PLUS, first=800, stop="tool_use"),
             "turn-a")
    log.event("03:00:30.000", "session_meta", meta("C:\\Users\\dev\\repos\\beta-svc", "default", "xhigh"))
    log.event("03:01:00.010", "turn_started", started("03:01:00.000"), "t-b", promptSeq=4)
    log.item("03:01:00.500", part("reasoning", "t0-r0", None, "zz", "03:01:00.500"), "t-b")
    log.item("03:01:00.910", tool_call("call-9", "Write", {"file": "a.txt", "text": "多行\n文本"}, "llm-d1",
                                       "03:01:00.900"), "t-b")
    log.item("03:01:01.010", usage("llm-d1", "03:01:01.000", 10, 50, model=PLUS, first=0, stop="tool_use",
                                   thinking_tokens=20), "t-b")
    log.item("03:01:04.010", tool_output("call-9", "03:01:04.000"), "t-b")
    return log


def file_c():
    """Weights: escaped Han text, a surrogate pair, tool inputs as written, explicit zero, discarded parts."""
    log = Log("th-c1")
    log.event("04:00:00.000", "session_meta", meta("/Users/dev/notes/", PLUS, "medium"))
    log.event("04:00:00.010", "turn_started", started("04:00:00.000"), "turn-1", promptSeq=1)
    log.item("04:00:01.010", part("reasoning", "t0-r0", "llm-e1", "思考", "04:00:01.000", signature="c2ln"), "turn-1")
    log.patch("思考", "\\u601d\\u8003")
    log.item("04:00:01.510", part("message", "t0-m0", "llm-e1", "😀", "04:00:01.500"), "turn-1")
    log.item("04:00:02.010", tool_call("call-w", "web_search", {"q": "天气"}, "llm-e1", "04:00:02.000"), "turn-1")
    log.item("04:00:02.020", tool_call("call-n", "calc", {"n": 1}, "llm-e1", "04:00:02.000"), "turn-1")
    log.patch('"input":{"n":1}', '"input":{ "n": 1 }')
    log.item("04:00:02.030", tool_call("call-w", "web_search", {"q": "天气"}, "llm-e1", "04:00:02.030",
                                       revision=2), "turn-1")
    log.item("04:00:02.510", usage("llm-e1", "04:00:02.500", 50, 100, model=PLUS, first=400, stop="tool_use"),
             "turn-1")
    log.item("04:00:03.010", tool_output("call-w", "04:00:03.000", False), "turn-1")
    log.item("04:00:03.510", tool_output("call-n", "04:00:03.500", False), "turn-1")
    log.item("04:00:04.010", part("reasoning", "t1-r0", "llm-e2", "abc", "04:00:04.000"), "turn-1")
    log.item("04:00:05.010", usage("llm-e2", "04:00:05.000", 60, 40, model=PLUS,
                                   output_tokens_details={"reasoning_tokens": 0}), "turn-1")
    log.event("04:00:05.110", "turn_completed", completed("completed", "04:00:05.100"), "turn-1")
    log.event("04:01:00.010", "turn_started", started("04:01:00.000"), "turn-2", promptSeq=2)
    log.item("04:01:00.510", part("message", "t0-m0", "llm-e3", "Done.", "04:01:00.500"), "turn-2")
    log.item("04:01:01.010", usage("llm-e3", "04:01:01.000", 20, 10, model=PLUS), "turn-2")
    log.event("04:01:01.500", "session_meta", meta("/Users/dev/notes", PLUS))
    log.event("04:01:02.010", "turn_completed", completed("completed", "04:01:02.000"), "turn-2")
    # Without turn ids: a completion discards the parts of a call whose usage never came in that prompt.
    log.event("04:02:00.010", "turn_started", started("04:02:00.000"), promptSeq=3)
    log.item("04:02:00.510", part("reasoning", "t0-r0", "llm-e6", "abc", "04:02:00.500"))
    log.event("04:02:01.010", "turn_completed", completed("aborted_streaming", "04:02:01.000"))
    log.event("04:02:02.010", "turn_started", started("04:02:02.000"), promptSeq=4)
    log.item("04:02:04.010", usage("llm-e6", "04:02:04.000", 5, 30, model=PLUS))
    log.event("04:02:04.100", "turn_completed", completed("completed", "04:02:04.100"))
    # The turn of an item may be on the item only.
    log.event("04:03:00.010", "turn_started", started("04:03:00.000"), "turn-5", promptSeq=5)
    log.item("04:03:00.510", part("reasoning", "t0-r0", "llm-e7", "abcd", "04:03:00.500", turnId="turn-5"))
    log.item("04:03:00.610", part("message", "t0-m0", "llm-e7", "ef", "04:03:00.600"), "turn-5")
    log.item("04:03:01.010", usage("llm-e7", "04:03:01.000", 1, 9, model=PLUS), "turn-5")
    log.event("04:03:01.110", "turn_completed", completed("completed", "04:03:01.100"), "turn-5")
    return log


def write(path, log):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        for text in log.lines:
            f.write((text if isinstance(text, bytes) else text.encode("utf-8")) + b"\n")


def response(rid, start, end, first, inp, read, write_, out, reasoning, model, estimated):
    return {"key": "qianwenGo:" + rid, "startMs": ms(start) if start else None, "endMs": ms(end),
            "firstMs": ms(first) if first else None, "input": inp, "cachedInput": read, "cacheWriteInput": write_,
            "cacheWrite1hInput": 0, "output": out, "reasoning": reasoning, "model": model, "provider": None,
            "fast": False, "final": True, "estimatedReasoning": estimated}


def action(tool, value, call, result, failed, model):
    return {"tool": tool, "digest": sha16(value), "callMs": ms(call), "resultMs": ms(result) if result else None,
            "failed": failed, "model": model}


# Written by hand from METRICS 4.23, 6.10 and EXECUTION-MODES; the reference must agree before anything is written.
HAND = {
    FILE_A: dict(project="atlas", model=MAX, phase="idle", inFlightStartMs=None, lastLineMs=ms("02:02:05.000"),
                 malformedLines=0, responses=[
                     # R = 48 (eight Han characters); V = 12 + (4 + 22) + (4 + 21) = 63; 150 x 48 / 111 = 64.86.
                     response("llm-a1", "02:00:01.000", "02:00:03.300", "02:00:01.800", 4400, 3000, 200, 150, 65,
                              PLUS, True),
                     response("llm-a2", "02:00:05.500", "02:00:08.000", "02:00:05.800", 5100, 4200, 0, 90, 40, PLUS,
                              False),
                     # R = 2, V = 2 + (4 + 8) = 14; 20 x 2 / 16 = 2.5, ties up.
                     response("llm-b1", "02:01:00.000", "02:01:02.000", None, 800, 0, 0, 20, 3, MAX, True),
                     response("req-c1", "02:02:00.000", "02:02:03.000", None, 100, 0, 0, 80, 80, MAX, False)],
                 actions=[action("Read", '{"path":"src/main.rs"}', "02:00:03.200", "02:00:04.000", False, PLUS),
                          action("Glob", '{"pattern":"**/*.rs"}', "02:00:03.200", "02:00:05.500", True, PLUS),
                          action("Bash", "ls -la", "02:01:01.500", "02:01:06.000", None, MAX)]),
    FILE_B: dict(project="beta-svc", model=PLUS, phase="generating", inFlightStartMs=ms("03:01:04.000"),
                 lastLineMs=ms("03:01:04.000"), malformedLines=3, responses=[
                     response("llm-orphan", None, "03:00:02.000", None, 300, 0, 0, 60, 0, PLUS, False),
                     response("llm-d1", "03:01:00.000", "03:01:01.000", "03:01:00.000", 10, 0, 0, 50, 20, PLUS,
                              False)],
                 actions=[action("Write", '{"file":"a.txt","text":"多行\\n文本"}', "03:01:00.900", "03:01:04.000",
                                 None, PLUS)]),
    FILE_C: dict(project="notes", model=PLUS, phase="idle", inFlightStartMs=None, lastLineMs=ms("04:03:01.100"),
                 malformedLines=0, responses=[
                     # R = 12 (escaped Han); V = 2 (one surrogate pair) + (10 + 20) + (4 + 10, spaces as written) = 46;
                     # 100 x 12 / 58 = 20.69.
                     response("llm-e1", "04:00:00.000", "04:00:02.500", "04:00:00.400", 50, 0, 0, 100, 21, PLUS, True),
                     response("llm-e2", "04:00:03.500", "04:00:05.000", None, 60, 0, 0, 40, 0, PLUS, False),
                     response("llm-e3", "04:01:00.000", "04:01:01.000", None, 20, 0, 0, 10, 0, PLUS, False),
                     response("llm-e6", "04:02:02.000", "04:02:04.000", None, 5, 0, 0, 30, 0, PLUS, False),
                     # R = 4, V = 2: 9 x 4 / 6 = 6.
                     response("llm-e7", "04:03:00.000", "04:03:01.000", None, 1, 0, 0, 9, 6, PLUS, True)],
                 actions=[action("web_search", '{"q":"天气"}', "04:00:02.000", "04:00:03.000", False, PLUS),
                          action("calc", '{ "n": 1 }', "04:00:02.000", "04:00:03.500", False, PLUS)]),
}

WEIGHTS = {"先看一下目录结构": 48, "abc": 3, "\n": 1, "\u3400": 6, "\u4dbf": 6, "\u4e00": 6, "\u9fff": 6, "\uf900": 6,
           "\ufaff": 6, "\u33ff": 1, "\u4dc0": 1, "\ua000": 1, "\ufb00": 1, "ぁ": 1, "가": 1, "ｱ": 1, "😀": 2,
           "\U00020000": 2}


def effort(value):
    return {"mode": value, "evidence": "selected"} if value else None


def main():
    root = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else
                           os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
    shutil.rmtree(os.path.join(root, "qianwen"), ignore_errors=True)
    for name, log in ((FILE_A, file_a()), (FILE_B, file_b()), (FILE_C, file_c())):
        write(os.path.join(root, name), log)
    stray = Log("th-x").event("05:00:00.000", "turn_started", started("05:00:00.000"), "t") \
        .item("05:00:01.000", usage("llm-stray", "05:00:01.000", 10, 10), "t")
    for name in STRAYS:
        write(os.path.join(root, name), stray)
    order = [FILE_A, FILE_B, FILE_C]
    states = qianwen.read_fixture_files(root, order)
    files = {}
    for name, state in states.items():
        view = qianwen.file_view(state)
        files[name] = json.loads(json.dumps(dict(view, parentFile=None)))
        for field, want in HAND[name].items():
            if files[name][field] != want:
                sys.exit("%s %s: hand-computed %s, reference %s" % (name, field, json.dumps(want),
                                                                    json.dumps(files[name][field])))
    modes_by_file = {FILE_A: ("high", {r: "high" for r in ("llm-a1", "llm-a2", "llm-b1", "req-c1")}),
                     FILE_B: ("xhigh", {"llm-orphan": None, "llm-d1": "xhigh"}),
                     FILE_C: (None, {"llm-e1": "medium", "llm-e2": "medium", "llm-e3": "medium", "llm-e6": None,
                                     "llm-e7": None})}
    for name, (current, per_response) in modes_by_file.items():
        got_current = files[name]["effort"] and files[name]["effort"]["mode"]
        got = {k.split(":", 1)[1]: v["effort"] and v["effort"]["mode"] for k, v in files[name]["responseModes"].items()}
        if got_current != current or got != per_response:
            sys.exit("%s effort: hand-computed %r %r, reference %r %r" % (name, current, per_response, got_current, got))
    discovered = {loc: sorted(os.path.relpath(p, root).replace(os.sep, "/") for p in qianwen.discover(
        os.path.join(root, loc))) for loc in (ROOT, ACCOUNT)}
    if discovered != {ROOT: sorted(order), ACCOUNT: sorted([FILE_A, FILE_B])}:
        sys.exit("discovery: %r" % discovered)
    for text, want in WEIGHTS.items():
        if qianwen.weight(text) != want:
            sys.exit("weight %r: %d" % (text, qianwen.weight(text)))
    expected = {
        "_comment": "Qianwen Go (METRICS 4.23), written by spec/tools/qianwen_fixtures.py and checked by "
                    "spec/tools/qianwen_reference.py (reference.py --check-fixtures). Paths are relative to the fixtures "
                    "folder; `qianwen/qwen-agent` plays a data root. `automatic`: the automatic root per platform "
                    "(null: the platform has no Qianwen app). `discover`: the thread logs found under a location, "
                    "sorted; every other file in the tree (`notTranscripts`) is skipped and is not a session path. "
                    "`projectsFolder`: whether a location is read as one account's projects folder. `order`: the files "
                    "read completely in this order with one shared dedupe set; `files`: each one's agent state, its "
                    "responses in emission order (with `estimatedReasoning`: the reasoning count is the 4.23 length "
                    "estimate), its actions (METRICS 6.10), current effort and each response's modes "
                    "(EXECUTION-MODES). `weights`: the 4.23 text weight of each string.",
        "version": 1,
        "automatic": [
            {"platform": "windows", "env": {"LOCALAPPDATA": "C:\\Users\\dev\\AppData\\Local"},
             "root": "C:\\Users\\dev\\AppData\\Local\\Qianwen\\User Data\\qwen-agent"},
            {"platform": "macos", "home": "/Users/dev",
             "root": "/Users/dev/Library/Application Support/Qianwen/qwen-agent"},
            {"platform": "linux", "home": "/home/dev", "root": None}],
        "discover": discovered,
        "notTranscripts": sorted(STRAYS),
        "projectsFolder": {ROOT: False, ACCOUNT: True, ACCOUNT + "/": True},
        "order": order,
        "files": files,
        "weights": WEIGHTS,
    }
    with open(os.path.join(root, "qianwen-expected.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, ensure_ascii=False, indent=1)
        f.write("\n")
    print("wrote %d thread logs, %d strays and qianwen-expected.json (%d responses, %d actions)" % (
        len(order), len(STRAYS), sum(len(v["responses"]) for v in files.values()),
        sum(len(v["actions"]) for v in files.values())))


if __name__ == "__main__":
    main()
