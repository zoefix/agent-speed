#!/usr/bin/env python3
"""Reference implementation of METRICS 12 (system usage): CPU (12.2), memory (12.3) and formatting (12.4).

Checks every case in spec/fixtures/system-usage-cases.json; with --write it fills in the expected values instead.

Usage: python3 spec/tools/system_usage.py [--fixtures PATH] [--write] [--verbose]
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from decimal import ROUND_HALF_UP, Decimal
from pathlib import Path

DEFAULT_FIXTURES = Path(__file__).resolve().parent.parent / "fixtures" / "system-usage-cases.json"
GB = 1024 ** 3
LINUX_FIELDS = ("user", "nice", "system", "idle", "iowait", "irq", "softirq", "steal", "guest", "guest_nice")
MAC_TICKS = ("user", "system", "idle", "nice")


def half_up(value: Decimal, places: str = "1") -> Decimal:
    return value.quantize(Decimal(places), rounding=ROUND_HALF_UP)


def percent(part: int, whole: int) -> int | None:
    """part ÷ whole × 100, clamped to 0–100 and rounded half-up; None when whole is 0."""
    if whole <= 0:
        return None
    exact = Decimal(part) * 100 / Decimal(whole)
    return int(half_up(min(max(exact, Decimal(0)), Decimal(100))))


# ---------------------------------------------------------------------------------------------------- CPU (12.2)

def linux_ticks(line: str) -> tuple[int, int] | None:
    """(busy, total) of a `/proc/stat` `cpu` line; None when it is not one."""
    parts = line.split()
    if not parts or parts[0] != "cpu" or len(parts) < 5:
        return None
    try:
        values = [int(v) for v in parts[1:]]
    except ValueError:
        return None
    if any(v < 0 for v in values):
        return None
    fields = dict(zip(LINUX_FIELDS, values + [0] * (len(LINUX_FIELDS) - len(values))))
    idle = fields["idle"] + fields["iowait"]
    total = sum(fields[k] for k in LINUX_FIELDS[:8])
    return total - idle, total


def linux_cpu(previous: str, current: str) -> int | None:
    a, b = linux_ticks(previous), linux_ticks(current)
    if a is None or b is None:
        return None
    pa = previous.split()[1:]
    pb = current.split()[1:]
    if any(int(y) < int(x) for x, y in zip(pa, pb)):
        return None
    busy, total = b[0] - a[0], b[1] - a[1]
    return percent(busy, total)


def mac_cpu(previous: dict, current: dict) -> int | None:
    delta = {k: (current[k] - previous[k]) % 2 ** 32 for k in MAC_TICKS}
    busy = delta["user"] + delta["system"] + delta["nice"]
    return percent(busy, busy + delta["idle"])


def windows_cpu(status: int, value: float) -> int | None:
    if status not in (0, 1) or not math.isfinite(value):
        return None
    clamped = min(max(Decimal(repr(value)), Decimal(0)), Decimal(100))
    return int(half_up(clamped))


def cpu_case(case: dict) -> int | None:
    platform = case["platform"]
    if platform == "linux":
        return linux_cpu(case["previous"], case["current"])
    if platform == "macos":
        return mac_cpu(case["previous"], case["current"])
    if platform == "windows":
        return windows_cpu(case["status"], case["value"])
    raise ValueError(f"unknown platform {platform}")


# ---------------------------------------------------------------------------------------------------- memory (12.3)

def memory(used: int, total: int) -> dict | None:
    if total <= 0 or used < 0 or used > total:
        return None
    return {"usedBytes": used, "totalBytes": total, "percent": percent(used, total)}


def linux_memory(meminfo: str) -> dict | None:
    fields = {}
    for line in meminfo.splitlines():
        name, _, rest = line.partition(":")
        parts = rest.split()
        if parts and parts[0].isdigit():
            fields[name.strip()] = int(parts[0]) * (1024 if len(parts) > 1 and parts[1] == "kB" else 1)
    if "MemTotal" not in fields or "MemAvailable" not in fields:
        return None
    return memory(fields["MemTotal"] - fields["MemAvailable"], fields["MemTotal"])


def mac_memory(case: dict) -> dict | None:
    pages = case["internal"] - case["purgeable"] + case["wire"] + case["compressor"]
    return memory(pages * case["pageSize"], case["memsize"])


def windows_memory(case: dict) -> dict | None:
    if case["availPhys"] > case["totalPhys"]:
        return None
    return memory(case["totalPhys"] - case["availPhys"], case["totalPhys"])


def memory_case(case: dict) -> dict | None:
    platform = case["platform"]
    if platform == "linux":
        return linux_memory(case["meminfo"])
    if platform == "macos":
        return mac_memory(case)
    if platform == "windows":
        return windows_memory(case)
    raise ValueError(f"unknown platform {platform}")


# ---------------------------------------------------------------------------------------------------- format (12.4)

def gigabytes(value: int) -> str:
    tenths = half_up(Decimal(value) / GB, "0.1")
    if tenths >= 100:
        return str(int(half_up(Decimal(value) / GB)))
    return f"{tenths:.1f}"


def format_case(case: dict) -> str:
    if case["kind"] == "percent":
        return "–" if case["percent"] is None else f"{case['percent']}%"
    if case["kind"] == "memory":
        return f"{gigabytes(case['usedBytes'])} / {gigabytes(case['totalBytes'])} GB"
    raise ValueError(f"unknown kind {case['kind']}")


# ---------------------------------------------------------------------------------------------------- check

GROUPS = {"cpu": cpu_case, "memory": memory_case, "format": format_case}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--fixtures", type=Path, default=DEFAULT_FIXTURES)
    parser.add_argument("--write", action="store_true", help="fill in every case's expected value")
    parser.add_argument("--verbose", action="store_true")
    args = parser.parse_args()

    data = json.loads(args.fixtures.read_text(encoding="utf-8"))
    failures = 0
    count = 0
    for group, run in GROUPS.items():
        for case in data[group]:
            count += 1
            actual = run(case)
            if args.write:
                case["expected"] = actual
            elif actual != case["expected"]:
                failures += 1
                print(f"FAIL {group} {case['name']}: expected {case['expected']!r}, got {actual!r}")
            elif args.verbose:
                print(f"ok   {group} {case['name']}: {actual!r}")
    if args.write:
        args.fixtures.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"wrote {count} expected values")
        return 0
    print(f"{count - failures}/{count} system usage cases pass")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
