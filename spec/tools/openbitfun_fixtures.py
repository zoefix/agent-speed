#!/usr/bin/env python3
"""OpenBitFun fixtures (METRICS 4.21), with hand-computed expectations.

  python3 spec/tools/openbitfun_fixtures.py [FIXTURES_DIR]

FIXTURES_DIR/openbitfun holds:
  home                                  a macOS home folder: the automatic entry's user data folder
                                        (Library/Application Support/openbitfun, its ledger data/token_usage/records)
                                        and home (.openbitfun)
  second-home                           a second home: a copy of a session the first home has (ignored) and the folder
                                        of a session the first home lacks
  both                                  a folder that is both a ledger (data/token_usage/records) and a home (projects)

The files have the shape OpenBitFun 1.0.12 writes (spec/research/openbitfun.md: compact JSON, ledger keys in
alphabetical order, RFC 3339 times with nine fraction digits, Unix ms in the session documents); conversation text is
a short placeholder. Writes FIXTURES_DIR/openbitfun-expected.json. Every value is synthetic except the round timings
taken from the command-line capture (604/600/4613 of a one-round turn, 606/600/4614 of a retried round). Expected
values are written here by hand from METRICS 4.21, never by a reader.
"""
import json
import os
import shutil
import sys
from datetime import datetime, timezone
from pathlib import Path

DAY = 1795132800000  # 2026-11-20T00:00:00Z
TEXT = "<content>"
HOME = "openbitfun/home"
USER = HOME + "/Library/Application Support/openbitfun"
LEDGER = USER + "/data/token_usage/records"
OBF = HOME + "/.openbitfun"
SECOND = "openbitfun/second-home"
BOTH = "openbitfun/both"
BOTH_LEDGER = BOTH + "/data/token_usage/records"
OLD_MTIME = DAY - 5 * 86_400_000


def at(h, m, s=0, ms=0, day=0):
    """Unix ms of hh:mm:ss.mmm UTC on the fixture day (2026-11-20) plus `day` days."""
    return DAY + day * 86_400_000 + ((h * 60 + m) * 60 + s) * 1000 + ms


def rfc(ms, extra="000000"):
    """OpenBitFun's RFC 3339 text: nine fraction digits, the last six from `extra`."""
    dt = datetime.fromtimestamp(ms // 1000, tz=timezone.utc)
    return dt.strftime("%Y-%m-%dT%H:%M:%S.") + "%03d%sZ" % (ms % 1000, extra)


def uid(kind, n):
    """A deterministic UUID: kind 1 sessions, 2 turns, 3 rounds."""
    return "%08x-%04x-4%03x-%04x-%012x" % (0x3b1f0000 + kind, n, n, 0x8000 + kind, (0x9e3779b97f4a * n + kind) % 2 ** 48)


def compact(value, sort=False):
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False, sort_keys=sort)


# --- Documents ---------------------------------------------------------------------------------------------------


def record(sid, turn, rnd, attempt, started, inp, cached, out, write=0, outcome="completed", known=True,
           requested="glm-4.6", answered=None, effective=None, reasoning=None, subagent=False, protocol="openai",
           version=1):
    """A ledger record with its request context (OpenBitFun 1.0.7+)."""
    ctx = dict(attemptId="%s:attempt:%d" % (rnd, attempt), attemptIndex=attempt, authentication="api_key",
               channel=dict(bindingFingerprint="0" * 64, modelConfigId="model-primary", name="Primary",
                            protocol=protocol),
               outcome=outcome, roundId=rnd, startedAt=started, usageKnown=known, version=version)
    if requested is not None:
        ctx["requestedModel"] = requested
    if answered is not None:
        ctx["responseModel"] = answered
    details = dict(cachedContentTokenCount=cached, openbitfunModelRequest=ctx)
    if write:
        details["cacheCreationTokenCount"] = write
    if reasoning is not None:
        details["reasoningTokenCount"] = reasoning
    value = dict(cache_write_tokens=write, cached_tokens=cached, cached_tokens_available=True, input_tokens=inp,
                 is_subagent=subagent, model_config_id="model-primary", output_tokens=out, session_id=sid,
                 timestamp=started, token_details=details, total_tokens=inp + out, turn_id=turn)
    model = requested if effective is None else effective
    if model:
        value["effective_model_name"] = model
    return value


def legacy(sid, stamp, inp, out, model, turn=""):
    """A record without request context (OpenBitFun 1.0.6 and earlier, and the image-analysis tool)."""
    return dict(cache_write_tokens=0, cached_tokens=0, effective_model_name=model, input_tokens=inp, is_subagent=False,
                model_config_id="model-primary", output_tokens=out, session_id=sid, timestamp=stamp,
                token_details={}, total_tokens=inp + out, turn_id=turn)


def ledger(records, projection=False):
    return compact(dict(records=records) if projection else dict(records=records, version=1), sort=True)


def round_doc(rid, tid, index, start, timing=None, duration=None, attempts=1, status="completed"):
    value = dict(id=rid, turnId=tid, roundIndex=index, timestamp=start,
                 textItems=[dict(id=rid, content=TEXT, isStreaming=status == "streaming", timestamp=start,
                                 isMarkdown=True, orderIndex=0, status=status)],
                 toolItems=[], thinkingItems=[], startTime=start)
    if duration is not None:
        value.update(endTime=start + duration, durationMs=duration)
    value.update(modelConfigId="model-primary", effectiveModelName="model")
    if timing is not None:
        ttft, visible, stream = timing
        value.update(firstChunkMs=visible, firstVisibleOutputMs=visible, streamDurationMs=stream, ttftMs=ttft)
    if attempts is not None:
        value["attemptCount"] = attempts
    value["status"] = status
    return value


def turn_doc(sid, tid, index, start, status, rounds, end=None):
    value = dict(schema_version=2, turnId=tid, turnIndex=index, sessionId=sid, timestamp=start, kind="user_dialog",
                 agentType="Standard", userMessage=dict(id=tid + "-user", content=TEXT, timestamp=start),
                 modelRounds=rounds, startTime=start)
    if end is not None:
        value.update(endTime=end, durationMs=end - start)
    value["status"] = status
    return compact(value)


def metadata(sid, workspace, turn, index, status, active, end=None, finished=None, usage=None, kind="standard",
             relationship=None):
    """`usage`: (inputTokens, outputTokens, timestamp) of currentContextUsage, for `turn`."""
    value = dict(schema_version=2, sessionId=sid, sessionName=TEXT, agentType="Standard", sessionKind=kind,
                 createdAt=DAY - 86_400_000, lastActiveAt=active)
    if finished is not None:
        value["lastFinishedAt"] = finished
    last = dict(turnId=turn, turnIndex=index, status=status)
    if end is not None:
        last["endTime"] = end
    last["recoveryPending"] = False
    value.update(lastTurn=last, turnCount=index + 1, status="active", tags=[])
    if usage is not None:
        inp, out, stamp = usage
        value["currentContextUsage"] = dict(turnId=turn, inputTokens=inp, outputTokens=out, totalTokens=inp + out,
                                            timestamp=stamp, source="model_request")
    if relationship is not None:
        value["relationship"] = relationship
    if workspace is not None:
        value.update(workspacePath=workspace, projectWorkspacePath=workspace, workspaceHostname="localhost")
    return compact(value)


# --- Expectations ------------------------------------------------------------------------------------------------


def key_of(value):
    ctx = value.get("token_details", {}).get("openbitfunModelRequest")
    if isinstance(ctx, dict) and ctx.get("version") == 1:
        return "openbitfun:" + ctx["attemptId"]
    return "openbitfun:%s@%s" % (value["session_id"], value["timestamp"])


def expect(value, agent, start, end, first, inp, cached, out, model, write=0, reasoning=0):
    return dict(key=key_of(value), agentId=agent, startMs=start, endMs=end, firstMs=first, model=model, provider=None,
                final=True, fast=False, input=inp, cachedInput=cached, cacheWriteInput=write, cacheWrite1hInput=0,
                output=out, reasoning=reasoning)


