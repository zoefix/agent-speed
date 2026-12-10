#!/usr/bin/env python3
"""Command Code transcript fixtures (METRICS 4.22), used by generate_fixtures.py.

  python3 spec/tools/commandcode_fixtures.py OUT_DIR

OUT_DIR/commandcode plays the role of `~/.commandcode`: the root is commandcode/projects, one folder per working
directory (the slug of the cwd) holding `<session id>.jsonl` and its sidecars. Lines are laid out as Command Code
1.96.1 writes them: a version 3 `session` header, then entries with an 8-hex `id`, `parentId` and an ISO `timestamp`
taken when the entry is appended. A round's entries (the prompt, the response, the tool results, steering messages)
are appended together after the round's tools ran, so a response's own end is `message.meta.createdAt`. Synthetic
content only. The returned expectations have the shape of spec/fixtures/parser-expected.json (`order`, `files`,
`mtimes`) plus `discover`, `traces` and `tailReads` (as omp's). Expected values are written by hand from METRICS 4.22,
6.10 and EXECUTION-MODES (Command Code), independently of reference.py.
"""
import hashlib
import json
import os
import sys

from omp_fixtures import iso, ms

DAY = "2026-10-24"
HOME = "/Users/dev"
ROOT = "commandcode/projects"

SONNET = "claude-sonnet-5-5"
GPT = "gpt-5.5"
DEEPSEEK = "deepseek/deepseek-v4-flash"
MIMO = "xiaomi/mimo-v2.6-pro"


def t(clock):
    return ms(clock, DAY)


def slug(cwd):
    """@sindresorhus/slugify of a plain ASCII path: lower case, every other run of characters becomes one `-`."""
    out, dash = [], False
    for ch in cwd.lower():
        if ch.isascii() and ch.isalnum():
            out.append(ch)
            dash = False
        elif not dash:
            out.append("-")
            dash = True
    return "".join(out).strip("-") or "root"


def message_id(seed):
    h = hashlib.sha256(seed.encode("utf-8")).hexdigest()
    return "%s-%s-4%s-a%s-%s" % (h[:8], h[8:12], h[13:16], h[17:20], h[20:32])


def text(value):
    return {"type": "text", "text": value}


def thinking(value):
    return {"type": "thinking", "thinking": value, "signature": ""}


def tool_use(call_id, name, value):
    return {"type": "tool_use", "id": call_id, "name": name, "input": value}


def tool_result(call_id, value):
    return {"type": "tool_result", "tool_use_id": call_id, "content": [text(value)]}


def usage(inp, out, cache_read, cache_write, cache_write_1h=None, cost=None):
    u = {"inputTokens": inp, "outputTokens": out, "cacheReadTokens": cache_read, "cacheWriteTokens": cache_write}
    if cache_write_1h is not None:
        u["cacheWriteTokens1h"] = cache_write_1h
    if cost is not None:
        u["costUsd"] = cost
    return u


