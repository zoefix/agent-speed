# OpenBitFun — research notes

Evidence for METRICS 4.21. Two sources:

- **Static**: the source of OpenBitFun v1.0.12 (github.com/openBitFun/OpenBitFun, tag `v1.0.12`, commit `447d8fe`,
  2026-11-21), compared with v1.0.1–v1.0.11 and `main` (`ca2027ac`). Paths below are relative to that tree.
- **Run**: the official `openbitfun-cli-1.0.12-x86_64-unknown-linux-gnu` (sha256
  `b3fd2b2a…b0abe`, matching the published checksum) on Debian, in a container without network, against a local mock
  server for each wire format (OpenAI Chat Completions, Responses, Anthropic Messages, Gemini), 16 scenarios: one
  round, a tool round then an answer, SIGINT and SIGTERM mid-stream, HTTP 500 once, a dropped stream, HTTP 500 forever,
  a sub-agent (sequential and concurrent with its parent), request tracing `usage_only` and `full`, two turns. Every
  file was snapshotted every 0.3 s and every write logged with inotify; the mock logged its own times.

The desktop app was not run. Its folders are the same as the CLI's (one process-wide `PathManager`); its UI writes
round checkpoints the CLI does not (below), read from the source.

## Folders

| Folder | Default | Override | Source |
| --- | --- | --- | --- |
| User data folder `<U>` | `dirs::config_dir()/openbitfun`: macOS `~/Library/Application Support/openbitfun`, Windows `%APPDATA%\openbitfun`, Linux `$XDG_CONFIG_HOME/openbitfun` (absolute) else `~/.config/openbitfun` | `OPENBITFUN_USER_ROOT` (test builds also `OPENBITFUN_E2E_USER_ROOT`); empty counts as unset | `src/crates/assembly/core/src/infrastructure/app_paths/path_manager.rs:101-116` |
| Home `<H>` | `~/.openbitfun` (`%USERPROFILE%\.openbitfun`) | `OPENBITFUN_HOME` (tests `OPENBITFUN_E2E_HOME`) | same file `:118-130` |

- `<U>/data/token_usage/records/model-attempts/<YYYY-MM-DD>.json`: the usage ledger, one record per model request
  attempt (1.0.7+, 2026-10-21; unchanged through `main` but for one optional context field).
- `<U>/data/token_usage/records/<YYYY-MM-DD>.json`: the "compatibility projection" of the same records, plus records
  without request context (1.0.6 and earlier, and the image-analysis tool in every version).
- `<U>/data/token_usage/model_stats.json`: running totals per model, rewritten in place. Not read.
- `<U>/config/app.json`: the configuration, with every model's API key in clear text. **Never read.**
- `<H>/projects/<key>/sessions/<session id>/`: one session — `metadata.json`, `turns/turn-NNNN.json`, snapshots,
  state. `<key>` is a 24-hex hash of the workspace path (older builds: a path slug, renamed lazily), so the reader
  enumerates `projects/*/sessions/*/` rather than computing keys. `sessions/index.json` lists top-level sessions only
  (the run: sub-agents are missing from it).
- Inside the user's project, `.openbitfun/` holds configuration only.

## The ledger

`{"version": 1, "records": [...]}` (projection: `{"records": [...]}`), compact JSON written whole through a temp file
`.<name>.<pid>.<ns>.<n>.tmp` and a rename, under a sidecar `<name>.lock` (OS lock). On Windows `ReplaceFileW` fails
while another handle lacks delete sharing; after ~0.9 s of retries the write errors and that attempt's record is lost
(a warning only), so readers open with read, write and delete sharing and close at once.

A record (`src/crates/services/services-core/src/token_usage/types.rs:105-132`; keys alphabetical on disk):