def view(project, cwd, model, phase, since, last, responses, subagent=False, parent=None):
    return dict(project=project, cwdPath=cwd, model=model, isSubagent=subagent, parentId=parent, phase=phase,
                phaseSinceMs=since, inFlightStartMs=since if phase == "generating" else None, lastLineMs=last,
                responses=responses)


def day_totals(responses):
    """UTC day totals (METRICS 8): measured = final with a valid interval, its duration widened to 500 ms."""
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
        if r["startMs"] is not None and 0 <= r["endMs"] - r["startMs"] <= 15 * 60_000:
            for target in (row, model):
                target["measuredOutput"] += r["output"]
                target["measuredMs"] += max(500, r["endMs"] - r["startMs"])
        row["agents"].add(r["agentId"])
    for row in days.values():
        row["agents"] = len(row["agents"])
    return days


class Tree:
    """The files written, their modification times (ms) and sizes."""

    def __init__(self, root):
        self.root = root
        self.mtimes = {}
        self.sizes = {}

    def write(self, rel, text, mtime=OLD_MTIME):
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        data = text.encode("utf-8")
        path.write_bytes(data)
        self.mtimes[rel] = mtime
        self.sizes[rel] = len(data)

    def identity(self, rel):
        return [self.sizes[rel], self.mtimes[rel]]

    def finish(self):
        for rel, ms in self.mtimes.items():
            os.utime(self.root / rel, ns=(ms * 1_000_000, ms * 1_000_000))


# --- The fixture homes -------------------------------------------------------------------------------------------

K_AURORA, K_LEDGER, K_BOREALIS = "1fdd885ea3c45ab7bf35e7d7", "d5ceb884dea1fbd03a3edba7", "e93a836d42f442e8f2ff595d"
K_CASCADE, K_MOSAIC, K_VINTAGE = "30d97af87d3babfcfa3edba2", "ced303df033c9f4c21bce1c6", "fa7dece184f05463f9d0a41a"
K_UNKNOWN, K_SECOND, K_ZEPHYR = "89a4e1c0d4ae9d6b18758106", "1b7c5f997a70106ba5b327b1", "d6ad426bcbc44605a3407eb3"
AURORA, BOREALIS = "/Users/dev/projects/aurora", "/home/dev/projects/borealis"


def session(home, key, sid):
    return "%s/projects/%s/sessions/%s" % (home, key, sid)


