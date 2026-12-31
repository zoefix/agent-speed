#!/usr/bin/env python3
"""Codex accounts (QUOTAS 3 *Several accounts*, 6, 10.1 *Codex history*): which account's windows are shown while several
run, the sign-in over several homes, and the account of every token count line in the estimate.

quota_estimate_pipeline.py takes its chains and keys from here. The cases are spec/fixtures/codex-accounts-cases.json,
checked with quota_estimate.py --check-fixtures.

  python3 spec/tools/codex_accounts.py --check-fixtures
  python3 spec/tools/codex_accounts.py --write
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parent))
import quota_reference as qr  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
CASES = ROOT / "spec/fixtures/codex-accounts-cases.json"
JOIN_MS = 2 * 60_000
KEEP_MS = 8 * 86_400_000
TURN_STARTS = ("task_started", "user_message")


def longest(windows):
    """The window that stands for a line's account: the most minutes, the first of two equal ones."""
    return max(windows, key=lambda w: w["minutes"] or 0)


# ---------- the shown account (section 3) ----------

class Group:
    """The lines whose longest windows are one instance: their newest snapshot and latest turn. (With one home, what `at`
    returns is no group but the newest line of all.)"""

    def __init__(self, window):
        self.kind, self.minutes, self.resets = window["kind"], window["minutes"], window["resetsAtMs"]
        self.snapshot = self.line = self.activity = None

    def holds(self, window):
        if (window["kind"], window["minutes"]) != (self.kind, self.minutes):
            return False
        r = window["resetsAtMs"]
        return r is self.resets is None or (None not in (r, self.resets) and abs(r - self.resets) <= JOIN_MS)

    def started_over(self, groups, now_ms):
        """Its longest window has reset: by the clock, or before that, when one of the same length began after its newest
        line (a response under way still writes the old values)."""
        if self.resets is None:
            return False
        return now_ms >= self.resets or any(
            (g.kind, g.minutes) == (self.kind, self.minutes) and g.resets is not None
            and g.resets - g.minutes * 60_000 + JOIN_MS >= self.snapshot["observedMs"] for g in groups if g is not self)

    def order(self, groups, now_ms):
        return (self.started_over(groups, now_ms), self.activity is None, -(self.activity or 0),
                -self.snapshot["observedMs"])


class Shown:
    """Feeds the rollouts' lines in reading order; `at` is what is shown at a moment, with its `snapshot` and `line`.
    `several`: Codex has several homes."""

    def __init__(self, several=True):
        self.several, self.groups, self.turns, self.newest = several, [], {}, None

    def feed(self, file, obj, subagent=False, tag=None):
        ts, payload = qr.parse_ts(obj["timestamp"]), obj.get("payload") or {}
        self.turns.setdefault(file, ts)
        if obj.get("type") != "event_msg":
            return
        if payload.get("type") in TURN_STARTS:
            self.turns[file] = ts
            return
        limits = payload.get("rate_limits")
        if payload.get("type") != "token_count" or not isinstance(limits, dict):
            return
        windows = qr.codex_windows(limits, ts)
        if not windows:
            return
        window = longest(windows)
        if self.newest is None or ts > self.newest.snapshot["observedMs"]:
            self.newest = Group(window)
            self.newest.snapshot, self.newest.line = {"source": "codex", "observedMs": ts, "windows": windows}, tag
        group = next((g for g in self.groups if g.holds(window)), None)
        if group is None:
            group = Group(window)
            self.groups.append(group)
        if group.snapshot is None or ts > group.snapshot["observedMs"]:
            group.snapshot, group.line = {"source": "codex", "observedMs": ts, "windows": windows}, tag
        if not subagent:
            group.activity = max(group.activity or 0, self.turns[file])

    def at(self, now_ms):
        if not self.several or self.newest is None:
            return self.newest
        last = self.newest.snapshot["observedMs"]
        self.groups = [g for g in self.groups if g.snapshot["observedMs"] >= min(last, now_ms - KEEP_MS)]
        return min(self.groups, key=lambda g: g.order(self.groups, now_ms))


# ---------- signed in (section 6) ----------

def auth_object(text):
    try:
        obj = json.loads(text) if text is not None else None
    except ValueError:
        return {}
    return obj if isinstance(obj, dict) else {}


def signed_in(text):
    obj = auth_object(text)
    return obj.get("auth_mode") == "chatgpt" or isinstance(obj.get("tokens"), dict)


def account_id(text):
    tokens = auth_object(text).get("tokens")
    value = tokens.get("account_id") if isinstance(tokens, dict) else None
    return value if isinstance(value, str) and value else None