```json
{"cache_write_tokens": 0, "cached_tokens": 20412, "cached_tokens_available": true,
 "effective_model_name": "mock-speed-1", "input_tokens": 24818, "is_subagent": false,
 "model_config_id": "mock-primary", "output_tokens": 1590, "session_id": "d6ad426b-…",
 "timestamp": "2026-11-29T01:48:23.015384223Z",
 "token_details": {"cachedContentTokenCount": 20412,
   "openbitfunModelRequest": {"attemptId": "<roundId>:attempt:1", "attemptIndex": 1, "authentication": "api_key",
     "channel": {"bindingFingerprint": "…", "modelConfigId": "mock-primary", "name": "Mock Speed Model", "protocol": "openai"},
     "outcome": "completed", "requestedModel": "mock-speed-1", "roundId": "6f0c…", "startedAt": "2026-11-29T01:48:23.015384223Z",
     "usageKnown": true, "version": 1}},
 "total_tokens": 26408, "turn_id": "339eaeb9-…"}
```

- One record per attempt, written once right after the attempt ends (success, failure, cancel), never changed.
  `timestamp` = context `startedAt` = the attempt's start, taken immediately before the request is sent
  (`src/crates/assembly/core/src/agentic/execution/round_executor.rs:1062,1110`). No end time is stored.
- File date = the UTC date of `timestamp` (`token_usage/service.rs:974-976`).
- Identity `attemptId` = `<roundId>:attempt:<n>`; the writer refuses duplicates in `model-attempts` and copies
  projection-only records into it ("promotion"). OpenBitFun's own reader merges both files by `attemptId`.
- `outcome`: `completed`, `failed` (send or stream error; also an accepted partial recovery), `cancelled`. A failed or
  cancelled attempt without usage has `usageKnown: false` and every counter 0. Run: SIGINT discarded the 16 streamed
  chunks and wrote a cancelled zero record; HTTP 500 and a dropped stream each wrote a failed zero record and the retry
  a completed one; HTTP 500 forever wrote 10 failed records (back-off 0.5…30 s, ~124 s).
- Token mapping (run, all four formats): `input_tokens` includes cache reads and writes (Anthropic's three fields are
  summed), `cached_tokens` = reads, `cache_write_tokens` = writes (Responses, Anthropic), `output_tokens` includes
  reasoning only for Gemini (`thoughtsTokenCount` added; `token_details.reasoningTokenCount` holds it). OpenAI Chat
  and Responses reasoning counts are dropped: OpenBitFun stores `completion_tokens` / `output_tokens` as sent, which
  for those APIs already include reasoning.
- Model: `requestedModel` = `effective_model_name` = the wire model of the user's model configuration;
  `responseModel` (optional) = what the provider echoed. `channel.protocol` is the wire format, `channel.name` the
  user's label: neither names a vendor. `authentication: "subscription"` with `account.provider` = a plan billed
  through another product's account (`account.*` ids are never read).
- Not in the ledger: the session-title request (run: request 1 of every new session) and other helper calls
  (insights, memories); external agents hosted by OpenBitFun (Claude Code, Codex, … adapters) log in their own folders.
- No retention found; deleting a session leaves its records. `clear_all_stats` (deletes `records/`) has no caller in
  1.0.12.

## Turns and rounds

`turns/turn-NNNN.json` (`{:04}`, more digits past 9999): `{"schema_version": 2, "turnId", "turnIndex", "sessionId",
"startTime", "endTime", "status", "modelRounds": [...], "userMessage": <content>, ...}`; times are Unix ms, `*Ms` are
durations. Turn `status`: `inprogress`, `completed`, `error`, `cancelled` (an interrupted turn can be reopened).
A round (`src/crates/services/services-core/src/session/types.rs:747-844`): `id` (= the ledger `roundId`), `status`,
`startTime`, `endTime`, `durationMs`, `firstChunkMs`, `firstVisibleOutputMs`, `streamDurationMs`, `ttftMs` (1.0.8+),
`attemptCount`, `effectiveModelName`, plus text, thinking and tool items (content). No round tokens.

Timing of a round (`round_executor.rs:1333-1363,1899-1905`), all of its **last (accepted) attempt** except
`durationMs` and `attemptCount`:

