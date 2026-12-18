# MiniMax Code — research notes

Evidence for METRICS 4.24 (issue #119). Two sources:

- **Static**: the open-source MiniMax Code monorepo (github.com/MiniMax-AI/minimax-code, `main` at commit `83d6ef82`,
  2026-12-18; root `package.json` 0.8.5, npm `@minimax-ai/code` 0.8.9 published the day before). Paths below are
  relative to that tree, line numbers at that commit.
- **Run**: `mcode exec` built from that commit (`pnpm build`, Node 22), with a BYOK OpenAI-compatible provider pointed
  at a local mock server, `MINIMAX_DATA_DIR` and `HOME` in a scratch folder, the repository's own
  `test/network-deny.mjs` preloaded (the CLI's model-catalog fetch was refused in-process; no socket left the
  machine) and no sign-in. Scenarios: one turn with a tool call (`read`) and a final answer with thinking; a second
  turn (`--continue`) whose first step starts a `task` sub-agent (`explore`, one `read`, an answer) and whose last step
  answers; HTTP 500 on every request; a stream cut after three chunks; SIGINT mid-stream. Each scenario ran twice,
  with and without `--diagnostics-dir`; the mock logged its own times (request arrival, first chunk, end).

Not run: the interactive TUI, `mcode acp`, programmatic tool calling (the run used `--no-ptc`; it is on by default),
the desktop app (closed source; its local mode embeds the same runtime), MiniMax's managed models (no account).

## Folders

| Folder | Value | Source |
| --- | --- | --- |
| Data folder | `$MINIMAX_DATA_DIR` (trimmed, not empty), else `$MAVIS_DATA_DIR` (trimmed, not empty), else `~/.minimax` | `packages/tui/src/runtime/data-dir.ts:51-64`, `packages/config/src/data-dir.ts:8,43-45`, `packages/config/src/config.ts:1450-1454` |
| Profile data folder | `~/.minimax-<profile>` for `--profile <p>` or `$MINIMAX_PROFILE`; `default` names `~/.minimax`; a data-folder override wins over the profile | `packages/config/src/data-dir.ts:39-45`, `packages/tui/src/runtime/data-dir.ts:41-49,95-118`, `packages/tui/src/runtime/profile.ts:1,33-55` |
| Profile names | `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`, no `..`, not ending in `.`, no Windows device name | `packages/tui/src/runtime/profile.ts:1-2,33-45` |
| Legacy | `~/.mavis` (and `~/.mavis-<profile>`) is moved to `~/.minimax` and left as a symbolic link (a junction on Windows) | `packages/config/src/data-dir.ts:9,86-93,329-437` |
| Runtime database | `<data>/v2/sqlite/runtime-state.sqlite` | `packages/shared/src/local-runtime-paths.ts:64-72`, `packages/local-runtime-v2/src/infra/db/client.ts:48-49` |
| Canonical history | `<data>/v2/sessions/<UTC yyyy>/<MM>/<dd>/<HH-mm-ss-SSS>-session_<base64url(id)>/messages.jsonl`, `manifest.json`, `llm-call.json` | `.../messages/history/session-history-paths.ts:56-124,221-225` |
| Program folder of the installer | `~/.minimax-code` (`%USERPROFILE%\.minimax-code`), the npm package plus launchers; no user data | `README.md:174,209`, `docs/installation.md:85-87` |

`~` is `os.homedir()`: `%USERPROFILE%` on Windows. The run's data folder held `config.yaml`, `v2/sqlite/runtime-state.sqlite`
(+ `-wal`, `-shm`), `v2/sqlite/backups/runtime-state-before-v2-migration-<ms>-<uuid>.sqlite` (an empty copy taken at the
first migration), `v2/sessions/…`, `bunny/data/bunny.sqlite` (the built-in assistant's metadata), `background-tasks/`
and observability logs. The database files `session-index.sqlite`, `usage-state.sqlite` and `legacy-import.sqlite`
are named by the layout contract (`local-runtime-paths.ts:73-75`) but nothing opens them.

The desktop app (Electron; earlier "MiniMax Agent") runs the same `local-runtime-v2` for its local mode. That it uses
`~/.minimax` comes from MiniMax's FAQ and the Homebrew cask's `zap` list, cited by the issue #119 research; **not
verified with the app**. Its cloud tasks run in MiniMax's cloud and are not stored locally (MiniMax's task docs).

## The database

Unencrypted SQLite (better-sqlite3), `journal_mode = WAL`, `busy_timeout = 5000`, `journal_size_limit` 64 MiB,
incremental auto-vacuum on new files (`client.ts:58-80`). The run's database was never checkpointed while the CLI ran:
main file 1.4 MB, `-wal` 4.1 MB at exit — a reader that skips the `-wal` misses everything recent.

Tables read by METRICS 4.24 (from `sqlite_master` of the run's database; the frozen DDL is
`.../migrations/session/migration-0006-session-storage-ddl.ts:2-31,82-92,147-162,172-188`, later migrations add columns,
e.g. `history_relative_dir`):

```sql
CREATE TABLE local_runtime_message_rows (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
  msg_id TEXT NOT NULL, role TEXT, turn_id TEXT, created_at_ms INTEGER NOT NULL, data_json TEXT NOT NULL,
  "source" TEXT, "source_context_json" TEXT, UNIQUE(session_id, msg_id));
CREATE TABLE local_runtime_token_usage (id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
  agent_name TEXT NOT NULL, framework_type TEXT NOT NULL, turn_id TEXT, model TEXT, ts INTEGER NOT NULL,
  input_tokens INTEGER NOT NULL, output_tokens INTEGER NOT NULL, reasoning_tokens INTEGER NOT NULL,
  cache_read_tokens INTEGER NOT NULL, cache_write_tokens INTEGER NOT NULL, cost_usd REAL, raw TEXT);
CREATE TABLE local_runtime_sessions (session_id TEXT PRIMARY KEY, record_json TEXT NOT NULL, updated_at_ms INTEGER NOT NULL,
  "columnar_version" …, "agent_name" TEXT, "runtime" TEXT, "session_type" TEXT, "status" TEXT, "archived" …,
  "visibility" …, "session_kind" …, "purpose" TEXT, "purpose_kind" …, "origin_cron_id" TEXT, "parent_session_id" TEXT,
  "workspace_dir" TEXT, "project_workspace_dir" TEXT, "is_default_workspace" …, "title" TEXT, "created_at_ms" INTEGER,
  "error_message" TEXT, "error_code" INTEGER, "extra_data_json" TEXT NOT NULL DEFAULT '{}', "project_id" INTEGER,
  history_relative_dir TEXT);
CREATE TABLE local_runtime_turn_ingress (turn_id TEXT PRIMARY KEY, session_id TEXT NOT NULL, source TEXT NOT NULL, …,
  status TEXT NOT NULL CHECK (status IN ('accepted', 'completed', 'failed', 'aborted')),
  accepted_at_ms INTEGER NOT NULL, accepted_sequence INTEGER, completed_at_ms INTEGER, …);
```

### Message rows (the display store)

- Only complete `AgentMessage` frames (`RespData.type == 2`) become rows (`.../session-system/agent-projection.ts:116-153,
  910-921`); streaming chunks do not, and an assistant message with `finish_reason == "error"` is not written (`:119,931-933`).
  An aborted stream writes no assistant message at all (`packages/agent-core/src/event-bridge/bridge.ts:728-737`).
- Upsert on `(session_id, msg_id)`: a second write replaces `role`, `turn_id`, `created_at_ms` and `data_json` and keeps
  the row's `id` (`.../messages/repo/drizzle.ts:905-925`). `created_at_ms` is the message's own `timestamp`
  (`.../messages/repo/codec.ts:24-41`).
- A finished assistant message is built with `timestamp = now`, `msg_type` 2 when it has tool calls (else 1), and a
  `usage` object that is always present — the provider's numbers, or `{total_tokens: 0, context_window}` when the
  provider gave none (`packages/agent-core/src/event-bridge/converters.ts:108-131`, `bridge.ts:854-866`). Without tool
  calls it is emitted at `message_end` (`bridge.ts:764-786`); with tool calls it is held until the last
  `tool_execution_end` and emitted then (`bridge.ts:788-806,1324-1361`). The code says so too
  (`.../messages/query/canonical-assistant-boundaries.ts:21-30`).
- `usage`: `input_tokens` and `output_tokens` (pi's `input` and `output`), `cache_read` and `cache_write` only when above
  0 (`converters.ts:415-453`), and with `includeDetailedUsage`: `request_duration_ms` (when above 0) and
  `decode_duration_ms` (`bridge.ts:848-866`).
  - `request_duration_ms` = end of the provider stream (`stream.result()` settled) − the start of the metrics wrapper
    around the provider call, per physical request (`packages/agent-core/src/pi-turn-runner/metrics.ts:648-660,1438-1459`).
  - `decode_duration_ms` = message end − the first non-empty text, thinking or tool-call delta, or `thinking_start`
    (`bridge.ts:440-448,470-478,850-853`).
  - `includeDetailedUsage` is on unless the runtime runs the command-line policy without the TUI policy
    (`packages/harness/src/agent-host/execution/executor.ts:523-526`). Every `mcode` entry point (TUI, `exec`, `acp`)
    creates the embedded runtime with `runtimeOwnerKind 'tui'` (`packages/tui/src/runtime/embedded-host.ts:103`;
    `run-exec-command.ts:9,52`, `run-acp-command.ts:16`), which sets both policies (`packages/local-runtime-v2/src/
    services.ts:1337-1344`); the desktop app sets neither. So all of them write both durations. (The issue #119
    research said `exec` and `acp` write none; the run disproves it for `exec`.)
- Programmatic tool calling (on by default for the TUI and `exec`, `packages/tui/src/runtime/lifecycle.ts:97-101`):
  while a `run_code` call runs, its child tool calls are written as an assistant row with the step's `msg_id`,
  `tool_calls` and no `usage` (`.../messages/ptc/display-tool-calls.ts:11-35`); the finished message later replaces it
  in place (same `id`). Not observed (the run used `--no-ptc`).
- Other rows: the user's message (`role` `user`; a queued message not yet delivered has `kind` `undelivered_user`,
  `.../messages/repo/contract.ts:92`, and is deleted when delivered); event rows with `role` null and `msg_type` 3
  (`subagent.execution` facts in both sessions; `execution.diagnostic` rows only with `--diagnostics-dir`); frames with
  a `kind` (`compaction_start`, `compaction`, `compaction_failed`, `advisor_review`, `packages/agent-core/src/protocol/
  agent-message.ts:105-110`), which are not model steps of the session.
- Deletions: a rewind deletes the rows from a point on and the token rows of the affected turns
  (`.../messages/rewind/transaction.ts:30-53`); an output retry deletes the discarded attempt's assistant rows
  (`agent-projection.ts:475-503`). The run's tables had gaps in `id` (rows written and deleted while it ran).

### Token rows

`recordCommittedPiUsage` writes one row per assistant message of a committed `messageDelta` whose normalized usage is
not all zero (`.../session-system/usage/pi-usage.ts:39-87,158-181`; `packages/harness/src/agent-host/history/
committed-history-writer.ts:424-441`): `ts` = the pi message's `timestamp`, `model` = `<provider>/<model id>` of the
turn's execution model (`owner.ts:888-913`, `.../model-system/resolution/model-key.ts:44-46,64-69`), `reasoning_tokens`
= `usage.reasoning`, which pi never sets (`third_party/pi-mono/packages/ai/src/types.ts:290-308`): always 0. `cost_usd`
was 0 for the BYOK model. A tool-call step is committed at its end, a step without tool calls a few milliseconds after
its message row. Failed, cut and aborted requests wrote no row.

pi takes the message `timestamp` with `Date.now()` before it builds and sends the request
(`third_party/pi-mono/packages/ai/src/providers/openai-completions.ts:136-152`, `anthropic.ts:555`). pi's `input`
excludes cache reads and writes: OpenAI-format `input = prompt_tokens − cached_tokens − cache_write_tokens`
(`openai-completions.ts:1053-1085`); Anthropic-format `input_tokens` already excludes them (`anthropic.ts:621-623,759-765`).
`output` includes reasoning (`openai-completions.ts:1075`).

Model keys: the managed provider id is `minimax`, the API-key provider `minimax_api`, BYOK providers
`custom_provider:<name>` (`packages/config/src/model-availability.ts:21-23`); keys split at the first `/`
(`model-key.ts:33-42`). The run's key was `custom_provider:fixture/fixture-model`; `messages.jsonl` had
`"provider": "custom_provider:fixture", "model": "fixture-model"`. The managed keys (`minimax/MiniMax-M4` …) are read from
the code, not observed.

## The run, per call

Times are Unix ms minus 1797611000000 (diagnostics run). `ts` equals `messages.jsonl`'s `message.timestamp` in all
12 calls of both runs; `created_at_ms` equals `data_json.timestamp` in every row.

| Call | Mock arrival / first chunk / end | `ts` | Row time | `R` | `D` |
| --- | --- | ---: | ---: | ---: | ---: |
| A: `read` call | 70236 / 70639 / 70945 | 70228 | 70978 (+33 after the end: the tool) | 737 | 310 |
| A: answer with thinking | 71005 / 71407 / 71958 | 71004 | 71962 (+4) | 956 | 552 |
| B: `task` call | 72962 / 73364 / 73669 | 72956 | 75581 (+1912: the whole sub-agent) | 733 | 308 |
| sub-agent: `read` call | 73853 / 74254 / 74559 | 73850 | 74587 (+28) | 716 | 307 |
| sub-agent: answer with thinking | 74600 / 75001 / 75551 | 74598 | 75553 (+2) | 954 | 549 |
| B: answer | 75606 / 76008 / 76374 | 75605 | 76378 (+4) | 772 | 366 |

With METRICS 4.24's rules (a step with tool calls: `start = ts`, `end = ts + R`; without: `end` = row time,
`start = end − R`; `first = end − D`), over both runs: `start` is 8 ms before to 1 ms after the mock's arrival, `end`
1–20 ms after the mock's end, `first` 1–17 ms after its first chunk. The row time of a tool-call step is 28 ms to
1.9 s after its end.