# ---------- the account of a line (section 10.1) ----------

def link_chains(lines, chains, several):
    """10.1 *Chains*. Each line has `windows` (with resets), their instance `tags` and the first reset of each
    instance in `firsts`; sets the line's `own` tag (its longest window's instance) and links those that are one
    account. With one home these are all the instances a line names."""
    if not several:
        for ln in lines:
            ln["own"] = chains.link(ln["tags"])
        return
    spans, named = {}, {}
    for ln in lines:
        at = ln["windows"].index(longest(ln["windows"]))
        ln["own"] = ln["tags"][at]
        end = ln["firsts"][at]
        spans[ln["own"]] = (end - ln["windows"][at]["minutes"] * 60_000, end)
        for tag in ln["tags"]:
            if tag != ln["own"] and ln["own"] not in named.setdefault(tag, []):
                named[tag].append(ln["own"])
    for tag, owners in named.items():
        together = any(min(spans[a][1], spans[b][1]) - max(spans[a][0], spans[b][0]) > JOIN_MS
                       for i, a in enumerate(owners) for b in owners[i + 1:])
        if not together:
            chains.link(owners + ([tag] if tag in spans else []))


def line_accounts(lines, chains, timeline, several, shared, key_of):
    """10.1 *Keys*: the account key of every line, by index. A line may have `creatorId` (its rollout's creator),
    `first` (the rollout's first usable line) and `home` (a file the default sign-in does not cover: the id its account
    home's `auth.json` names, or None).
    `timeline`: [(at, key)] of the default sign-in; `several`: Codex has several homes, else only that sign-in names
    chains; `shared`: an account home shares its history."""
    if not several:
        lines, shared = [{k: v for k, v in ln.items() if k not in ("creatorId", "first", "home")} for ln in lines], False
    roots = [chains.find(ln["own"]) for ln in lines]
    creators, signed, names = {}, {}, {}
    for i in sorted(range(len(lines)), key=lambda i: lines[i]["ts"]):
        ln, root = lines[i], roots[i]
        if ln.get("first") and ln.get("creatorId"):
            creators.setdefault(root, {})[key_of("codex", ln["creatorId"])] = ln["ts"]
        if "home" in ln:
            if ln["home"]:
                signed[root] = key_of("codex", ln["home"])
        elif timeline and not shared and ln["ts"] >= timeline[0][0]:
            signed[root] = [key for at, key in timeline if at <= ln["ts"]][-1]
        for tag in ln["tags"]:
            names.setdefault(tag, set()).add(root)
    out = []
    for ln, root in zip(lines, roots):
        made = creators.get(root)
        if made:
            own = key_of("codex", ln["creatorId"]) if ln.get("creatorId") else None
            out.append(own if own in made else min(made, key=lambda key: (-made[key], key)))
        elif root in signed:
            out.append(signed[root])
        else:
            tags = [tag for tag, users in names.items() if root in users]
            out.append(key_of("codex-chain", min([tag for tag in tags if names[tag] == {root}] or tags)))
    return out


# ---------- cases ----------

T0 = 1796112000000  # 2026-12-01T08:00:00Z
MINUTE, HOUR, DAY = 60_000, 3_600_000, 86_400_000