def write_static(tree):
    """The automatic entry's ledger and home, the second home and the folder that is both; returns the scenarios."""
    (A, B, C, D, E, F, G, H, L, M, N, O, Q, U, V, Z) = (uid(1, n) for n in range(1, 17))
    sa, sb, sc, sd, se, sf = (session(OBF, K_AURORA, A), session(OBF, K_AURORA, B), session(OBF, K_LEDGER, C),
                              session(OBF, K_BOREALIS, D), session(OBF, K_BOREALIS, E), session(OBF, K_CASCADE, F))
    sg, sm, sn, so, sq, su, sv = (session(OBF, K_AURORA, G), session(OBF, K_MOSAIC, M), session(OBF, K_BOREALIS, N),
                                  session(OBF, K_AURORA, O), session(OBF, K_AURORA, Q), session(OBF, K_UNKNOWN, U),
                                  session(OBF, K_VINTAGE, V))
    sl = session(OBF, K_AURORA, L)
    turn = {name: uid(2, n) for n, name in enumerate(("A", "G", "B", "C", "D", "E", "F0", "F1", "M", "MX", "O", "Q",
                                                      "U", "V", "H", "L", "Z", "N"), start=1)}
    rnd = {name: uid(3, n) for n, name in enumerate(("A", "G1", "G2", "B1", "B2", "C", "D1", "D2", "D3", "E", "F0",
                                                     "F1", "F2", "F3", "M1", "M2", "O", "U", "V1", "V2", "H1", "H2",
                                                     "L", "Z", "tmp"), start=1)}

    # --- Ledger records (record file 2026-11-20, in the order OpenBitFun appends them) ---------------------------
    o1 = record(O, turn["O"], rnd["O"], 1, rfc(at(6, 0, 0), "418000"), 8000, 0, 200, answered="glm-4.6")
    a1 = record(A, turn["A"], rnd["A"], 1, rfc(at(10, 0, 3, 14), "762269"), 24818, 20412, 1590,
                answered="glm-4.6-0930")
    g1 = record(G, turn["G"], rnd["G1"], 1, rfc(at(10, 0, 8, 50)), 24818, 20412, 2714, reasoning=1124,
                requested="gemini-2.5-pro", subagent=True, protocol="gemini")
    g2 = record(G, turn["G"], rnd["G2"], 1, rfc(at(10, 0, 9, 900)), 25100, 24818, 300, reasoning=9999,
                requested="gemini-2.5-pro", subagent=True, protocol="gemini")
    f5 = record(F, turn["F0"], rnd["F0"], 1, rfc(at(11, 0, 0, 500)), 0, 0, 0, outcome="cancelled", known=False)
    f1 = record(F, turn["F1"], rnd["F1"], 1, rfc(at(11, 5, 0, 140)), 0, 0, 0, outcome="failed", known=False,
                answered="glm-4.6")
    f2 = record(F, turn["F1"], rnd["F1"], 2, rfc(at(11, 5, 2, 754)), 26119, 21541, 1801, answered="glm-4.6")
    f3 = record(F, turn["F1"], rnd["F2"], 1, rfc(at(11, 5, 8, 20)), 27000, 26000, 15, outcome="failed")
    f4 = record(F, turn["F1"], rnd["F2"], 2, rfc(at(11, 5, 10, 0)), 27100, 26000, 420, answered="glm-4.6")
    f6 = record(F, turn["F1"], rnd["F3"], 1, rfc(at(11, 5, 20, 10)), 27600, 27000, 60, outcome="cancelled")
    m1 = record(M, turn["MX"], rnd["M1"], 1, rfc(at(12, 0, 0), "000001"), 41000, 39000, 777, write=5000,
                requested="claude-opus-4-1", answered="claude-opus-4-1-20250805", protocol="anthropic")
    m2 = record(M, turn["MX"], rnd["M2"], 1, rfc(at(12, 0, 4)), 500, 800, 40, write=100, requested="claude-opus-4-1",
                answered="claude-opus-4-1-20250805", protocol="anthropic")
    blank_session = dict(record("   ", turn["M"], rnd["M2"], 2, rfc(at(12, 0, 4, 500)), 10, 0, 10))
    h1 = record(H, turn["H"], rnd["H1"], 1, rfc(at(13, 0, 0)), 3000, 0, 100, requested=None)
    hv2 = record(H, turn["H"], rnd["H2"], 1, "2026-11-20T13:00:10.5Z", 2500, 0, 90, effective="glm-4.5-air",
                 version=2)
    l1 = record(L, turn["L"], rnd["L"], 1, rfc(at(14, 0, 0)), 2000, 0, 50)
    no_stamp = dict(legacy(A, None, 700, 30, "glm-4.5"))
    u1 = record(U, turn["U"], rnd["U"], 1, rfc(at(15, 0, 0)), 5000, 4000, 120)
    v1 = record(V, turn["V"], rnd["V1"], 1, rfc(at(16, 0, 0)), 6800, 6000, 180)
    v2 = record(V, turn["V"], rnd["V2"], 1, rfc(at(16, 0, 10)), 7000, 6800, 210)
    bad_time = record(V, turn["V"], rnd["V2"], 2, "2026-11-20T16:30:00", 7100, 0, 20)
    bad_time["timestamp"] = "2026-11-20 16:30:00"
    e1 = record(E, turn["E"], rnd["E"], 1, "2026-11-20T23:00:05Z", 9000, 0, 300, requested=None,
                effective="qwen3-coder-plus")
    b1 = record(B, turn["B"], rnd["B1"], 1, rfc(at(23, 58, 0, 120)), 30000, 28000, 450, answered="glm-4.6")
    c1 = record(C, turn["C"], rnd["C"], 1, "2026-11-20T23:59:58.5Z", 28034, 20412, 1590, write=3216,
                requested="claude-sonnet-4-5", answered="claude-sonnet-4-5-20250929", protocol="anthropic")
    a2 = legacy(A, "2026-11-20T10:00:09.123456789Z", 1500, 80, "glm-4.5v", turn["A"])
    record_file = [o1, a1, 42, g1, g2, f5, f1, f2, f3, f4, f6, m1, m2, blank_session, h1, hv2, l1, no_stamp, u1, v1,
                   v2, bad_time, e1, b1, c1]
    b1_copy = dict(b1, output_tokens=999, total_tokens=30999)
    projection = [o1, a1, g1, g2, a2, f5, f1, f2, f3, f4, f6, m1, m2, h1, l1, u1, v1, v2, e1, b1_copy, c1]
    d1 = record(D, turn["D"], rnd["D1"], 1, rfc(at(0, 16, 0, 0, 1), "250000"), 24818, 20412, 1590,
                requested="deepseek-chat")
    d2 = record(D, turn["D"], rnd["D2"], 1, rfc(at(0, 20, 0, 0, 1), "250000"), 26119, 21541, 1801,
                requested="deepseek-chat", answered="   ")
    d3 = record(D, turn["D"], rnd["D3"], 1, rfc(at(0, 24, 0, 0, 1)), 27420, 22670, 2012, requested="deepseek-chat")
    q0 = legacy(Q, "2026-11-19T20:00:00Z", 500, 20, "glm-4.5")
    a0 = legacy(A, "2026-11-19T23:41:07.25Z", 1200, 150, "glm-4.5")
    stray = record(A, turn["A"], rnd["tmp"], 1, rfc(at(10, 30, 0)), 9999, 0, 9999)

    ma = LEDGER + "/model-attempts/"
    tree.write(ma + "2026-11-18.json", "[]", at(9, 0, 0, 0, -2))
    tree.write(LEDGER + "/2026-11-18.json", compact({"records": {"0": {}}}), at(9, 0, 0, 5, -2))
    tree.write(LEDGER + "/2026-11-19.json", ledger([q0, a0], projection=True), at(23, 41, 8, 0, -1))
    tree.write(ma + "2026-11-20.json", ledger(record_file), at(0, 0, 1, 200, 1))
    tree.write(LEDGER + "/2026-11-20.json", ledger(projection, projection=True), at(0, 0, 1, 205, 1))
    partial = ledger([d1, d2, d3])
    tree.write(ma + "2026-11-21.json", partial[:partial.index(compact(d3, sort=True)) + 60], at(0, 20, 4, 700, 1))
    tree.write(LEDGER + "/2026-11-21.json", ledger([d1, d2], projection=True), at(0, 20, 4, 650, 1))
    # Never read: temporary and lock files, names of another form, the running totals and the configuration.
    tree.write(LEDGER + "/.2026-11-20.json.4242.1795219201200000000.0.tmp", ledger([stray], projection=True))
    tree.write(LEDGER + "/2026-11-20.json.lock", "")
    tree.write(ma + "2026-11-20.json.lock", "")
    tree.write(ma + "2026-11-2.json", ledger([stray]))
    tree.write(USER + "/data/token_usage/model_stats.json", compact({"glm-4.6": {"input_tokens": 1}}))
    tree.write(USER + "/config/app.json", compact({"ai": {"models": [{"id": "model-primary", "api_key": "never-read"}]}}))

    # --- Session folders of the automatic home ------------------------------------------------------------------
    def folder(path, meta, turns, mtime):
        tree.write(path + "/metadata.json", meta, mtime)
        for name, text in turns:
            tree.write(path + "/turns/" + name, text, mtime - 1)

    folder(sa, metadata(A, AURORA, turn["A"], 0, "completed", at(10, 0, 12), at(10, 0, 12), at(10, 0, 12),
                        (24818, 1590, at(10, 0, 7, 640))),
           [("turn-0000.json", turn_doc(A, turn["A"], 0, at(10, 0, 2, 900), "completed", [
               round_doc(rnd["A"], turn["A"], 0, at(10, 0, 3, 14), (604, 600, 4613), 4621)], at(10, 0, 12)))],
           at(10, 0, 12, 1))
    tree.write(OBF + "/projects/%s/sessions/index.json" % K_AURORA, compact({"schema_version": 2, "sessions": []}))
    folder(sg, metadata(G, AURORA, turn["G"], 0, "completed", at(10, 0, 11), at(10, 0, 11), at(10, 0, 11),
                        (25100, 300, at(10, 0, 10, 860)), kind="subagent",
                        relationship=dict(kind="subagent", parentSessionId=A, parentDialogTurnId=turn["A"],
                                          parentToolCallId="call_1", subagentType="Explore")),
           [("turn-0000.json", turn_doc(G, turn["G"], 0, at(10, 0, 8), "completed", [
               round_doc(rnd["G1"], turn["G"], 0, at(10, 0, 8, 50), (600, 600, 1704), 1709),
               round_doc(rnd["G2"], turn["G"], 1, at(10, 0, 9, 900), (700, 650, 900), 955)], at(10, 0, 11)))],
           at(10, 0, 11, 1))
    folder(sb, metadata(B, AURORA, turn["B"], 0, "inprogress", at(23, 58, 3, 200), finished=at(23, 50),
                        usage=(30000, 450, at(23, 58, 3, 200))),
           [("turn-0000.json", turn_doc(B, turn["B"], 0, at(23, 58), "inprogress", [
               round_doc(rnd["B1"], turn["B"], 0, at(23, 58, 0, 120), (812, 790, 3050), 3080),
               round_doc(rnd["B2"], turn["B"], 1, at(23, 58, 4), status="streaming")]))],
           at(23, 58, 4, 1))
    folder(so, metadata(O, AURORA, turn["O"], 0, "completed", at(6, 0, 3), at(6, 0, 3), at(6, 0, 3),
                        (8000, 200, at(6, 0, 2, 5))),
           [("turn-0000.json", turn_doc(O, turn["O"], 0, at(5, 59, 59), "completed", [
               round_doc(rnd["O"], turn["O"], 0, at(6, 0, 0), (500, 500, 2000), 2000)], at(6, 0, 3)))],
           at(6, 0, 3, 1))
    folder(sq, metadata(Q, AURORA, turn["Q"], 0, "completed", at(20, 0, 1, 0, -1), at(20, 0, 1, 0, -1),
                        at(20, 0, 1, 0, -1)),
           [("turn-0000.json", turn_doc(Q, turn["Q"], 0, at(19, 59, 0, 0, -1), "completed", [],
                                        at(20, 0, 1, 0, -1)))],
           at(20, 0, 1, 1, -1))
    # A copy of aurora's folder under another name: its sessionId is not the folder name, so it is no session.
    folder(sl, metadata(A, AURORA, turn["A"], 0, "completed", at(10, 0, 12), at(10, 0, 12), at(10, 0, 12)),
           [], at(14, 0, 1))
    folder(sc, metadata(C, "C:\\Users\\dev\\work\\ledger", turn["C"], 0, "inprogress", at(0, 0, 1, 155, 1),
                        usage=(28034, 1590, at(0, 0, 1, 155, 1))),
           [("turn-0000.json", turn_doc(C, turn["C"], 0, at(23, 59, 50), "inprogress", [
               round_doc(rnd["C"], turn["C"], 0, at(23, 59, 58, 500), (1500, 1450, 2600), 2650)]))],
           at(0, 0, 1, 160, 1))
    folder(sd, metadata(D, BOREALIS, turn["D"], 1, "inprogress", at(0, 20, 4, 620, 1), finished=at(0, 13, 0, 0, 1),
                        usage=(26119, 1801, at(0, 20, 4, 620, 1))),
           [("turn-0001.json", turn_doc(D, turn["D"], 1, at(0, 14, 0, 0, 1), "inprogress", []))],
           at(0, 20, 4, 630, 1))
    folder(se, metadata(E, BOREALIS, turn["E"], 0, "inprogress", at(23, 0), usage=(9000, 300, at(23, 0, 1))),
           [("turn-0000.json", turn_doc(E, turn["E"], 0, at(23, 0), "inprogress", []))], at(23, 0, 1, 10))
    folder(sn, metadata(N, BOREALIS, turn["N"], 0, "inprogress", at(0, 29, 30, 0, 1)),
           [("turn-0000.json", turn_doc(N, turn["N"], 0, at(0, 29, 30, 0, 1), "inprogress", []))],
           at(0, 29, 31, 0, 1))
    folder(sf, metadata(F, "/Users/dev/projects/cascade", turn["F1"], 1, "cancelled", at(11, 5, 30), at(11, 5, 30),
                        at(11, 5, 30), (27600, 60, at(11, 5, 28))),
           [("turn-0000.json", turn_doc(F, turn["F0"], 0, at(11, 0), "cancelled", [], at(11, 0, 2, 100))),
            ("turn-0001.json", turn_doc(F, turn["F1"], 1, at(11, 5), "cancelled", [
                round_doc(rnd["F1"], turn["F1"], 0, at(11, 5, 0, 100), (606, 600, 4614), 7237, attempts=2),
                round_doc(rnd["F2"], turn["F1"], 1, at(11, 5, 8), (900, 880, 2000), 4100, attempts=2),
                round_doc(rnd["F3"], turn["F1"], 2, at(11, 5, 20), None, 9000, status="cancelled")],
                at(11, 5, 30)))],
           at(11, 5, 30, 1))

    def mosaic(timing, second=None):
        rounds = [round_doc(rnd["M1"], turn["MX"], 0, at(12, 0, 0), timing, timing[2] + 10)]
        if second is not None:
            rounds.append(round_doc(rnd["M2"], turn["MX"], 1, at(12, 0, 4), second, 410))
        return turn_doc(M, turn["MX"], 10000, at(11, 59, 59), "completed", rounds, at(12, 0, 5))

    # The turn is searched from the highest index down: turn-10001 does not parse, turn-10000 has it; turn-9999,
    # turn-0002 and turn-12 (too few digits) hold older copies that are never used.
    folder(sm, metadata(M, "/Users/dev/projects/mosaic", turn["MX"], 10000, "completed", at(12, 0, 5), at(12, 0, 5),
                        at(12, 0, 5), (500, 40, at(12, 0, 4, 405))),
           [("turn-0000.json", turn_doc(M, uid(2, 90), 0, at(9, 0), "completed", [], at(9, 1))),
            ("turn-0001.json", turn_doc(M, uid(2, 91), 1, at(9, 10), "completed", [], at(9, 11))),
            ("turn-0002.json", mosaic((200, 190, 600))),
            ("turn-0003.json", turn_doc(M, uid(2, 93), 3, at(9, 30), "completed", [], at(9, 31))),
            ("turn-9999.json", mosaic((100, 90, 500))),
            ("turn-10000.json", mosaic((700, 690, 3000), (300, 300, 400))),
            ("turn-10001.json", '{"schema_version":2,"turnId":"' + turn["MX"]),
            ("turn-12.json", mosaic((300, 290, 700), (300, 300, 400)))],
           at(12, 0, 5, 1))
    tree.write(su + "/metadata.json", '{"schema_version":2,"sessionId":"%s","lastTurn":{"turnId":' % U, at(15, 0, 2))
    tree.write(su + "/turns/turn-0000.json", turn_doc(U, turn["U"], 0, at(14, 59, 59), "completed", [
        round_doc(rnd["U"], turn["U"], 0, at(15, 0, 0), (450, 440, 1500), 1515)], at(15, 0, 2)), at(15, 0, 2))
    folder(sv, metadata(V, "/Users/dev/projects/vintage", turn["V"], 0, "completed", at(16, 0, 15), at(16, 0, 15),
                        at(16, 0, 15), (7000, 210, at(16, 0, 14)),
                        relationship=dict(kind="subagent", parentSessionId=V)),
           [("turn-0000.json", turn_doc(V, turn["V"], 0, at(15, 59, 58), "completed", [
               round_doc(rnd["V1"], turn["V"], 0, at(16, 0, 0), None, 9000),
               round_doc(rnd["V2"], turn["V"], 1, at(16, 0, 10), None, 4000)], at(16, 0, 15)))],
           at(16, 0, 15, 1))

    # --- The second home and the folder that is both ------------------------------------------------------------
    s2a, s2h = session(SECOND, K_SECOND, A), session(SECOND, K_SECOND, H)
    folder(s2a, metadata(A, "/Users/dev/elsewhere/aurora-copy", turn["A"], 0, "completed", at(10, 0, 12)), [],
           at(10, 0, 12, 1))
    folder(s2h, metadata(H, "/Users/dev/projects/harbor", turn["H"], 0, "completed", at(13, 0, 12), at(13, 0, 12),
                         at(13, 0, 12)),
           [("turn-0000.json", turn_doc(H, turn["H"], 0, at(12, 59, 59), "completed", [
               round_doc(rnd["H1"], turn["H"], 0, at(13, 0, 0), (1000, 950, 1800), 1900)], at(13, 0, 12)))],
           at(13, 0, 12, 1))
    z1 = record(Z, turn["Z"], rnd["Z"], 1, rfc(at(17, 0, 0)), 6000, 5000, 300, requested="kimi-k2")
    tree.write(BOTH_LEDGER + "/model-attempts/2026-11-20.json", ledger([a1, z1]), at(17, 0, 3, 5))
    sz = session(BOTH, K_ZEPHYR, Z)
    folder(sz, metadata(Z, "/Users/dev/projects/zephyr", turn["Z"], 0, "completed", at(17, 0, 3), at(17, 0, 3),
                        at(17, 0, 3), (6000, 300, at(17, 0, 2, 525))),
           [("turn-0000.json", turn_doc(Z, turn["Z"], 0, at(16, 59, 59), "completed", [
               round_doc(rnd["Z"], turn["Z"], 0, at(17, 0, 0), (520, 500, 2500), 2530)], at(17, 0, 3)))],
           at(17, 0, 3, 1))

    # --- Expected responses (METRICS 4.21 Timing, by hand) -------------------------------------------------------
    hid, lid = LEDGER + "#" + H, LEDGER + "#" + L
    r = dict(
        q0=expect(q0, sq, None, at(20, 0, 0, 0, -1), None, 500, 0, 20, "glm-4.5"),
        a0=expect(a0, sa, None, at(23, 41, 7, 250, -1), None, 1200, 0, 150, "glm-4.5"),
        # exact: first = start + ttft; end = start + ttft - firstVisibleOutputMs + streamDurationMs
        o1=expect(o1, so, at(6, 0, 0), at(6, 0, 2), at(6, 0, 0, 500), 8000, 0, 200, "glm-4.6"),
        a1=expect(a1, sa, at(10, 0, 3, 14), at(10, 0, 7, 631), at(10, 0, 3, 618), 24818, 20412, 1590, "glm-4.6-0930"),
        g1=expect(g1, sg, at(10, 0, 8, 50), at(10, 0, 9, 754), at(10, 0, 8, 650), 24818, 20412, 2714,
                  "gemini-2.5-pro", reasoning=1124),
        g2=expect(g2, sg, at(10, 0, 9, 900), at(10, 0, 10, 850), at(10, 0, 10, 600), 25100, 24818, 300,
                  "gemini-2.5-pro", reasoning=300),
        f2=expect(f2, sf, at(11, 5, 2, 754), at(11, 5, 7, 374), at(11, 5, 3, 360), 26119, 21541, 1801, "glm-4.6"),
        f3=expect(f3, sf, None, at(11, 5, 8, 20), None, 27000, 26000, 15, "glm-4.6"),
        f4=expect(f4, sf, at(11, 5, 10), at(11, 5, 12, 20), at(11, 5, 10, 900), 27100, 26000, 420, "glm-4.6"),
        f6=expect(f6, sf, None, at(11, 5, 20, 10), None, 27600, 27000, 60, "glm-4.6"),
        m1=expect(m1, sm, at(12, 0, 0), at(12, 0, 3, 10), at(12, 0, 0, 700), 41000, 39000, 777,
                  "claude-opus-4-1-20250805", write=2000),
        m2=expect(m2, sm, at(12, 0, 4), at(12, 0, 4, 400), at(12, 0, 4, 300), 500, 500, 40,
                  "claude-opus-4-1-20250805"),
        h1=expect(h1, hid, None, at(13, 0, 0), None, 3000, 0, 100, None),
        hv2=expect(hv2, hid, None, at(13, 0, 10, 500), None, 2500, 0, 90, "glm-4.5-air"),
        l1=expect(l1, lid, None, at(14, 0, 0), None, 2000, 0, 50, "glm-4.6"),
        u1=expect(u1, su, at(15, 0, 0), at(15, 0, 1, 510), at(15, 0, 0, 450), 5000, 4000, 120, "glm-4.6"),
        v1=expect(v1, sv, None, at(16, 0, 0), None, 6800, 6000, 180, "glm-4.6"),
        # usage time: the currentContextUsage timestamp, no first token
        v2=expect(v2, sv, at(16, 0, 10), at(16, 0, 14), None, 7000, 6800, 210, "glm-4.6"),
        e1=expect(e1, se, None, at(23, 0, 5), None, 9000, 0, 300, "qwen3-coder-plus"),
        b1=expect(b1, sb, at(23, 58, 0, 120), at(23, 58, 3, 192), at(23, 58, 0, 932), 30000, 28000, 450, "glm-4.6"),
        c1=expect(c1, sc, at(23, 59, 58, 500), at(0, 0, 1, 150, 1), at(0, 0, 0, 0, 1), 28034, 20412, 1590,
                  "claude-sonnet-4-5-20250929", write=3216),
        a2=expect(a2, sa, None, at(10, 0, 9, 123), None, 1500, 0, 80, "glm-4.5v"),
        d1=expect(d1, sd, None, at(0, 16, 0, 0, 1), None, 24818, 20412, 1590, "deepseek-chat"),
        d2=expect(d2, sd, at(0, 20, 0, 0, 1), at(0, 20, 4, 620, 1), None, 26119, 21541, 1801, "deepseek-chat"),
    )
    agents = {
        sq: view("aurora", AURORA, "glm-4.5", "idle", at(20, 0, 1, 0, -1), at(20, 0, 1, 0, -1), [r["q0"]]),
        sa: view("aurora", AURORA, "glm-4.5v", "idle", at(10, 0, 12), at(10, 0, 12), [r["a0"], r["a1"], r["a2"]]),
        so: view("aurora", AURORA, "glm-4.6", "idle", at(6, 0, 3), at(6, 0, 3), [r["o1"]]),
        sg: view("aurora", AURORA, "gemini-2.5-pro", "idle", at(10, 0, 11), at(10, 0, 11), [r["g1"], r["g2"]],
                 subagent=True, parent=sa),
        sf: view("cascade", "/Users/dev/projects/cascade", "glm-4.6", "idle", at(11, 5, 30), at(11, 5, 30),
                 [r["f2"], r["f3"], r["f4"], r["f6"]]),
        sm: view("mosaic", "/Users/dev/projects/mosaic", "claude-opus-4-1-20250805", "idle", at(12, 0, 5),
                 at(12, 0, 5), [r["m1"], r["m2"]]),
        hid: view(H, None, "glm-4.5-air", "idle", None, at(13, 0, 10, 500), [r["h1"], r["hv2"]]),
        lid: view(L, None, "glm-4.6", "idle", None, at(14, 0, 0), [r["l1"]]),
        su: view(U, None, "glm-4.6", "idle", None, at(15, 0, 1, 510), [r["u1"]]),
        sv: view("vintage", "/Users/dev/projects/vintage", "glm-4.6", "idle", at(16, 0, 15), at(16, 0, 15),
                 [r["v1"], r["v2"]], subagent=True),
        se: view("borealis", BOREALIS, "qwen3-coder-plus", "generating", at(23, 0, 1), at(23, 0, 5), [r["e1"]]),
        sb: view("aurora", AURORA, "glm-4.6", "generating", at(23, 58, 4), at(23, 58, 4), [r["b1"]]),
        sc: view("ledger", "C:\\Users\\dev\\work\\ledger", "claude-sonnet-4-5-20250929", "tools", at(0, 0, 1, 150, 1),
                 at(0, 0, 1, 155, 1), [r["c1"]]),
        sd: view("borealis", BOREALIS, "deepseek-chat", "generating", at(0, 20, 4, 620, 1), at(0, 20, 4, 620, 1),
                 [r["d1"], r["d2"]]),
    }
    keys20 = [r[k]["key"] for k in ("o1", "a1", "g1", "g2", "f2", "f3", "f4", "f6", "m1", "m2", "h1", "hv2", "l1",
                                    "u1", "v1", "v2", "e1", "b1", "c1", "a2")]
    named20 = [sa, sg, sf, sm, su, sv, se, sb, sc, so]

    def contribution(files, sessions, keys):
        return dict(files={rel: tree.identity(rel) for rel in files},
                    sessions={s + "/metadata.json": tree.identity(s + "/metadata.json") for s in sessions}, keys=keys)

    contributions = {
        LEDGER + "#2026-11-18": contribution([ma + "2026-11-18.json", LEDGER + "/2026-11-18.json"], [], []),
        LEDGER + "#2026-11-19": contribution([LEDGER + "/2026-11-19.json"], [sq, sa], [r["q0"]["key"], r["a0"]["key"]]),
        LEDGER + "#2026-11-20": contribution([ma + "2026-11-20.json", LEDGER + "/2026-11-20.json"], named20, keys20),
        LEDGER + "#2026-11-21": contribution([ma + "2026-11-21.json", LEDGER + "/2026-11-21.json"], [sd],
                                             [r["d1"]["key"], r["d2"]["key"]]),
    }
    unreadable = [ma + "2026-11-18.json", LEDGER + "/2026-11-18.json", ma + "2026-11-21.json"]
    history = dict(locations=["@auto"], home=HOME, ledgers=[LEDGER], homes=[OBF], malformed={LEDGER: 4},
                   unreadable=unreadable, agents=agents, contributions=contributions,
                   history=day_totals([x for v in agents.values() for x in v["responses"]]))

    # The startup read of 2026-11-20 (a day that starts at 08:00 UTC; window from 07:45) at 2026-11-21 00:30 UTC:
    # the files of 11-20 and 11-21; O's record is read (O is tracked) but ends before the window; N is tracked by
    # its metadata.json alone; D1 waits (its turn runs, it started within 15 minutes); Q is not read.
    startup_agents = {k: v for k, v in agents.items() if k != sq}
    startup_agents[sa] = dict(agents[sa], responses=[r["a1"], r["a2"]])
    startup_agents[so] = dict(agents[so], model=None, responses=[])
    startup_agents[sd] = dict(agents[sd], responses=[r["d2"]])
    startup_agents[sn] = view("borealis", BOREALIS, None, "generating", at(0, 29, 30, 0, 1), at(0, 29, 30, 0, 1), [])
    startup = dict(locations=["@auto"], home=HOME, todayStartMs=at(8, 0), nowMs=at(0, 30, 0, 0, 1),
                   ledgers=[LEDGER], homes=[OBF], malformed={LEDGER: 4}, unreadable=[ma + "2026-11-21.json"],
                   agents=startup_agents, waiting=[r["d1"]["key"]], detected=True, sessionCount=10)

    # Several locations: the token_usage folder names the automatic ledger again (read once); the second home has
    # H's folder (H1 timed exactly) and a copy of aurora (the first home keeps it); `both` adds a ledger with a copy
    # of A1 (skipped: the automatic ledger owns it) and Z1, whose session is in `both`'s own projects folder.
    s2 = s2h
    h1x = expect(h1, s2, at(13, 0, 0), at(13, 0, 1, 850), at(13, 0, 1, 0), 3000, 0, 100, None)
    hv2x = dict(r["hv2"], agentId=s2)
    z1x = expect(z1, sz, at(17, 0, 0), at(17, 0, 2, 520), at(17, 0, 0, 520), 6000, 5000, 300, "kimi-k2")
    many_agents = {k: v for k, v in agents.items() if k != hid}
    many_agents[s2] = view("harbor", "/Users/dev/projects/harbor", "glm-4.5-air", "idle", at(13, 0, 12),
                           at(13, 0, 12), [h1x, hv2x])
    many_agents[sz] = view("zephyr", "/Users/dev/projects/zephyr", "kimi-k2", "idle", at(17, 0, 3), at(17, 0, 3),
                           [z1x])
    many_contributions = dict(contributions)
    many_contributions[LEDGER + "#2026-11-20"] = contribution([ma + "2026-11-20.json", LEDGER + "/2026-11-20.json"],
                                                              named20 + [s2h], keys20)
    many_contributions[BOTH_LEDGER + "#2026-11-20"] = contribution([BOTH_LEDGER + "/model-attempts/2026-11-20.json"],
                                                                   [sa, sz], [z1x["key"]])
    many = dict(locations=["@auto", SECOND, BOTH, USER + "/data/token_usage"], home=HOME,
                ledgers=[LEDGER, BOTH_LEDGER], homes=[OBF, SECOND, BOTH], malformed={LEDGER: 4, BOTH_LEDGER: 0},
                unreadable=unreadable, agents=many_agents, contributions=many_contributions,
                history=day_totals([x for v in many_agents.values() for x in v["responses"]]))

    resolve = {
        USER: dict(ledger=LEDGER, home=None),
        USER + "/data/token_usage": dict(ledger=LEDGER, home=None),
        LEDGER: dict(ledger=None, home=None),
        OBF: dict(ledger=None, home=OBF),
        BOTH: dict(ledger=BOTH_LEDGER, home=BOTH),
        SECOND: dict(ledger=None, home=SECOND),
        HOME: dict(ledger=None, home=None),
        "openbitfun/missing": dict(ledger=None, home=None),
    }
    return dict(resolve=resolve, scenarios=dict(history=history, startup=startup, locations=many))


