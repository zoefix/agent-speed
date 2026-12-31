#!/usr/bin/env python3
"""Reference for the Codex homes Orca keeps (METRICS 4.2 *Orca's Codex homes*): which folders are read, and that a
rollout reachable from several of them is read and counted once.

reference.py takes the roots of `homes` and passes every discovered Codex file through `one_name_each`. The cases of
spec/fixtures/codex-homes-expected.json describe trees of folders, links and rollouts; `check_fixtures` builds each in
a scratch folder, because a repository keeps no hard links. A port builds the same trees in its tests.

  python3 spec/tools/codex_homes_reference.py --check-fixtures
  python3 spec/tools/codex_homes_reference.py --write
"""
import json
import ntpath
import os
import posixpath
import stat
import sys
import tempfile
from collections import OrderedDict

sys.dont_write_bytecode = True
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

ACCOUNT_LIMIT = 256
NAME = "codex-homes-expected.json"
REPARSE_POINT = getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)


def engine():
    import reference
    return reference


# ----------------------------------------------------------------------------- homes

def real_folder(path):
    """A folder that is no symbolic link and, on Windows, no other reparse point (a junction)."""
    try:
        info = os.lstat(path)
    except OSError:
        return False
    return stat.S_ISDIR(info.st_mode) and not getattr(info, "st_file_attributes", 0) & REPARSE_POINT


def account_homes(accounts):
    """The real `<id>/home` folders of one `codex-accounts` folder, by id in ordinal order."""
    try:
        names = sorted(n for n in os.listdir(accounts) if not n.startswith("."))
    except OSError:
        return []
    ids = [n for n in names if real_folder(os.path.join(accounts, n))][:ACCOUNT_LIMIT]
    return [home for home in (os.path.join(accounts, n, "home") for n in ids) if real_folder(home)]


def accounts_folders(platform=None, env=None, home=None):
    """The `codex-accounts` folders: the desktop app's, then on macOS and Linux the headless runtime's."""
    platform = platform or sys.platform
    home = home or os.path.expanduser("~")
    paths = ntpath if platform == "win32" else posixpath
    folders = [paths.join(engine().orca_data_folder(env, home, platform), "orca", "codex-accounts")]
    if platform != "win32":
        folders.append(paths.join(home, ".local", "share", "orca", "codex-accounts"))
    return folders


class Homes:
    """What Orca keeps now: `accounts` (every account home, for `auth.json`), `roots` (the `sessions` folders read, in
    list order) and whether an account shares its history through a linked `sessions`."""

    def __init__(self, default_root, platform=None, env=None, home=None):
        home = home or os.path.expanduser("~")
        platform = platform or sys.platform
        self.accounts = [h for folder in accounts_folders(platform, env, home) for h in account_homes(folder)]
        runtime = os.path.join(engine().orca_data_folder(env, home, platform), "orca", "codex-runtime-home", "home")
        kept = self.accounts + ([runtime] if real_folder(runtime) else [])
        self.roots = [os.path.join(h, "sessions") for h in kept if real_folder(os.path.join(h, "sessions"))]
        self.shared = any(os.path.isdir(os.path.join(h, "sessions")) and not real_folder(os.path.join(h, "sessions"))
                          for h in self.accounts)
        store = os.path.join(home, ".codex", "sessions")
        if kept and os.path.normpath(default_root) != os.path.normpath(store):
            self.roots.insert(0, store)


def codex_roots(default_root, openclaw_roots=(), platform=None, env=None, home=None):
    """The automatic Codex entry: the default root, OpenClaw's Codex homes, then Orca's."""
    roots = [default_root, *openclaw_roots, *Homes(default_root, platform, env, home).roots]
    return list(OrderedDict.fromkeys(os.path.normpath(r) for r in roots))


# ----------------------------------------------------------------------------- one file, several names

