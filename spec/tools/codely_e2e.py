#!/usr/bin/env python3
"""Run a real Codely model with a read-only tool and check Agent Speed's native probe."""

import argparse
from datetime import datetime
import json
import math
import os
from pathlib import Path
import subprocess
import tempfile
import time


MARKER = "AGENTSPEED_CODELY_REAL_OK"


def objects(text):
    return [json.loads(line) for line in text.splitlines() if line.startswith("{") and line.endswith("}")]


def epoch_ms(timestamp):
    return round(datetime.fromisoformat(timestamp.replace("Z", "+00:00")).timestamp() * 1000)


def transcript_responses(path):
    if path.suffix == ".json":
        messages = json.loads(path.read_text(encoding="utf-8"))["messages"]
    else:
        messages = [row["msg"] for row in objects(path.read_text(encoding="utf-8")) if row["t"] == "put"]
    # Preserve order while picking the last copy of each message with its final tool results.
    messages = {message["id"]: message for message in messages}.values()
    pending = None
    responses = {}
    for message in messages:
        if message.get("attachmentMeta") or message.get("committed") is False:
            continue
        timestamp = epoch_ms(message["timestamp"])
        if message["type"] == "user":
            pending = timestamp
        elif message["type"] == "gemini":
            if tokens := message.get("tokens"):
                responses["codely:" + message["id"]] = {
                    "model": message["model"], "startMs": pending, "endMs": timestamp,
                    "input": tokens["input"] + tokens.get("tool", 0), "cachedInput": tokens["cached"],
                    "output": tokens["output"] + tokens.get("thoughts", 0), "reasoning": tokens.get("thoughts", 0),
                    "requestCount": 1, "final": True,
                }
                pending = None
            if timestamps := [epoch_ms(tool["timestamp"]) for tool in message.get("toolCalls", [])
                              if tool.get("timestamp")]:
                pending = max(timestamps)
    return responses


def check(condition, description):
    if not condition:
        raise RuntimeError(description)


def window_rate(records, window_end):
    output = 0.0
    for record in records:
        end = record["endMs"]
        start = record["startMs"]
        if start is None or not 0 <= end - start <= 900_000:
            continue
        start = min(start, end - 500)
        overlap = max(0, min(end, window_end) - max(start, window_end - 3000))
        output += record["output"] * overlap / (end - start) / 3
    return output


def wait_for_watch(log, watcher, predicate, seconds):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        for row in objects(log.read_text(encoding="utf-8")):
            if predicate(row):
                return row
        check(watcher.poll() is None, "The native live probe exited before it published the expected snapshot")
        time.sleep(0.1)
    raise RuntimeError("The native live probe did not publish the expected snapshot")