def stamp(ms):
    from datetime import datetime, timezone
    return datetime.fromtimestamp(ms // 1000, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.") + "%03dZ" % (ms % 1000)


def turn(file, at, kind="task_started", **extra):
    return dict({"file": file, "line": {"timestamp": stamp(at), "type": "event_msg", "payload": {"type": kind}}}, **extra)


def count(file, at, five=None, week=None, **extra):
    """A token count line; a window is (percent, reset in ms or None)."""
    def slot(w, minutes):
        return None if w is None else {"used_percent": w[0], "window_minutes": minutes, "resets_at": w[1] and w[1] // 1000}
    return dict({"file": file, "line": qr.codex_line(stamp(at), slot(five, 300), slot(week, 10080))}, **extra)


def shown_cases():
    """(name, why, steps, the step whose line is shown after each step[, one home])."""
    a5, a7, b5, b7 = T0 + 3 * HOUR, T0 + 3 * DAY, T0 + 4 * HOUR, T0 + 5 * DAY
    m = lambda n: T0 + n * MINUTE  # noqa: E731
    early = m(15) + 7 * DAY
    reset = [turn("s2", m(0)), turn("s1", m(5)), count("s1", m(6), None, (90, a7)),
             count("s2", m(15) + 30_000, None, (1, early)), count("s1", m(16), None, (91, a7)),
             count("s2", m(20), None, (2, early)), count("s1", m(21), None, (3, early))]
    return [
        ("two accounts at work", "the account whose turn began last keeps the display while the other goes on; a turn "
         "in the other takes it with its first line; each account shows its own newest line",
         [turn("a", m(0)), count("a", m(1), (10, a5), (20, a7)), turn("b", m(5)), count("b", m(6), (1, b5), (2, b7)),
          count("a", m(7), (11, a5), (21, a7)), count("b", m(8), (2, b5), (2, b7)), count("a", m(9), (12, a5), (21, a7)),
          turn("a", m(10), "user_message"), count("b", m(11), (3, b5), (3, b7)), count("a", m(12), (13, a5), (22, a7))],
         [None, 1, 1, 3, 3, 5, 5, 5, 8, 9]),
        ("sub-agents", "a sub-agent's turn start is no activity of its account, its lines still refresh the snapshot",
         [turn("a", m(0)), count("a", m(1), (10, a5), (20, a7)), turn("b", m(-9)), count("b", m(2), (1, b5), (2, b7)),
          turn("b/sub", m(3), subagent=True), count("b/sub", m(4), (4, b5), (4, b7), subagent=True),
          turn("a/sub", m(5), subagent=True), count("a/sub", m(6), (15, a5), (25, a7), subagent=True)],
         [None, 1, 1, 1, 1, 1, 1, 7]),
        ("read from the middle", "without a turn start the first line read of the rollout counts as one, so two such "
         "rollouts do not take turns either",
         [count("a", m(1), (10, a5), (20, a7)), count("b", m(2), (1, b5), (2, b7)), count("a", m(3), (11, a5), (21, a7)),
          count("b", m(4), (2, b5), (2, b7))],
         [0, 1, 1, 3]),
        ("one account, its week resets", "two sessions of one account; after the reset the older turn writes first, and "
         "the group of the past week gives way although its turn is the later one",
         [turn("s1", a7 - 30 * MINUTE), turn("s2", a7 - 20 * MINUTE),
          count("s2", a7 - 10 * MINUTE, None, (90, a7)), count("s1", a7 + 5 * MINUTE, None, (1, a7 + 7 * DAY)),
          count("s2", a7 + 6 * MINUTE, None, (2, a7 + 7 * DAY + MINUTE))],
         [None, None, 2, 3, 4]),
        ("the vendor resets the week early", "a week that begins after the newest line of another one replaces it, also "
         "for the session whose turn is the later one; a response under way still writes the old values", reset,
         [None, None, 2, 3, 3, 5, 6]),
        ("one home", "with one home the newest line is shown, whatever its windows and turns", reset,
         [None, None, 2, 3, 4, 5, 6], "one home"),
        ("one home, two sessions", "the same for two accounts that take turns in one home, as ever",
         [turn("a", m(0)), count("a", m(1), (10, a5), (20, a7)), turn("b", m(5)), count("b", m(6), (1, b5), (2, b7)),
          count("a", m(7), (11, a5), (21, a7))],
         [None, 1, 1, 3, 4], "one home"),
        ("not used for days", "the newest group stays, however old",
         [turn("a", m(0)), count("a", m(1), (10, a5), (20, a7)), turn("a", T0 + 9 * DAY)], [None, 1, 1]),
        ("resets a little apart", "resets within 2 minutes of the group's first are one account, 3 minutes are not",
         [turn("a", m(0)), count("a", m(1), None, (10, a7)), turn("b", m(2)), count("b", m(3), None, (11, a7 + 2 * MINUTE)),
          count("a", m(4), None, (12, a7 - 2 * MINUTE)), turn("c", m(5)), count("c", m(6), None, (50, a7 + 3 * MINUTE)),
          count("a", m(7), None, (13, a7))],
         [None, 1, 1, 3, 4, 4, 6, 6]),
        ("only the shown line's windows", "an account with a 7-day window alone never borrows another's 5-hour window; "
         "lines without a usable window change nothing",
         [turn("a", m(0)), count("a", m(1), (10, a5), (20, a7)), turn("b", m(2)), count("b", m(3), None, (2, b7)),
          turn("b", m(4)), count("b", m(5))],
         [None, 1, 1, 3, 3, 3]),
        ("unknown resets", "longest windows without a reset time are one group",
         [turn("a", m(0)), count("a", m(1), None, (10, None)), turn("b", m(2)), count("b", m(3), None, (12, None)),
          count("a", m(4), None, (11, None))],
         [None, 1, 1, 3, 4]),
    ]


def build_shown():
    out = []
    for name, why, steps, by_hand, *home in shown_cases():
        shown, got, snapshot = Shown(several=not home), [], None
        for i, step in enumerate(steps):
            shown.feed(step["file"], step["line"], step.get("subagent", False), i)
            group = shown.at(qr.parse_ts(step["line"]["timestamp"]))
            got.append(group and group.line)
            snapshot = group and group.snapshot
        if got != by_hand:
            sys.exit("%s: by hand %r, reference %r" % (name, by_hand, got))
        out.append({"name": name, "why": why, "severalHomes": not home, "steps": steps, "shown": got,
                    "expected": snapshot})
    return out


def build_sign_in():
    chatgpt = lambda i: json.dumps({"auth_mode": "chatgpt", "tokens": {"account_id": i}})  # noqa: E731
    key = json.dumps({"auth_mode": "apikey", "OPENAI_API_KEY": "example"})
    rows = [("the default home", chatgpt("acct-d"), [], True, ["acct-d"]),
            ("an account home only", None, [chatgpt("acct-1")], True, [None, "acct-1"]),
            ("the default home uses a key", key, [key, chatgpt("acct-2")], True, [None, None, "acct-2"]),
            ("nobody", key, [None, "{", "[]"], False, [None, None, None, None]),
            ("tokens without an id", json.dumps({"tokens": {}}), [chatgpt("")], True, [None, None])]
    out = []
    for name, default, homes, want, ids in rows:
        files = [default, *homes]
        got = (any(signed_in(t) for t in files), [account_id(t) for t in files])
        if got != (want, ids):
            sys.exit("%s: by hand %r, reference %r" % (name, (want, ids), got))
        out.append({"name": name, "default": default, "homes": homes, "signedIn": want, "accountIds": ids})
    return out


def build_accounts():
    """Pipeline cases (the shape of quota-estimate-cases.json `pipeline`) with the accounts of the responses by hand."""
    import quota_estimate as qe
    import quota_estimate_pipeline as qp
    t = qp.BASE
    a7, b7 = qp.sec(t + 5 * DAY), qp.sec(t + 6 * DAY)
    a5, b5 = qp.sec(t + 5 * HOUR), qp.sec(t + 5 * HOUR + 60_000)

    def use(file, minute, five, week, plan="pro", **line):
        end = t + minute * MINUTE
        return [qp.resp("codex", end, 1_000_000, file=file), dict(qp.line(file, end + 1_500, plan, five, week), **line)]

    def key(account):
        return qe.account_key(qp.SALT, "codex", account)

    def chain(tag):
        return qe.account_key(qp.SALT, "codex-chain", tag)

    def auth(account, at=t):
        return {"type": "codexAuth", "at": at, "accountId": account}

    def homes(shared=False):
        return {"type": "codexHomes", "several": True, "sharedHistory": shared}
    week_tag = "sevenDay::10080@%d"
    a, b, d = ("acct-a", "acct-b", "acct-d")
    cases = [
        ("short windows begun together", "two accounts begin their 5-hour windows a minute apart; the 7-day windows, "
         "which run at the same time, keep them two accounts, each named by the instance only it has",
         use("fa", 10, (1, a5), (10, a7)) + use("fb", 12, (2, b5), (40, b7)) + use("fa", 30, (3, a5), (11, a7)),
         [chain(week_tag % a7), chain(week_tag % b7), chain(week_tag % a7)]),
        ("a session that goes on under another account", "B's session is resumed under A: its later lines name A's "
         "windows, so they are A's, whoever created the rollout; the first line of each rollout names its creator",
         use("fb", 10, (1, b5 + HOUR), (10, b7), creatorId=b, first=True) +
         use("fa", 20, (2, a5), (20, a7), creatorId=a, first=True) + use("fb", 40, (3, a5), (21, a7), creatorId=b),
         [key(b), key(a), key(a)]),
        ("both windows begun together", "two accounts whose 5-hour and 7-day windows began within two minutes are one "
         "chain with two creators: every line takes its own rollout's, a rollout without one the newest",
         use("fa", 10, (1, a5), (1, a7), creatorId=a, first=True) +
         use("fb", 12, (2, b5), (1, a7 + 60_000), creatorId=b, first=True) + use("fa", 30, (3, a5), (2, a7), creatorId=a) +
         use("fc", 31, (3, a5), (2, a7), first=True),
         [key(a), key(b), key(a), key(b)]),
        ("account homes without creators", "older rollouts name no creator: the home's auth.json does, for a file under "
         "an account home; a home whose sign-in cannot be read gives its chain no key, and the default sign-in names only "
         "the default home's",
         [auth(d)] + use("h1/f", 10, (1, a5), (10, a7), home=a) + use("h2/f", 20, (2, a5 + HOUR), (20, b7), home=None) +
         use("f", 30, (3, a5 + 2 * HOUR), (30, b7 + DAY)),
         [key(a), chain("fiveHour::300@%d" % (a5 + HOUR)), key(d)]),
        ("shared history", "an account home's sessions folder is a link to ~/.codex: the default sign-in names no chain "
         "there, a creator still does",
         [auth(d), homes(shared=True)] + use("fa", 10, (1, a5), (10, a7), creatorId=a, first=True) +
         use("fb", 20, (2, a5 + HOUR), (20, b7)),
         [key(a), chain("fiveHour::300@%d" % (a5 + HOUR))]),
        ("one home", "with one home every window of a line links and only the sign-in names a chain, as ever: accounts "
         "whose short windows begin together are one",
         use("fa", 10, (1, a5), (10, a7), creatorId=a, first=True) + use("fb", 12, (2, b5), (40, b7), creatorId=b, first=True),
         [chain("fiveHour::300@%d" % a5)] * 2),
        ("the week resets inside a short window", "the 7-day window ends while the 5-hour window runs: one account goes "
         "on, and a line with the 5-hour window alone is the same account",
         use("fa", 10, (1, a5), (99, qp.sec(t + HOUR))) + use("fa", 90, (30, a5), (1, qp.sec(t + HOUR + 7 * DAY))) +
         use("fc", 100, (31, a5), None),
         [chain("fiveHour::300@%d" % a5)] * 3),
        ("a short window alone, shared by two accounts", "a line with the 5-hour window alone does not say which of the "
         "two accounts that began it together it belongs to: it stays by itself",
         use("fa", 10, (1, a5), (10, a7)) + use("fb", 12, (2, b5), (40, b7)) + use("fc", 20, (3, a5), None),
         [chain(week_tag % a7), chain(week_tag % b7), chain("fiveHour::300@%d" % a5)]),
        ("creator before sign-in", "a creator decides over the sign-in of the moment, which a switch of accounts can "
         "outrun; without one the sign-in in force at the newest line does, as ever",
         [auth(a), auth(b, t + 20 * MINUTE)] + use("fa", 25, (1, a5), (10, a7), creatorId=a, first=True) +
         use("fb", 30, (2, a5 + HOUR), (20, b7)),
         [key(a), key(b)]),
    ]
    out = []
    for name, why, events, accounts in cases:
        if name != "one home" and not any(e["type"] == "codexHomes" for e in events):
            events = [homes()] + events
        built = qp.case(name, why, events, t + 3 * HOUR, outputs=["responses", "instances"])
        if built["expected"]["responses"] != accounts:
            sys.exit("%s: accounts by hand %r, reference %r" % (name, accounts, built["expected"]["responses"]))
        out.append(built)
    return out


def build_cases():
    return {
        "_comment": "Codex accounts (QUOTAS 3, 6, 10.1), written by spec/tools/codex_accounts.py --write and checked by "
                    "quota_estimate.py --check-fixtures. `shown`: lines of several rollouts in reading order (`subagent`: "
                    "the rollout is a sub-agent's), read while Codex has several homes (`severalHomes`) or one; "
                    "`shown[i]` is the step whose line gives the shown snapshot after "
                    "step i, evaluated at that line's time (null: none yet), and `expected` the snapshot after the last "
                    "step. `signIn`: the text of the default home's auth.json and of each account home's (null: no such "
                    "file), whether Codex counts as signed in, and the account id each file names. `accounts`: cases of "
                    "the estimate pipeline (as `pipeline` of quota-estimate-cases.json) whose `tokenCount` events may "
                    "have `creatorId` (the rollout's creator_account_id), `first` (the rollout's first usable line) and "
                    "`home` (the default sign-in does not cover the file: the id that the auth.json of its account "
                    "home names, null when none does); a `codexHomes` event says that Codex has several homes and "
                    "whether an account home shares its history; without one Codex has one home.",
        "version": 1,
        "shown": build_shown(),
        "signIn": build_sign_in(),
        "accounts": build_accounts(),
    }


def problems():
    stored = json.loads(CASES.read_text(encoding="utf-8")) if CASES.exists() else {}
    fresh = json.loads(json.dumps(build_cases(), ensure_ascii=False))
    return ["%s: %s differs" % (CASES.name, k) for k in {**fresh, **stored} if fresh.get(k) != stored.get(k)]


def main():
    if sys.argv[1:] == ["--write"]:
        CASES.write_text(json.dumps(build_cases(), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        return 0
    if sys.argv[1:] != ["--check-fixtures"]:
        print(__doc__.strip())
        return 2
    found = problems()
    print("\n".join(found) if found else "Codex accounts match %s" % CASES.name)
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