Tokens: each call's message row and token row carried the same `input_tokens`, `output_tokens`, `cache_read`
(`cache_read_tokens`) and `cache_write` (`cache_write_tokens`), distinct per call; the last call's 77 cache-written
tokens appeared as `cache_write` 77 with `input_tokens` 9721 (= 16101 prompt − 6303 cached − 77 written).
The mock's `completion_tokens_details.reasoning_tokens` was stored nowhere.

Sessions: the main session (`session_type` `branch`, `session_kind` `conversation`, `parent_session_id` null) and the
sub-agent (`session_kind` `task`, `agent_name` `explore`, `parent_session_id` = the main session, `purpose`
`local-task:<turn>:<call>`), each with `workspace_dir` = the working folder, `extra_data_json.effectiveModel`
`custom_provider:fixture/fixture-model`, and `updated_at_ms` = its turn's end. The sub-agent's turn has its own
`local_runtime_turn_ingress` row. Turn ingress: `completed` for the two turns; `aborted` (HTTP 500 until the 60 s
timeout; SIGINT) and `failed` (stream cut), each with `completed_at_ms`, and no assistant or token row.

## Not read, and why

- `messages.jsonl`: the same calls with `message.timestamp` (= `ts`), `model`, `provider`, `responseModel` and usage,
  but without durations; the database has everything, in one place, with a change signal (`-wal`).
- `llm-call.json`: the request envelope (system prompt, tools) of the latest call.
- `config.yaml`, auth files, `bunny.sqlite`, backups, observability logs.

## What would settle the open points

- A real database from the TUI with a managed model: the `model` key of token rows, PTC snapshot rows being replaced.
- The desktop app on macOS and Windows: that `~/.minimax/v2/sqlite/runtime-state.sqlite` receives its local sessions,
  and which process makes the model calls (traffic).
- Per session: the sums of the calls against `/usage` in the TUI.