class Session:
    """The physical lines of one transcript. Entry ids are 8 hex characters: a 4-character prefix and a counter."""

    def __init__(self, prefix):
        self.prefix, self.lines, self.count, self.last_id = prefix, [], 0, None

    def line(self):
        return len(self.lines)

    def raw(self, value):
        self.lines.append(value)
        return self.line()

    def header(self, created, session_id, cwd, **extra):
        return self.raw(dict({"type": "session", "version": 3, "id": session_id, "timestamp": iso(created),
                              "cwd": cwd}, **extra))

    def entry(self, entry_type, when, parent=False, **fields):
        self.count += 1
        entry_id = "%s%04x" % (self.prefix, self.count)
        row = {"type": entry_type, "id": entry_id, "parentId": self.last_id if parent is False else parent,
               "timestamp": iso(when)}
        row.update(fields)
        self.last_id = entry_id
        self.lines.append(row)
        return entry_id

    def copy(self, rows):
        for row in rows:
            self.lines.append(row)
            self.last_id = row["id"]

    def model_change(self, when, model, parent=False):
        return self.entry("model_change", when, parent, model=model)

    def effort_change(self, when, effort):
        return self.entry("effort_change", when, effort=effort)

    def prompt(self, when, created, value, source="user"):
        meta = {"source": source, "createdAt": created, "messageId": message_id("%s%d" % (self.prefix, created))}
        return self.entry("message", when, message={"role": "user", "content": [text(value)], "meta": meta})

    def results(self, when, blocks):
        meta = {"source": "tool", "messageId": message_id("%s-r%d" % (self.prefix, self.count))}
        return self.entry("message", when, message={"role": "user", "content": blocks, "meta": meta})

    def notice(self, when, value):
        """The note Command Code appends after a failed run: no source, no createdAt."""
        meta = {"messageId": message_id("%s-n%d" % (self.prefix, self.count))}
        return self.entry("message", when, message={"role": "user", "content": [text(value)], "meta": meta})

    def assistant(self, when, created, content, use, model, effort=None):
        meta = {"source": "model", "createdAt": created, "messageId": message_id("%s-a%d" % (self.prefix, created))}
        fields = {"message": {"role": "assistant", "content": content, "meta": meta}, "usage": use, "model": model}
        if effort is not None:
            fields["effort"] = effort
        return self.entry("message", when, **fields)

    def write(self, path):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            for row in self.lines:
                f.write(row if isinstance(row, str) else json.dumps(row, separators=(",", ":"), ensure_ascii=False))
                f.write("\n")


def resp(key, start, end, inp, cached, cache_write, out, model, cache_write_1h=0):
    return {"key": key, "startMs": start, "endMs": end, "firstMs": None, "input": inp, "cachedInput": cached,
            "cacheWriteInput": cache_write, "cacheWrite1hInput": cache_write_1h, "output": out, "reasoning": 0,
            "model": model, "provider": None, "fast": False, "final": True}


def key(entry_id, stamp):
    return "commandcode:%s:%d" % (entry_id, stamp)


def effort(value, evidence):
    return {"mode": value, "evidence": evidence}


def digest(value):
    """METRICS 6.10: an object input's JSON text as the line stores it (compact)."""
    raw = json.dumps(value, separators=(",", ":"), ensure_ascii=False)
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()[:16]


def act(tool, value, call, result, model):
    return {"tool": tool, "digest": digest(value), "callMs": call, "resultMs": result, "failed": None, "model": model}