def identity(path):
    """(device, inode), on Windows (volume serial number, file index); None when the file system gives none."""
    try:
        info = os.stat(path, follow_symlinks=False)
    except OSError:
        return None
    return (info.st_dev, info.st_ino) if info.st_ino else None


class OneNameEach:
    """The files read among the discovered ones: of the names of one file, the first in root order, then ordinal path
    order. Kept across rediscoveries: a name in use stays in use while it names its file. An analysis of the daily
    history does the same with the names that have stored contributions."""

    def __init__(self):
        self.in_use = OrderedDict()  # path -> identity (None: not compared)

    def update(self, found, homes):
        """`found`: [(path, root index)] of a complete discovery of `homes` Codex homes that exist (a home's `sessions`
        and its archive are two roots); with a single one nothing is compared. Returns (paths read, {skipped name: name
        in use})."""
        ordered = [p for p, _ in sorted(found, key=lambda f: (f[1], f[0]))]
        names = {}
        for path in ordered:
            names.setdefault(os.path.basename(path), []).append(path)
        ids = {p: identity(p) if homes > 1 and len(group) > 1 else None for group in names.values() for p in group}
        kept = [p for p, i in self.in_use.items() if p in ids and (i is None or ids[p] is None or ids[p] == i)]
        owner = {}
        for path in kept + ordered:
            if ids[path] is not None:
                owner.setdefault((os.path.basename(path), ids[path]), path)
        skipped = OrderedDict((p, owner[(os.path.basename(p), ids[p])]) for p in ordered
                              if ids[p] is not None and owner[(os.path.basename(p), ids[p])] != p)
        self.in_use = OrderedDict((p, ids[p]) for p in ordered if p not in skipped)
        return list(self.in_use), skipped


def one_name_each(found, homes):
    """The same rule for one discovery with nothing read before."""
    return OneNameEach().update(found, homes)[0]


# ----------------------------------------------------------------------------- cases

DAY = "2026/12/01"
T0 = "2026-12-01T08:00:00.000Z"


def rollout(name):
    return "rollout-2026-12-01T08-00-00-%s.jsonl" % name


def lines(session, responses, creator=None):
    """A small rollout: header, then per response a turn start and a usage record (METRICS 4.2)."""
    header = {"id": session, "cwd": "/work/atlas"}
    if creator is not None:
        header["creator_account_id"] = creator
    out = [{"timestamp": T0, "type": "session_meta", "payload": header}]
    for minute, rid, tokens in responses:
        stamp = "2026-12-01T08:%02d:%%06.3fZ" % minute
        out.append({"timestamp": stamp % 1, "type": "event_msg", "payload": {"type": "task_started"}})
        out.append({"timestamp": stamp % 5, "type": "token_usage_record", "payload": {
            "response_id": rid, "thread_id": session,
            "usage": {"input_tokens": 100, "cached_input_tokens": 0, "output_tokens": tokens,
                      "reasoning_output_tokens": 0}}})
    return [json.dumps(o, separators=(",", ":")) for o in out]