def automatic_cases():
    def posix(user, obf_home):
        return dict(ledger=user + "/data/token_usage/records", openbitfunHome=obf_home)

    def windows(user, obf_home):
        return dict(ledger=user + "\\data\\token_usage\\records", openbitfunHome=obf_home)

    mac = posix("/Users/dev/Library/Application Support/openbitfun", "/Users/dev/.openbitfun")
    linux = posix("/home/dev/.config/openbitfun", "/home/dev/.openbitfun")
    return [
        dict(platform="macos", env={}, home="/Users/dev", **mac),
        dict(platform="macos", env={"XDG_CONFIG_HOME": "/Users/dev/.cfg"}, home="/Users/dev", **mac),
        dict(platform="linux", env={}, home="/home/dev", **linux),
        dict(platform="linux", env={"XDG_CONFIG_HOME": "/home/dev/.cfg"}, home="/home/dev",
             **posix("/home/dev/.cfg/openbitfun", "/home/dev/.openbitfun")),
        dict(platform="linux", env={"XDG_CONFIG_HOME": "cfg"}, home="/home/dev", **linux),
        dict(platform="linux", env={"OPENBITFUN_USER_ROOT": "/srv/obf", "OPENBITFUN_HOME": "/srv/obf-home"},
             home="/home/dev", **posix("/srv/obf", "/srv/obf-home")),
        dict(platform="linux", env={"OPENBITFUN_USER_ROOT": " \t", "OPENBITFUN_HOME": ""}, home="/home/dev", **linux),
        dict(platform="linux", env={"OPENBITFUN_USER_ROOT": "obf-root"}, home="/home/dev",
             **posix("obf-root", "/home/dev/.openbitfun")),
        dict(platform="windows", env={"APPDATA": "C:\\Users\\dev\\AppData\\Roaming"}, home="C:\\Users\\dev",
             **windows("C:\\Users\\dev\\AppData\\Roaming\\openbitfun", "C:\\Users\\dev\\.openbitfun")),
        dict(platform="windows", env={"APPDATA": "C:\\Users\\dev\\AppData\\Roaming", "OPENBITFUN_HOME": "D:\\obf",
                                      "OPENBITFUN_USER_ROOT": "D:\\obf-data", "XDG_CONFIG_HOME": "/x"},
             home="C:\\Users\\dev", **windows("D:\\obf-data", "D:\\obf")),
    ]