def write_fixtures(out_dir):
    def p(rel):
        full = os.path.join(out_dir, *rel.split("/"))
        os.makedirs(os.path.dirname(full), exist_ok=True)
        return full

    files, traces, tail_reads, mtimes = {}, [], [], {}

    def trace(rel, line, phase, in_flight=None):
        traces.append(dict(file=rel, afterLine=line, phase=phase, inFlightStartMs=in_flight))

    # ---- Normal turns with tools, a steering message, effort and model changes, and a /rewind branch.
    lumen = HOME + "/projects/lumen"
    lumen_id = "6f1c2a9e-3b7d-4e21-9a5c-0d8e7b6f4a13"
    lumen_rel = "%s/%s/%s.jsonl" % (ROOT, slug(lumen), lumen_id)
    s = Session("a1c3")
    s.header(t("10:00:00.000"), lumen_id, lumen)                                                     # 1
    s.model_change(t("10:00:01.000"), SONNET)                                                        # 2
    s.effort_change(t("10:00:01.500"), "medium")                                                     # 3
    s.prompt(t("10:00:12.400"), t("10:00:05.000"), "Split the renderer from the scheduler")          # 4
    in_a1, in_a2 = {"path": "src/lumen.ts"}, {"pattern": "render("}
    a5 = s.assistant(t("10:00:12.400"), t("10:00:09.800"),
                     [thinking("Find the renderer"), text("Reading the sources."),
                      tool_use("toolu_a1", "read_file", in_a1), tool_use("toolu_a2", "grep", in_a2)],
                     usage(12000, 420, 0, 11800, cache_write_1h=11800, cost=0.0513), SONNET, "medium")  # 5
    s.results(t("10:00:12.400"), [tool_result("toolu_a1", "export class Renderer {}"),
                                  tool_result("toolu_a2", "src/run.ts:41")])                         # 6
    a7 = s.assistant(t("10:00:18.000"), t("10:00:17.950"), [text("Renderer moved to src/render.ts.")],
                     usage(12500, 260, 11800, 600, cost=0.0112), SONNET, "medium")                   # 7
    branch_point = a7
    s.effort_change(t("10:01:00.000"), "high")                                                       # 8
    s.prompt(t("10:02:30.200"), t("10:02:00.000"), "Run the tests")                                  # 9
    in_a3 = {"command": "npm test"}
    a10 = s.assistant(t("10:02:30.200"), t("10:02:20.000"), [tool_use("toolu_a3", "shell_command", in_a3)],
                      usage(12900, 300, 12400, 0), SONNET, "high")                                   # 10
    s.results(t("10:02:30.200"), [tool_result("toolu_a3", "42 passing")])                            # 11
    s.prompt(t("10:02:30.200"), t("10:02:30.150"), "Also run the linter", source="steering")         # 12
    a13 = s.assistant(t("10:02:41.000"), t("10:02:40.900"), [text("Tests and lint pass.")],
                      usage(13300, 410, 12700, 0), SONNET, "high")                                   # 13
    # /rewind to the end of the first turn: the leaf moves back to entry 7, lines 8-13 stay on disk and count.
    s.model_change(t("10:04:50.000"), GPT, parent=branch_point)                                      # 14
    s.prompt(t("10:05:10.000"), t("10:05:00.000"), "Describe the renderer instead")                  # 15
    a16 = s.assistant(t("10:05:10.000"), t("10:05:08.500"), [text("It draws frames.")],
                      usage(5000, 380, 4096, 0), GPT)                                                # 16 no effort
    s.effort_change(t("10:05:30.000"), "xhigh")                                                      # 17
    s.entry("session_info", t("10:06:00.000"), name="Lumen renderer")                                # 18
    lumen_lines = list(s.lines)
    s.write(p(lumen_rel))
    files[lumen_rel] = dict(
        source="commandCode", project="lumen", model=GPT, isSubagent=False, parentFile=None,
        phase="idle", inFlightStartMs=None, lastLineMs=t("10:06:00.000"), malformedLines=0,
        responses=[
            resp(key(a5, t("10:00:12.400")), t("10:00:05.000"), t("10:00:09.800"), 12000, 0, 11800, 420, SONNET,
                 cache_write_1h=11800),
            resp(key(a7, t("10:00:18.000")), t("10:00:12.400"), t("10:00:17.950"), 12500, 11800, 600, 260, SONNET),
            resp(key(a10, t("10:02:30.200")), t("10:02:00.000"), t("10:02:20.000"), 12900, 12400, 0, 300, SONNET),
            resp(key(a13, t("10:02:41.000")), t("10:02:30.150"), t("10:02:40.900"), 13300, 12700, 0, 410, SONNET),
            resp(key(a16, t("10:05:10.000")), t("10:05:00.000"), t("10:05:08.500"), 5000, 4096, 0, 380, GPT),
        ],
        actions=[act("read_file", in_a1, t("10:00:09.800"), t("10:00:12.400"), SONNET),
                 act("grep", in_a2, t("10:00:09.800"), t("10:00:12.400"), SONNET),
                 act("shell_command", in_a3, t("10:02:20.000"), t("10:02:30.200"), SONNET)],
        effort=effort("xhigh", "selected"), speed=None,
        responseModes={
            key(a5, t("10:00:12.400")): {"effort": effort("medium", "recorded"), "speed": None},
            key(a7, t("10:00:18.000")): {"effort": effort("medium", "recorded"), "speed": None},
            key(a10, t("10:02:30.200")): {"effort": effort("high", "recorded"), "speed": None},
            key(a13, t("10:02:41.000")): {"effort": effort("high", "recorded"), "speed": None},
            key(a16, t("10:05:10.000")): {"effort": None, "speed": None},
        })
    trace(lumen_rel, 3, "idle")
    trace(lumen_rel, 4, "idle")
    trace(lumen_rel, 5, "tools")
    trace(lumen_rel, 6, "generating", t("10:00:12.400"))
    trace(lumen_rel, 7, "idle")
    trace(lumen_rel, 10, "tools")
    trace(lumen_rel, 11, "generating", t("10:02:30.200"))
    trace(lumen_rel, 12, "generating", t("10:02:30.200"))
    trace(lumen_rel, 13, "idle")
    trace(lumen_rel, 15, "idle")
    mtimes[lumen_rel] = t("11:00:01.000")
    with open(p(lumen_rel), "rb") as fh:
        offset = len(b"".join(fh.readlines()[:13])) - 1
    tail_reads.append(dict(file=lumen_rel, offset=offset, project="lumen", phase="idle", inFlightStartMs=None,
                           lastLineMs=t("10:06:00.000"), responseKeys=[key(a16, t("10:05:10.000"))]))

    # ---- A gateway model, a call without usage, a failed run, an interrupted tool, and lines that are skipped.
    quasar = HOME + "/projects/quasar"
    quasar_id = "b8e40d17-52c6-4f93-8e1a-7c2d9f0a6b35"
    quasar_rel = "%s/%s/%s.jsonl" % (ROOT, slug(quasar), quasar_id)
    s = Session("b2d4")
    s.header(t("10:10:00.000"), quasar_id, quasar)                                                   # 1
    s.prompt(t("10:10:20.000"), t("10:10:05.000"), "Why is the build slow?")                         # 2
    b3 = s.assistant(t("10:10:20.000"), t("10:10:19.300"), [thinking("Check the bundler"), text("Cold cache.")],
                     usage(28534, 205, 7424, 0, cost=0.003311772), DEEPSEEK, "max")                 # 3
    s.prompt(t("10:11:00.000"), t("10:10:50.000"), "And the tests?")                                 # 4
    s.assistant(t("10:11:00.000"), t("10:10:58.000"), [], usage(0, 0, 0, 0), DEEPSEEK, "max")        # 5 nothing reported
    s.prompt(t("10:12:10.000"), t("10:12:00.000"), "Try again")                                      # 6
    s.notice(t("10:12:10.001"), "Error: The model is overloaded. Try again in a moment.")            # 7 run failed
    s.model_change(t("10:12:30.000"), MIMO)                                                          # 8
    s.prompt(t("10:13:30.000"), t("10:13:00.000"), "Profile the build")                              # 9
    in_b1 = {"command": "sleep 600"}
    b10 = s.assistant(t("10:13:30.000"), t("10:13:20.000"), [tool_use("toolu_b1", "shell_command", in_b1)],
                      usage(9000, 120, 8000, 0), MIMO, "high")                                       # 10
    s.results(t("10:13:55.000"), [tool_result("toolu_b1", "Command interrupted.")])                  # 11 then Esc
    s.raw('{"type":"message","id":"b2d4ffff","timestamp":')                                         # 12 malformed
    s.raw({"type": "message", "parentId": s.last_id, "timestamp": iso(t("10:14:00.000")),
           "message": {"role": "user", "content": [text("No id")]}})                                 # 13 no id
    s.raw({"type": "message", "id": "b2d4fffe", "parentId": s.last_id, "timestamp": "2026-10-24T10:15:00",
           "message": {"role": "user", "content": [text("No zone")]}})                               # 14 no zone
    s.write(p(quasar_rel))
    files[quasar_rel] = dict(
        source="commandCode", project="quasar", model=MIMO, isSubagent=False, parentFile=None,
        phase="generating", inFlightStartMs=t("10:13:55.000"), lastLineMs=t("10:13:55.000"), malformedLines=1,
        responses=[
            resp(key(b3, t("10:10:20.000")), t("10:10:05.000"), t("10:10:19.300"), 28534, 7424, 0, 205, DEEPSEEK),
            resp(key(b10, t("10:13:30.000")), t("10:13:00.000"), t("10:13:20.000"), 9000, 8000, 0, 120, MIMO),
        ],
        actions=[act("shell_command", in_b1, t("10:13:20.000"), t("10:13:55.000"), MIMO)],
        effort=effort("high", "recorded"), speed=None,
        responseModes={
            key(b3, t("10:10:20.000")): {"effort": effort("max", "recorded"), "speed": None},
            key(b10, t("10:13:30.000")): {"effort": effort("high", "recorded"), "speed": None},
        })
    trace(quasar_rel, 2, "idle")
    trace(quasar_rel, 5, "idle")
    trace(quasar_rel, 6, "idle")
    trace(quasar_rel, 7, "idle")
    trace(quasar_rel, 10, "tools")
    trace(quasar_rel, 11, "generating", t("10:13:55.000"))
    mtimes[quasar_rel] = t("11:00:02.000")

    # ---- /fork of lumen after its rewind: a fresh header; the active branch is copied with its ids and timestamps.
    fork_id = "3c9a7e52-0b14-4d6f-b2e8-91a5c4d70f26"
    fork_rel = "%s/%s/%s.jsonl" % (ROOT, slug(lumen), fork_id)
    s = Session("c5e6")
    s.header(t("10:20:00.000"), fork_id, lumen,
             parentSession="%s/.commandcode/projects/%s/%s.jsonl" % (HOME, slug(lumen), lumen_id))   # 1
    branch = [lumen_lines[i] for i in (1, 2, 3, 4, 5, 6, 13, 14, 15, 16, 17)]
    s.copy(branch)                                                                                   # 2-12 copies
    s.prompt(t("10:20:20.000"), t("10:20:10.000"), "Now cache the frames")                           # 13
    c14 = s.assistant(t("10:20:20.000"), t("10:20:18.000"), [text("Frames are cached.")],
                      usage(3000, 240, 5000, 0), GPT, "xhigh")                                       # 14 input < cache
    fork_lines = list(s.lines)
    s.write(p(fork_rel))
    files[fork_rel] = dict(
        source="commandCode", project="lumen", model=GPT, isSubagent=False, parentFile=None,
        phase="idle", inFlightStartMs=None, lastLineMs=t("10:20:20.000"), malformedLines=0,
        responses=[resp(key(c14, t("10:20:20.000")), t("10:20:10.000"), t("10:20:18.000"), 5000, 5000, 0, 240, GPT)],
        actions=[], effort=effort("xhigh", "recorded"), speed=None,
        responseModes={key(c14, t("10:20:20.000")): {"effort": effort("xhigh", "recorded"), "speed": None}})
    trace(fork_rel, 12, "idle")
    trace(fork_rel, 13, "idle")
    mtimes[fork_rel] = t("11:00:03.000")

    # ---- /clone of the fork one second later: its last turn is too recent for the copied-history rule, so only the
    # shared key keeps the response from counting twice.
    clone_id = "e7d2b4a1-6c58-4a3e-9f07-2b1c8d5e3a94"
    clone_rel = "%s/%s/%s.jsonl" % (ROOT, slug(lumen), clone_id)
    s = Session("d7f8")
    s.header(t("10:20:21.000"), clone_id, lumen,
             parentSession="%s/.commandcode/projects/%s/%s.jsonl" % (HOME, slug(lumen), fork_id))   # 1
    s.copy(fork_lines[1:])                                                                           # 2-14 copies
    s.write(p(clone_rel))
    files[clone_rel] = dict(
        source="commandCode", project="lumen", model=None, isSubagent=False, parentFile=None,
        phase="idle", inFlightStartMs=None, lastLineMs=t("10:20:21.000"), malformedLines=0,
        responses=[], actions=[], effort=None, speed=None, responseModes={})
    mtimes[clone_rel] = t("11:00:04.000")

    # ---- A pre-1.0 transcript (format 2: flat lines, no header, no usage) contributes nothing.
    legacy = HOME + "/projects/legacy"
    legacy_id = "0a4b6c8d-1e2f-4a5b-8c7d-9e0f1a2b3c4d"
    legacy_rel = "%s/%s/%s.jsonl" % (ROOT, slug(legacy), legacy_id)
    s = Session("e9a0")
    for n, (role, content) in enumerate((("user", "Hello"), ("assistant", [text("Hi there.")]))):
        s.raw({"id": message_id("legacy%d" % n), "timestamp": iso(t("09:00:0%d.000" % n)), "sessionId": legacy_id,
               "parentId": None, "role": role, "content": content, "gitBranch": "-",
               "metadata": {"source": "cli", "timestamp": iso(t("09:00:0%d.000" % n)), "version": 2}})
    s.write(p(legacy_rel))
    files[legacy_rel] = dict(
        source="commandCode", project=None, model=None, isSubagent=False, parentFile=None,
        phase="idle", inFlightStartMs=None, lastLineMs=None, malformedLines=0,
        responses=[], actions=[], effort=None, speed=None, responseModes={})
    mtimes[legacy_rel] = t("11:00:05.000")

    # ---- A header of an unknown format version: the file contributes nothing, even its usage.
    future_id = "5f6e7d8c-9b0a-4c1d-a2e3-f4a5b6c7d8e9"
    future_rel = "%s/%s/%s.jsonl" % (ROOT, slug(quasar), future_id)
    s = Session("f1b2")
    s.raw({"type": "session", "version": 4, "id": future_id, "timestamp": iso(t("10:30:00.000")), "cwd": quasar})
    s.prompt(t("10:30:10.000"), t("10:30:01.000"), "Hello")
    s.assistant(t("10:30:10.000"), t("10:30:09.000"), [text("Hi.")], usage(100, 10, 0, 0), GPT)
    s.write(p(future_rel))
    files[future_rel] = dict(
        source="commandCode", project=None, model=None, isSubagent=False, parentFile=None,
        phase="idle", inFlightStartMs=None, lastLineMs=None, malformedLines=0,
        responses=[], actions=[], effort=None, speed=None, responseModes={})
    mtimes[future_rel] = t("11:00:06.000")

    # ---- Discovery decoys: none of these is a transcript.
    head = json.dumps(lumen_lines[0], separators=(",", ":")) + "\n"
    stem = "%s/%s/%s" % (ROOT, slug(lumen), lumen_id)
    decoys = {
        stem + ".checkpoints.jsonl": head,
        stem + ".prompts.jsonl": head,
        stem + ".meta.json": json.dumps({"title": "Lumen renderer", "model": GPT}) + "\n",
        stem + ".jsonl.4242.tmp": head,
        stem + ".v2.bak": head,
        "%s/%s/mcp.json" % (ROOT, slug(lumen)): "{}\n",
        "%s/%s/%s/nested.jsonl" % (ROOT, slug(lumen), lumen_id): head,
        "%s/stray.jsonl" % ROOT: head,
        "%s/.trash/%s.jsonl" % (ROOT, lumen_id): head,
        "commandcode/history.jsonl": '{"display":"hello"}\n',
        "commandcode/sessions/hooks-audit.jsonl": "{}\n",
    }
    for rel, content in decoys.items():
        with open(p(rel), "w", encoding="utf-8", newline="\n") as fh:
            fh.write(content)

    order = sorted(mtimes, key=lambda rel: (mtimes[rel], rel))
    for rel in order:
        os.utime(p(rel), (mtimes[rel] / 1000, mtimes[rel] / 1000))
    return {
        "_comment": "Command Code root: %s (the folder commandcode plays ~/.commandcode). The fork copies lumen's "
                    "active branch after its /rewind with the original ids and timestamps under a fresh header "
                    "(copied history, METRICS 4.22); the clone a second later shares the fork's last key." % ROOT,
        "order": order,
        "mtimes": mtimes,
        "discover": sorted(files),
        "files": {rel: files[rel] for rel in order},
        "traces": traces,
        "tailReads": tail_reads,
    }


def main():
    if len(sys.argv) != 2:
        print(__doc__.strip())
        sys.exit(2)
    print(json.dumps(write_fixtures(sys.argv[1]), indent=2))


if __name__ == "__main__":
    main()