def run(args):
    with tempfile.TemporaryDirectory(prefix="agentspeed-codely-real-") as temporary:
        root = Path(temporary)
        work = root / "workspace"
        work.mkdir()
        (work / "marker.txt").write_text(MARKER, encoding="utf-8")
        reader_root = root / "tmp"
        reader_root.mkdir()
        native_env = {**os.environ, "CODELY_CLI_HOME": str(root)}
        cli_env = {**os.environ, "CODELY_SIDECHAT_STORAGE_DIR": str(reader_root),
                   "CODELY_SESSION_FORMAT": "json" if args.legacy else "jsonl"}
        cli_command = [
            args.cli, "--no-upm", "--telemetry=false", "--disable-next-speaker-check", "--output-format", "stream-json",
            "-p", "Use the read_file tool to read marker.txt, then reply with its exact text. Do not edit files.",
        ]
        if args.model:
            cli_command.extend(("--model", args.model))
        log = root / "watch.jsonl"
        with log.open("w", encoding="utf-8") as stream:
            watcher = subprocess.Popen([args.probe, "--watch", "180"], env=native_env,
                                       stdout=stream, stderr=subprocess.DEVNULL)
            try:
                wait_for_watch(log, watcher, lambda row: row.get("state") == "running", 15)
                cli = subprocess.run(cli_command, cwd=work, env=cli_env, stdin=subprocess.DEVNULL,
                                     capture_output=True, text=True, timeout=120, check=False)
                events = objects(cli.stdout)
                result = next((event for event in events if event.get("type") == "result"), {})
                check(cli.returncode == 0 and result.get("status") == "success", "Real model execution failed")
                answer = "".join(event["content"] for event in events
                                 if event.get("type") == "message" and event.get("role") == "assistant")
                check(MARKER in answer and result["stats"]["tool_calls"] > 0, "The model did not complete the read tool flow")
                sessions = list(reader_root.glob("*" + "/chats/" + ("session-*.json" if args.legacy else "*.jsonl")))
                check(len(sessions) == 1, "Expected one real transcript in the isolated Codely storage")
                session = sessions[0]
                expected = transcript_responses(session)
                check(len(expected) >= 2, "The transcript did not record both model calls")
                finished_at = max(record["endMs"] for record in expected.values())

                def finished_reading(row):
                    if row.get("t", 0) < finished_at:
                        return False
                    rate = window_rate(expected.values(), row["t"])
                    return any(
                        agent.get("id") == session.name and agent.get("source") == "codely"
                        and agent.get("phase") == "idle" and agent.get("live", 0) > 0
                        and math.isclose(agent["live"], rate, abs_tol=0.1)
                        for agent in row.get("agents", [])
                    )

                latest = wait_for_watch(log, watcher, finished_reading, 8)
                live_rate = next(agent["live"] for agent in latest["agents"]
                                 if agent.get("id") == session.name and agent.get("source") == "codely")
            finally:
                if watcher.poll() is None:
                    watcher.terminate()
                watcher.wait(timeout=10)

        def dump(*options):
            process = subprocess.run([args.probe, *options, "--codely", str(reader_root)], env=native_env,
                                     capture_output=True, text=True, timeout=40, check=True)
            return objects(process.stdout)

        records = [row for row in dump("--dump-today") if row.get("source") == "codely"]
        check(len(records) == len(expected), "The native probe lost or double-counted a model call")
        for record in records:
            data = expected[record["key"]]
            check(all(record.get(key) == value for key, value in data.items()), "Transcript and native probe disagree")
        input_tokens = sum(record["input"] for record in records)
        output_tokens = sum(record["output"] for record in records)
        reasoning_tokens = sum(record["reasoning"] for record in records)
        stats = result["stats"]
        check(input_tokens == stats["input_tokens"], "CLI and native probe input token totals differ")
        check(stats["output_tokens"] in (output_tokens, output_tokens - reasoning_tokens),
              "CLI and native probe output token totals differ")

        history = [row for row in dump("--dump-history") if row.get("source") == "codely"]
        measured = [record for record in records if record["startMs"] is not None
                    and 0 <= record["endMs"] - record["startMs"] <= 900_000]
        measured_ms = sum(max(500, record["endMs"] - record["startMs"]) for record in measured)
        measured_output = sum(record["output"] for record in measured)
        check(measured_ms > 0 and measured_output > 0, "No timed model output reached the native probe")
        for key, value in {"requests": len(records), "input": input_tokens, "output": output_tokens,
                           "cachedInput": sum(record["cachedInput"] for record in records),
                           "measuredMs": measured_ms, "measuredOutput": measured_output}.items():
            check(sum(row[key] for row in history) == value, f"History total differs for {key}")
        print(json.dumps({
            "format": "json" if args.legacy else "jsonl", "models": sorted({r["model"] for r in records}),
            "requests": len(records), "tools": stats["tool_calls"], "input": input_tokens, "output": output_tokens,
            "measuredMs": measured_ms, "historyTokPerSecond": round(measured_output * 1000 / measured_ms, 2),
            "liveTokPerSecond": live_rate,
        }))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("probe", type=lambda value: str(Path(value).resolve()))
    parser.add_argument("--cli", default="codely")
    parser.add_argument("--model")
    parser.add_argument("--legacy", action="store_true", help="exercise the CLI's whole-document JSON mode")
    run(parser.parse_args())