# --- The live sequence (METRICS 4.21 Updates) --------------------------------------------------------------------


def live_sequence():
    """Steps in a scratch folder: two command-line sessions whose responses are timed by their usage time while
    their turns run, wait, or are untimed, and get exact timing when the turns end."""
    L1, L2, L3, L5, L6 = uid(1, 41), uid(1, 42), uid(1, 43), uid(1, 45), uid(1, 46)
    T1, T2, T3, T5, T6 = uid(2, 41), uid(2, 42), uid(2, 43), uid(2, 45), uid(2, 46)
    ra, rb, rc, ry, rz, rw = (uid(3, n) for n in range(41, 47))
    rv, rold1, rold2 = uid(3, 47), uid(3, 48), uid(3, 50)
    key = "e3b0c44298fc1c149afbf4c8"
    s1, s2 = "home/projects/%s/sessions/%s" % (key, L1), "home/projects/%s/sessions/%s" % (key, L2)
    s3, s6 = "home/projects/%s/sessions/%s" % (key, L3), "home/projects/%s/sessions/%s" % (key, L6)
    L7, L8, L9, T7, rl = uid(1, 47), uid(1, 48), uid(1, 49), uid(2, 47), uid(3, 51)
    s7 = "late/projects/%s/sessions/%s" % (key, L7)
    s8 = "late/projects/%s/sessions/%s" % (key, L8)
    late = "late/data/token_usage/records/model-attempts/"
    records = "user/data/token_usage/records/"
    live = "/home/dev/projects/live"

    def at1(h, m, s=0, ms=0):
        return at(h, m, s, ms, 1)

    Ra = record(L1, T1, ra, 1, rfc(at1(14, 5, 0, 100), "123456"), 24818, 20412, 1590, requested="deepseek-chat")
    Rb = record(L1, T1, rb, 1, rfc(at1(14, 10, 30)), 26119, 21541, 1801, requested="deepseek-chat")
    Rc = record(L1, T1, rc, 1, rfc(at1(14, 11, 0)), 27420, 22670, 2012, requested="deepseek-chat")
    Ry = record(L2, T2, ry, 1, rfc(at1(13, 40, 0)), 20000, 18000, 900, requested="deepseek-chat")
    Rz = record(L2, T2, rz, 1, rfc(at1(14, 8, 0)), 26119, 21541, 1801, requested="deepseek-chat")
    Rw = record(L2, T2, rw, 1, rfc(at1(14, 11, 30)), 28721, 23799, 2223, requested="deepseek-chat")
    Rv = record(L3, T3, rv, 1, rfc(at1(14, 16)), 30000, 25000, 2400, requested="deepseek-chat")
    Rold1 = record(L5, T5, rold1, 1, rfc(at(20, 0)), 1000, 0, 100, requested="deepseek-chat")
    Rold2 = record(L5, T5, rold2, 1, rfc(at(21, 0)), 1100, 0, 110, requested="deepseek-chat")
    Rl = record(L7, T7, rl, 1, rfc(at1(14, 40)), 5000, 0, 500, requested="deepseek-chat")
    Rold3 = record(L9, uid(2, 49), uid(3, 52), 1, rfc(at(10, 0)), 900, 0, 90, requested="deepseek-chat")

    def out(value, agent, start, end, first, inp, cached, output):
        return expect(value, agent, start, end, first, inp, cached, output, "deepseek-chat")

    def write(rel, text, mtime):
        return dict(write=rel, text=text, mtime=mtime)

    def cli_turn(sid, tid, start, status, rounds, end=None):
        return turn_doc(sid, tid, 0, start, status, rounds, end)

    def rounds_l1(timings):
        return [round_doc(rid, T1, n, at1(14, 12, 30), timing, 0) for n, (rid, timing) in enumerate(zip((ra, rb, rc),
                                                                                                        timings))]

    def state(phase, since, last):
        return dict(phase=phase, phaseSinceMs=since, lastLineMs=last)

    steps = [
        # Before the startup window: an older ledger file and a finished session, neither read at startup.
        write(records + "model-attempts/2026-11-20.json", ledger([Rold1]), at(20, 0, 5)),
        write(s6 + "/turns/turn-0000.json", cli_turn(L6, T6, at(18, 59), "completed", [], at(19, 0)), at(19, 0, 2)),
        write(s6 + "/metadata.json", metadata(L6, live, T6, 0, "completed", at(19, 0), at(19, 0), at(19, 0)),
              at(19, 0, 5)),
        write(records + "model-attempts/2026-11-21.json", ledger([Ry, Ra, Rz]), at1(14, 8, 4, 605)),
        write(records + "2026-11-21.json", ledger([Ry, Ra, Rz], projection=True), at1(14, 8, 4, 610)),
        write(s1 + "/turns/turn-0000.json", cli_turn(L1, T1, at1(14, 5), "inprogress", []), at1(14, 5, 0, 5)),
        write(s1 + "/metadata.json", metadata(L1, live, T1, 0, "inprogress", at1(14, 5, 4, 725),
                                              usage=(24818, 1590, at1(14, 5, 4, 725))), at1(14, 5, 4, 730)),
        write(s2 + "/turns/turn-0000.json", cli_turn(L2, T2, at1(13, 39, 58), "inprogress", []), at1(13, 39, 58, 5)),
        write(s2 + "/metadata.json", metadata(L2, live, T2, 0, "inprogress", at1(14, 8, 4, 610),
                                              usage=(26119, 1801, at1(14, 8, 4, 610))), at1(14, 8, 4, 615)),
        # Startup: Ry started over 15 minutes ago and its usage was overwritten (untimed); Ra and Rz have their
        # usage time; both sessions generate from their latest usage time.
        dict(read="startup", nowMs=at1(14, 10), emitted=[
            out(Ry, s2, None, at1(13, 40), None, 20000, 18000, 900),
            out(Ra, s1, at1(14, 5, 0, 100), at1(14, 5, 4, 725), None, 24818, 20412, 1590),
            out(Rz, s2, at1(14, 8), at1(14, 8, 4, 610), None, 26119, 21541, 1801)],
             agents={s1: state("generating", at1(14, 5, 4, 725), at1(14, 5, 4, 725)),
                     s2: state("generating", at1(14, 8, 4, 610), at1(14, 8, 4, 610))}),
        write(records + "model-attempts/2026-11-21.json", ledger([Ry, Ra, Rz, Rb, Rc, Rw]), at1(14, 11, 35)),
        write(records + "2026-11-21.json", ledger([Ry, Ra, Rz, Rb, Rc, Rw], projection=True), at1(14, 11, 35, 5)),
        write(s1 + "/metadata.json", metadata(L1, live, T1, 0, "inprogress", at1(14, 11, 4, 850),
                                              usage=(27420, 2012, at1(14, 11, 4, 850))), at1(14, 11, 4, 855)),
        # Rc has its usage time; Rb's was overwritten by Rc's and Rw's is not stored yet: both wait. Ra keeps its
        # usage time (an emitted response changes only to exact timing).
        dict(read="cycle", nowMs=at1(14, 12), emitted=[
            out(Rc, s1, at1(14, 11), at1(14, 11, 4, 850), None, 27420, 22670, 2012)],
             agents={s1: state("generating", at1(14, 11, 4, 850), at1(14, 11, 4, 850)),
                     s2: state("generating", at1(14, 8, 4, 610), at1(14, 8, 4, 610))}),
        write(s1 + "/turns/turn-0000.json", cli_turn(L1, T1, at1(14, 5), "completed", rounds_l1(
            [(604, 600, 4613), (605, 600, 4614), (601, 600, 4612)]), at1(14, 12, 30)), at1(14, 12, 30, 2)),
        write(s1 + "/metadata.json", metadata(L1, live, T1, 0, "completed", at1(14, 12, 30), at1(14, 12, 30),
                                              at1(14, 12, 30), (27420, 2012, at1(14, 11, 4, 850))),
              at1(14, 12, 30, 5)),
        # L1's turn ends with its rounds' timing: Ra and Rc are emitted again with exact timing, Rb for the first time.
        dict(read="cycle", nowMs=at1(14, 13), emitted=[
            out(Ra, s1, at1(14, 5, 0, 100), at1(14, 5, 4, 717), at1(14, 5, 0, 704), 24818, 20412, 1590),
            out(Rb, s1, at1(14, 10, 30), at1(14, 10, 34, 619), at1(14, 10, 30, 605), 26119, 21541, 1801),
            out(Rc, s1, at1(14, 11), at1(14, 11, 4, 613), at1(14, 11, 0, 601), 27420, 22670, 2012)],
             agents={s1: state("idle", at1(14, 12, 30), at1(14, 12, 30)),
                     s2: state("generating", at1(14, 8, 4, 610), at1(14, 8, 4, 610))}),
        write(records + ".2026-11-21.json.4242.1795278840000000000.0.tmp",
              ledger([Ry, Ra, Rz, Rb, Rc, Rw, record(L2, T2, uid(3, 49), 1, rfc(at1(14, 13, 50)), 100, 0, 100)],
                     projection=True), at1(14, 13, 55)),
        write(s2 + "/turns/turn-0000.json", cli_turn(L2, T2, at1(13, 39, 58), "cancelled", [
            round_doc(ry, T2, 0, at1(14, 14), (700, 680, 5200), 0),
            round_doc(rz, T2, 1, at1(14, 14), (610, 600, 4600), 0)], at1(14, 14)), at1(14, 14, 0, 2)),
        write(s2 + "/metadata.json", metadata(L2, live, T2, 0, "cancelled", at1(14, 14), at1(14, 14), at1(14, 14),
                                              (26119, 1801, at1(14, 8, 4, 610))), at1(14, 14, 0, 5)),
        # L2's turn is cancelled: Ry (untimed) and Rz (usage time) get exact timing; Rw's round was discarded, so it
        # is untimed now. The temporary file is never read.
        dict(read="cycle", nowMs=at1(14, 14, 30), emitted=[
            out(Ry, s2, at1(13, 40), at1(13, 40, 5, 220), at1(13, 40, 0, 700), 20000, 18000, 900),
            out(Rz, s2, at1(14, 8), at1(14, 8, 4, 610), at1(14, 8, 0, 610), 26119, 21541, 1801),
            out(Rw, s2, None, at1(14, 11, 30), None, 28721, 23799, 2223)],
             agents={s1: state("idle", at1(14, 12, 30), at1(14, 12, 30)),
                     s2: state("idle", at1(14, 14), at1(14, 14))}),
        write(s1 + "/turns/turn-0000.json", cli_turn(L1, T1, at1(14, 5), "completed", rounds_l1(
            [(900, 600, 9000), (900, 600, 9000), (900, 600, 9000)]), at1(14, 12, 30)), at1(14, 15)),
        write(s2 + "/metadata.json", metadata(L2, live, T2, 0, "cancelled", at1(14, 15), at1(14, 14), at1(14, 14),
                                              (26119, 1801, at1(14, 8, 4, 610))), at1(14, 15, 0, 5)),
        # Exact timing is final, and an untimed response changes only to exact timing: nothing is emitted.
        dict(read="cycle", nowMs=at1(14, 15, 30), emitted=[],
             agents={s1: state("idle", at1(14, 12, 30), at1(14, 12, 30)),
                     s2: state("idle", at1(14, 14), at1(14, 15))}),
        write(records + "model-attempts/2026-11-20.json", ledger([Rold1, Rold2]), at1(14, 16)),
        write(s6 + "/turns/turn-0001.json", cli_turn(L6, T6, at1(14, 16), "completed", [], at1(14, 16)), at1(14, 16)),
        write(s3 + "/turns/turn-0000.json", cli_turn(L3, T3, at1(14, 15, 50), "inprogress", []), at1(14, 15, 50, 5)),
        write(s3 + "/metadata.json", metadata(L3, live, T3, 0, "inprogress", at1(14, 16, 5),
                                              usage=(111, 22, at1(14, 16, 5))), at1(14, 16, 5, 5)),
        write(records + "model-attempts/2026-11-21.json", ledger([Ry, Ra, Rz, Rb, Rc, Rw, Rv, "broken"]),
              at1(14, 16, 10)),
        # The older ledger file changed: it is read with the startup window, so its records, which ended before the
        # window, are not emitted (their folder-less session still has an agent: its records were read). A turn file
        # of an untracked session changed without its metadata.json: it is not tracked. L3's record waits (its
        # turn runs and currentContextUsage describes another request). One malformed element.
        dict(read="cycle", nowMs=at1(14, 17), emitted=[], malformed={records.rstrip("/"): 1},
             agents={s1: state("idle", at1(14, 12, 30), at1(14, 12, 30)),
                     s2: state("idle", at1(14, 14), at1(14, 15)),
                     s3: state("generating", at1(14, 16, 5), at1(14, 16, 5)),
                     records.rstrip("/") + "#" + L5: {}}),
        write(records + "model-attempts/2026-11-21.json", ledger([Ry, Ra, Rz, Rb, Rc, Rw, Rv, "broken"]),
              at1(14, 18)),
        # The same file written again: its malformed element counts once (each file as last read).
        dict(read="cycle", nowMs=at1(14, 18, 30), emitted=[], malformed={records.rstrip("/"): 1},
             agents={s1: {}, s2: {}, s3: state("generating", at1(14, 16, 5), at1(14, 16, 5)),
                     records.rstrip("/") + "#" + L5: {}}),
        # Nothing changed, but L3's record started more than 15 minutes ago: the rediscovery emits it untimed.
        dict(read="cycle", nowMs=at1(14, 31, 30), emitted=[
            out(Rv, s3, None, at1(14, 16), None, 30000, 25000, 2400)],
             agents={s1: {}, s2: {}, s3: state("generating", at1(14, 16, 5), at1(14, 16, 5)),
                     records.rstrip("/") + "#" + L5: {}}),
        # The third location, a folder that is both a ledger and a home, appears while running.
        write(late + "2026-11-19.json", ledger([Rold3]), at(10, 0, 5)),
        write(s8 + "/turns/turn-0000.json", cli_turn(L8, uid(2, 48), at(8, 59), "completed", [], at(9, 0)), at(9, 0, 2)),
        write(s8 + "/metadata.json", metadata(L8, live, uid(2, 48), 0, "completed", at(9, 0), at(9, 0), at(9, 0)),
              at(9, 0, 5)),
        write(s7 + "/turns/turn-0000.json", turn_doc(L7, T7, 0, at1(14, 39, 50), "completed", [
            round_doc(rl, T7, 0, at1(14, 40), (700, 650, 3000), 3050)], at1(14, 40, 5)), at1(14, 40, 5, 2)),
        write(s7 + "/metadata.json", metadata(L7, live, T7, 0, "completed", at1(14, 40, 5), at1(14, 40, 5),
                                              at1(14, 40, 5)), at1(14, 40, 5, 5)),
        write(late + "2026-11-21.json", ledger([Rl]), at1(14, 40, 3, 60)),
        # It is read as at startup with the current window: its recent ledger file and session, not its older ledger
        # file or its older session.
        dict(read="cycle", nowMs=at1(14, 41), emitted=[
            out(Rl, s7, at1(14, 40), at1(14, 40, 3, 50), at1(14, 40, 0, 700), 5000, 0, 500)],
             agents={s1: {}, s2: {}, s3: {}, records.rstrip("/") + "#" + L5: {},
                     s7: state("idle", at1(14, 40, 5), at1(14, 40, 5))}),
    ]
    return dict(locations=["user", "home", "late"], todayStartMs=at1(8, 0), steps=steps)