def case_list():
    a, b, c, d = (rollout(n) for n in ("aaaa", "bbbb", "cccc", "dddd"))
    accounts = "data/orca/codex-accounts"
    headless = "home/.local/share/orca/codex-accounts"
    store, archive = "home/.codex/sessions", "home/.codex/archived_sessions"
    one = lines("s-one", [(1, "resp-1", 50)])
    two = lines("s-two", [(2, "resp-2", 60)])
    three = lines("s-three", [(3, "resp-3", 70)])
    return [
        dict(why="two accounts, one without Orca's marker, and the default home; names that are no account homes",
             tree=[("file", "%s/%s/%s" % (store, DAY, a), one),
                   ("file", "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, b), two),
                   ("file", "%s/acct-1/home/.orca-managed-home" % accounts, ["acct-1"]),
                   ("file", "%s/acct-2/home/sessions/%s/%s" % (accounts, DAY, c), three),
                   ("file", "%s/.staging/home/sessions/%s/%s" % (accounts, DAY, d), three),
                   ("file", "%s/acct-3/sessions/%s/%s" % (accounts, DAY, d), three),
                   ("folder", "%s/acct-4/home" % accounts), ("file", "%s/notes.json" % accounts, ["{}"])],
             roots=[store, "%s/acct-1/home/sessions" % accounts, "%s/acct-2/home/sessions" % accounts],
             accounts=["%s/%s/home" % (accounts, n) for n in ("acct-1", "acct-2", "acct-4")], shared=False,
             read=["%s/%s/%s" % (store, DAY, a), "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, b),
                   "%s/acct-2/home/sessions/%s/%s" % (accounts, DAY, c)],
             responses={"resp-1": 50, "resp-2": 60, "resp-3": 70}),
        dict(why="a rollout hard-linked between the default home and an account home is one file, read under the first "
                 "root; the same bytes under another name are another file",
             tree=[("file", "%s/%s/%s" % (store, DAY, a), one),
                   ("hardlink", "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, a), "%s/%s/%s" % (store, DAY, a)),
                   ("file", "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, b), two)],
             roots=[store, "%s/acct-1/home/sessions" % accounts], accounts=["%s/acct-1/home" % accounts], shared=False,
             read=["%s/%s/%s" % (store, DAY, a), "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, b)],
             skipped={"%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, a): "%s/%s/%s" % (store, DAY, a)},
             responses={"resp-1": 50, "resp-2": 60}),
        dict(why="a copy resumed in another account's home: two files, the shared response once (the older file is read "
                 "first), each file's own later responses",
             tree=[("file", "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, a),
                    lines("s-one", [(1, "resp-1", 50), (4, "resp-4", 10)]), 1),
                   ("file", "%s/acct-2/home/sessions/%s/%s" % (accounts, DAY, a),
                    lines("s-one", [(1, "resp-1", 50), (6, "resp-6", 20)]), 2)],
             roots=["%s/%s/home/sessions" % (accounts, n) for n in ("acct-1", "acct-2")], default=store,
             accounts=["%s/%s/home" % (accounts, n) for n in ("acct-1", "acct-2")], shared=False,
             read=["%s/%s/home/sessions/%s/%s" % (accounts, n, DAY, a) for n in ("acct-1", "acct-2")],
             owners={"%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, a): ["resp-1", "resp-4"],
                     "%s/acct-2/home/sessions/%s/%s" % (accounts, DAY, a): ["resp-6"]},
             responses={"resp-1": 50, "resp-4": 10, "resp-6": 20}),
        dict(why="shared history: the account's folders are links to ~/.codex, whose rollouts are read there; a linked "
                 "account folder, home or rollout is never followed",
             tree=[("file", "%s/%s/%s" % (store, DAY, a), one), ("file", "%s/%s" % (archive, b), two),
                   ("folder", "%s/acct-1/home" % accounts), ("link", "%s/acct-1/home/sessions" % accounts, store),
                   ("link", "%s/acct-1/home/archived_sessions" % accounts, archive),
                   ("file", "elsewhere/home/sessions/%s/%s" % (DAY, c), three),
                   ("link", "%s/acct-2" % accounts, "elsewhere"), ("folder", "%s/acct-3" % accounts),
                   ("link", "%s/acct-3/home" % accounts, "elsewhere/home"),
                   ("folder", "%s/acct-4/home/sessions/%s" % (accounts, DAY)),
                   ("link", "%s/acct-4/home/sessions/%s/%s" % (accounts, DAY, c),
                    "elsewhere/home/sessions/%s/%s" % (DAY, c))],
             roots=[store, "%s/acct-4/home/sessions" % accounts],
             accounts=["%s/%s/home" % (accounts, n) for n in ("acct-1", "acct-4")], shared=True,
             read=["%s/%s/%s" % (store, DAY, a)], responses={"resp-1": 50}),
        dict(why="headless account homes and the runtime home, after the desktop app's accounts",
             tree=[("file", "%s/zz/home/sessions/%s/%s" % (accounts, DAY, a), one),
                   ("file", "%s/aa/home/sessions/%s/%s" % (headless, DAY, b), two),
                   ("file", "data/orca/codex-runtime-home/home/sessions/%s/%s" % (DAY, c), three)],
             roots=["%s/zz/home/sessions" % accounts, "%s/aa/home/sessions" % headless,
                    "data/orca/codex-runtime-home/home/sessions"], default=store,
             accounts=["%s/zz/home" % accounts, "%s/aa/home" % headless], shared=False,
             read=["%s/zz/home/sessions/%s/%s" % (accounts, DAY, a), "%s/aa/home/sessions/%s/%s" % (headless, DAY, b),
                   "data/orca/codex-runtime-home/home/sessions/%s/%s" % (DAY, c)],
             responses={"resp-1": 50, "resp-2": 60, "resp-3": 70}),
        dict(why="$CODEX_HOME elsewhere: ~/.codex is read too, since Orca shares history through it",
             codexHome="work/codex",
             tree=[("file", "work/codex/sessions/%s/%s" % (DAY, a), one), ("file", "%s/%s/%s" % (store, DAY, b), two),
                   ("folder", "%s/acct-1/home" % accounts), ("link", "%s/acct-1/home/sessions" % accounts, store)],
             roots=["work/codex/sessions", store], accounts=["%s/acct-1/home" % accounts], shared=True,
             read=["work/codex/sessions/%s/%s" % (DAY, a), "%s/%s/%s" % (store, DAY, b)],
             responses={"resp-1": 50, "resp-2": 60}),
        dict(why="$CODEX_HOME elsewhere without Orca: only that home", codexHome="work/codex",
             tree=[("file", "work/codex/sessions/%s/%s" % (DAY, a), one), ("file", "%s/%s/%s" % (store, DAY, b), two)],
             roots=["work/codex/sessions"], accounts=[], shared=False, read=["work/codex/sessions/%s/%s" % (DAY, a)],
             responses={"resp-1": 50}),
    ]


def live_case():
    """Discoveries in a row while the app runs: the name in use stays, a new account appears, a file moves."""
    a, b = rollout("aaaa"), rollout("bbbb")
    accounts, store = "data/orca/codex-accounts", "home/.codex/sessions"
    own = "%s/acct-1/home/sessions/%s/%s" % (accounts, DAY, a)
    linked = "%s/%s/%s" % (store, DAY, a)
    second = "%s/acct-2/home/sessions/%s/%s" % (accounts, DAY, b)
    return [
        dict(why="one account", do=[("file", own, lines("s-one", [(1, "resp-1", 50)]))], read=[own], skipped={}),
        dict(why="Orca links the rollout into ~/.codex: the earlier root does not take it over",
             do=[("hardlink", linked, own)], read=[own], skipped={linked: own}),
        dict(why="a new account's home appears", do=[("file", second, lines("s-two", [(2, "resp-2", 60)]))],
             read=[own, second], skipped={linked: own}),
        dict(why="the account's name goes away: the remaining name is a new file whose responses are owned already",
             do=[("remove", own)], read=[linked, second], skipped={}),
    ]


# ----------------------------------------------------------------------------- building and reading a tree

def build(root, steps):
    """Applies tree entries; False when the file system cannot make a link the tree needs."""
    for step in steps:
        kind, path = step[0], os.path.join(root, *step[1].split("/"))
        if kind == "remove":
            os.remove(path)
            continue
        os.makedirs(path if kind == "folder" else os.path.dirname(path), exist_ok=True)
        if kind == "file":
            with open(path, "w", encoding="utf-8") as f:
                f.write("\n".join(step[2]) + "\n")
            if len(step) > 3:
                os.utime(path, (1_764_000_000 + step[3], 1_764_000_000 + step[3]))
        elif kind in ("link", "hardlink"):
            target = os.path.join(root, *step[2].split("/"))
            try:
                os.link(target, path) if kind == "hardlink" else os.symlink(target, path)
            except OSError:
                return False
    return True


def rel(root, path):
    return os.path.relpath(path, root).replace(os.sep, "/")


def scan(root, codex_home=None):
    """The homes, roots and discovered files of a built tree, with `home` as the user's folder, and how many roots
    exist."""
    ref = engine()
    home, env = os.path.join(root, "home"), {"XDG_CONFIG_HOME": os.path.join(root, "data")}
    default = os.path.join(root, *codex_home.split("/"), "sessions") if codex_home else \
        os.path.join(home, ".codex", "sessions")
    homes = Homes(default, "linux", env, home)
    roots = codex_roots(default, (), "linux", env, home)
    found = [(p, i) for i, r in enumerate(roots) for p in ref.discover(r, codex=True)]
    return homes, roots, found, sum(map(os.path.isdir, roots))


def run_case(case):
    ref = engine()
    with tempfile.TemporaryDirectory() as tmp:
        root = os.path.realpath(tmp)
        os.makedirs(os.path.join(root, "home"))
        if not build(root, case["tree"]):
            return None
        homes, roots, found, existing = scan(root, case.get("codexHome"))
        read, skipped = OneNameEach().update(found, existing)
        dedupe, owners = ref.Deduper(), {}
        for path in sorted(read, key=lambda p: (os.path.getmtime(p), p)):
            state = ref.FileState(path, "codex")
            ref.process_file(state, dedupe)
            owners[rel(root, path)] = {k: r["output"] for k, r in state.responses.items()}
        return {"roots": [rel(root, r) for r in roots], "accounts": [rel(root, h) for h in homes.accounts],
                "sharedHistory": homes.shared, "read": [rel(root, p) for p in read],
                "skipped": {rel(root, p): rel(root, o) for p, o in skipped.items()},
                "owners": owners}


def run_live(steps):
    with tempfile.TemporaryDirectory() as tmp:
        root = os.path.realpath(tmp)
        os.makedirs(os.path.join(root, "home"))
        names, out = OneNameEach(), []
        for step in steps:
            if not build(root, step["do"]):
                return None
            read, skipped = names.update(*scan(root)[2:])
            out.append({"read": sorted(rel(root, p) for p in read),
                        "skipped": {rel(root, p): rel(root, o) for p, o in skipped.items()}})
        return out


def expected_document():
    """The cases with the hand-written expectations, which the reference must meet before they are written."""
    cases = []
    for case in case_list():
        got = run_case(case)
        if got is None:
            sys.exit("this file system cannot make the links of: " + case["why"])
        default = [case["default"]] if case.get("default") else []
        want = {"roots": default + case["roots"], "accounts": case["accounts"], "sharedHistory": case["shared"],
                "read": case["read"], "skipped": case.get("skipped", {})}
        for field, value in want.items():
            if got[field] != value:
                sys.exit("%s: %s by hand %s, reference %s" % (case["why"], field, value, got[field]))
        total = {k: v for held in got["owners"].values() for k, v in held.items()}
        if total != case["responses"] or sum(len(h) for h in got["owners"].values()) != len(total):
            sys.exit("%s: responses by hand %s, reference %s" % (case["why"], case["responses"], got["owners"]))
        for name, keys in case.get("owners", {}).items():
            if list(got["owners"][name]) != keys:
                sys.exit("%s: owner of %s by hand %s, reference %s" % (case["why"], name, keys, got["owners"][name]))
        cases.append(dict([("why", case["why"])] + ([("codexHome", case["codexHome"])] if "codexHome" in case else [])
                          + [("tree", case["tree"]), ("expected", got)]))
    steps = live_case()
    for step, got in zip(steps, run_live(steps)):
        want = {"read": sorted(step["read"]), "skipped": step["skipped"]}
        if got != want:
            sys.exit("%s: by hand %s, reference %s" % (step["why"], want, got))
    return {
        "_comment": "Orca's Codex homes (METRICS 4.2), written by spec/tools/codex_homes_reference.py --write and "
                    "checked by reference.py --check-fixtures. Every case is a tree to build in an empty folder: "
                    "`file` (path, lines, optionally the order of its modification time), `folder`, `link` (a symbolic "
                    "link; on Windows a junction for a folder) and `hardlink` (path, target). `home` is the user's "
                    "folder and `data` Electron's app data folder on Linux (`$XDG_CONFIG_HOME`); `codexHome` is "
                    "`$CODEX_HOME` when set. Expected: the automatic Codex roots in order, the account homes (whose "
                    "auth.json the quota reads), whether an account shares its history, the files read in order, the "
                    "skipped names with the name in use, and each file's own response keys with their output. `live`: "
                    "steps on one tree, each followed by a rediscovery.",
        "version": 1,
        "cases": cases,
        "live": [{"why": s["why"], "do": s["do"], "read": sorted(s["read"]), "skipped": s["skipped"]} for s in steps],
    }


# ----------------------------------------------------------------------------- checks

def check_fixtures(root):
    path = os.path.join(root, NAME)
    if not os.path.exists(path):
        return ["codex homes: %s is missing" % NAME]
    expected = json.load(open(path, encoding="utf-8"))
    failures = []
    for case in expected["cases"]:
        got = run_case(case)
        if got is not None and got != case["expected"]:
            failures.append("codex homes, %s: expected %r got %r" % (case["why"], case["expected"], got))
    got = run_live(expected["live"])
    if got is not None and got != [{"read": s["read"], "skipped": s["skipped"]} for s in expected["live"]]:
        failures.append("codex homes, live: got %r" % got)
    return failures + check_folders()


def check_folders():
    """The folders per platform, and the limit of 256 accounts in ordinal order."""
    failures = []
    for platform, env, home, want in (
            ("win32", {"APPDATA": "D:\\Roaming"}, "C:\\Users\\dev", ["D:\\Roaming\\orca\\codex-accounts"]),
            ("darwin", {}, "/Users/dev", ["/Users/dev/Library/Application Support/orca/codex-accounts",
                                          "/Users/dev/.local/share/orca/codex-accounts"]),
            ("linux", {}, "/home/dev", ["/home/dev/.config/orca/codex-accounts",
                                        "/home/dev/.local/share/orca/codex-accounts"])):
        got = accounts_folders(platform, env, home)
        if got != want:
            failures.append("codex homes on %s: expected %r got %r" % (platform, want, got))
    with tempfile.TemporaryDirectory() as tmp:
        for i in range(ACCOUNT_LIMIT + 2):
            os.makedirs(os.path.join(tmp, "a%03d" % i, "home"))
        got = account_homes(tmp)
        if len(got) != ACCOUNT_LIMIT or got[-1] != os.path.join(tmp, "a%03d" % (ACCOUNT_LIMIT - 1), "home"):
            failures.append("codex homes: at most %d accounts, got %d" % (ACCOUNT_LIMIT, len(got)))
    return failures


def main():
    root = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "fixtures"))
    if sys.argv[1:] == ["--write"]:
        with open(os.path.join(root, NAME), "w", encoding="utf-8") as f:
            json.dump(expected_document(), f, ensure_ascii=False, indent=1)
            f.write("\n")
        return
    if sys.argv[1:] != ["--check-fixtures"]:
        print(__doc__.strip())
        sys.exit(2)
    failures = check_fixtures(root)
    if failures:
        print("\n".join(failures))
        sys.exit(1)
    print("Codex homes reference matches %s" % NAME)


if __name__ == "__main__":
    main()