| Field | From → to |
| --- | --- |
| `ttftMs` | request sent → first visible output (text, thinking or tool-call fragment) |
| `firstVisibleOutputMs` | stream opened → first visible output |
| `firstChunkMs` | stream opened → first SSE chunk |
| `streamDurationMs` | stream opened → stream end (before usage is stored) |
| `durationMs` | round start → round end, all attempts and back-off included |

So for the accepted attempt (`attemptIndex == attemptCount`): first output = `startedAt + ttftMs`, stream end =
`startedAt + ttftMs − firstVisibleOutputMs + streamDurationMs`. Run check, every completed round of every scenario
(retries, sub-agents, concurrent parent and child): both instants equal the mock's first chunk and end of stream within
1 ms (`a`: start 03.015, predicted first 03.619 / end 07.632; mock 03.620 / 07.633).

How rounds reach the file:

- **Desktop**: the UI adds a round `status: "streaming"` with `startTime = Date.now()` at `ModelRoundStarted` and saves
  within 0.5 s; while streaming it saves at most every 2 s; at `ModelRoundCompleted` it sets `completed`, `endTime =
  startTime + durationMs` and the timing fields (`src/web-ui/src/flow_chat/services/flow-chat-manager/EventHandlerModule.ts:2483-2675`,
  `PersistenceModule.ts:23,184-268`). Round statuses written: `pending`, `streaming`, `completed`, `cancelled`,
  `rejected`, `error`, `pending_confirmation`.
- **CLI**: the turn file is written at turn start (`inprogress`, `modelRounds: []`) and at turn end only; then every
  round's `startTime`, `endTime` and `timestamp` equal the turn's end (run: all scenarios), or the turn's start when a
  sub-agent spawn rewrote the parent turn mid-turn. Round timing fields exist since 1.0.9. Nothing changes while a
  response streams (run: no data file touched between first and last chunk).

## metadata.json

`{"schema_version": 2, "sessionId", "sessionKind" (standard | subagent | ephemeral_child), "createdAt",
"lastActiveAt", "lastFinishedAt", "lastTurn": {"turnId", "turnIndex", "status", "endTime"}, "currentContextUsage":
{"turnId", "inputTokens", "outputTokens", "totalTokens", "timestamp", "source"}, "relationship": {"kind",
"parentSessionId", ...}, "workspacePath", "sessionName" (content), "todos" (content), ...}` (camelCase; written through a
temp file and a rename).

- Rewritten at turn start, after every attempt with usage and at turn end. `currentContextUsage` is the latest
  attempt's `input_tokens` and `output_tokens` with `timestamp` = when it was stored (`source: "model_request"`). Run:
  every completed record of every scenario was matched by one value, 2–6 ms after the mock's end of stream.
- Sub-agents: own session folder beside the parent, `sessionKind: "subagent"`, `relationship.kind: "subagent"`,
  `relationship.parentSessionId`; their records have `is_subagent: true`. Parent and child can stream at once.
- `ephemeral_child` sessions and temporary conversations are not written to disk, but their attempts are in the ledger.
- SIGTERM leaves `lastTurn.status` and the turn file `inprogress` for good, without a record (run).

## Request traces

`app.logging.model_exchange_tracing.mode` = `off` (default) | `usage_only` | `full`; per attempt
`sessions/<id>/request-traces/request-NNNNNN.json` with start and end times. Off by default, and `full` holds content:
not read.

## Pull request #75

The earlier proposal read only the projection files, ignored `OPENBITFUN_USER_ROOT`, took the wire protocol for a
provider, measured whole rounds by `durationMs` (retries and back-off included) and dropped a round when any attempt
lacked usage, used round `endTime` as the clock (the CLI's are all the turn's end) and saw no generating phase on the
CLI. METRICS 4.21 reads both files, measures the accepted attempt from the ledger's start time and the round's
stream timing, and takes the CLI's live round end from `currentContextUsage`.