def write_fixtures(root):
    root = Path(root)
    shutil.rmtree(root / "openbitfun", ignore_errors=True)
    tree = Tree(root)
    static = write_static(tree)
    tree.finish()
    return dict(
        _comment="OpenBitFun (METRICS 4.21), checked by spec/tools/openbitfun_reference.py. Paths are relative to the "
                 "fixtures folder; set each file's modification time from `mtimes` (ms) first (git does not keep "
                 "them). `automatic`: the automatic entry's ledger and home per platform and environment. `resolve`: "
                 "what a user location names (null: not a ledger, not a home). Each scenario reads its `locations` "
                 "(list order; `@auto` is the automatic entry on macOS with `home` as the home folder and no "
                 "OPENBITFUN_* variables) completely, as the analysis does (no waiting), unless it has "
                 "`todayStartMs`: then it is the startup read of that day at `nowMs` (window from todayStartMs - 15 "
                 "min). `ledgers` and `homes` are the roots read, `malformed` the malformed ledger elements read per "
                 "ledger, `unreadable` the ledger files read that do not parse or have no `records` array. `agents` "
                 "lists every agent (agent id: the session folder, else `<ledger>#<session id>`) with its responses "
                 "in emission order (phaseSinceMs: the time of the phase; inFlightStartMs: that time while "
                 "generating); `waiting` the keys waiting after the startup read; `sessionCount` the sessions with a "
                 "response today, sub-agents not counted. `contributions` are the history contributions per "
                 "`<ledger>#<date>` (METRICS 4.21 History): [size, modification ms] of the date's files and of the "
                 "metadata.json of every session folder its records name, and the keys whose responses it owns; "
                 "`history` the UTC day totals of the listed responses. `live` replays METRICS 4.21 Updates in an "
                 "empty scratch folder holding `locations` (user locations, relative to it): a `write` step writes "
                 "`text` to the file (creating folders) and sets its modification time (ms); a `read` step is the "
                 "startup read of todayStartMs at `nowMs`, or one read cycle at `nowMs` that reads the ledger files "
                 "that changed, tracks and reads the session folders that changed (metadata.json or a turn file), "
                 "and tries again every response not yet final of a changed session (and every waiting one of a "
                 "changed ledger). `emitted` lists the upserts of that read in order (a key again replaces the "
                 "stored response); `agents` the phase of every agent after it.",
        version=1,
        automatic=automatic_cases(),
        resolve=static["resolve"],
        mtimes=dict(sorted(tree.mtimes.items())),
        scenarios=static["scenarios"],
        live=live_sequence())


def main():
    root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent / "fixtures"
    expected = write_fixtures(root)
    with open(root / "openbitfun-expected.json", "w", encoding="utf-8", newline="\n") as handle:
        handle.write(json.dumps(expected, indent=1, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
