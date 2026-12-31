# Pi (Pi Coding Agent) — research notes

Read from the source of `earendil-works/pi` at `d5b3de22d0e24a3e9c38a9410d3329b099717283` (2026-10-25; npm
`@earendil-works/pi-coding-agent` 1.4.0, formerly `@mariozechner/pi-coding-agent` and the repository
`badlogic/pi-mono`) and from the published npm type declarations. Requested in GitHub issue #12. No real Pi session
file was read; the parser rules are derived from the writer's code and checked on synthetic fixtures
(`spec/tools/pi_fixtures.py`).

## Summary

- Pi is the upstream of omp (METRICS 4.7). The session format is the same JSONL family (session version 3), so the
  rules of 4.7 apply with the differences of METRICS 4.13: the root, `durationMs` instead of `duration`, `usage.reasoning`
  instead of `usage.reasoningTokens`, and four kinds of side usage that Pi's own totals count.
- Roots: `<agent dir>/sessions` (`$PI_CODING_AGENT_DIR`, else `~/.pi/agent`) with one folder per working directory
  (`--<cwd with / \ : replaced by ->--`) and one file per session (`<ISO timestamp with : and . replaced by
  ->_<uuid>.jsonl`); a custom session folder (`--session-dir`, `$PI_CODING_AGENT_SESSION_DIR`, `sessionDir` in
  `<agent dir>/settings.json`) holds the session files directly.
- Writes: nothing until the session has a user or assistant message, then the whole history at once (`wx`), then one
  `appendFileSync` per entry. A message is appended at its `message_end`: a user prompt before its request, an
  assistant message once, complete, after its stream, a tool result when the tool finished. No record exists while a
  request is in flight; partial output is never written.
- Timing: `message.timestamp` is the request start (Unix ms); `message.durationMs` (pi-ai 0.99+, monotonic) runs from
  it to the end of the response. Older messages have no `durationMs`; their end is the entry `timestamp`, a few
  milliseconds after the stream ended.
- Totals (`footer.ts`, `getSessionStats`): assistant `usage`, `usage` entries (side calls such as `cache_warm`),
  `toolResult.usage` (model usage of a tool's own execution) and the `usage` of `compaction` and `branch_summary`
  entries. Agent Speed counts the same four.
- Effort: assistant messages carry `thinkingLevel` (Pi's level: `off`, `minimal`, `low`, `medium`, `high`, `xhigh`,
  `max`) and `providerThinkingLevel` (pi-ai 0.99+); `thinking_level_change` entries record selections.
- No sub-agents in Pi itself (`README.md` 19); packages may add them. Forks (`/fork`, `/tree` branches,
  `forkFrom`) write a new file with a fresh header and copy the source entries with their `id` and `timestamp`.
- Process: Node.js 22.19+. The installers put a launcher at `<agent dir>/bin/pi` that `exec`s
  `<agent dir>/install/releases/<version>/node_modules/.bin/pi`; npm installs `@earendil-works/pi-coding-agent`
  globally. Either way the process is `node …/@earendil-works/pi-coding-agent/dist/bundle/cli.js`, which sets
  `process.title = "pi"`; release binaries built by `scripts/build-binaries.sh` are named `pi`.

## Evidence

| Fact | Where (repository paths at the commit above) |
| --- | --- |
| Agent dir `$PI_CODING_AGENT_DIR`, else `~/.pi/agent`; sessions `<agent dir>/sessions`; `PI_CODING_AGENT_SESSION_DIR` | `packages/coding-agent/src/config.ts` 581–650 (`ENV_AGENT_DIR`, `ENV_SESSION_DIR`, `getAgentDir`, `getSessionsDir`) |
| Bucket folder `--<cwd>--` | `packages/coding-agent/src/core/session-manager.ts` 589–593 |
| A custom session folder (`--session-dir`, `$PI_CODING_AGENT_SESSION_DIR`, `sessionDir` in settings.json) holds the files directly, no bucket folders | `packages/coding-agent/src/main.ts` 691–695; `core/settings-manager.ts` 690–693; `session-manager.ts` 1755–1756, 1932–1951 |
| File name `<timestamp>_<sessionId>.jsonl` | `session-manager.ts` 1079–1080, 1672–1673, 1844–1845 |
| Header `{type:"session", version, id, timestamp (ISO), cwd, parentSession?}`, version 3 | `session-manager.ts` 41–50 |
| Entries `{type, id (8 hex chars of a UUID), parentId, timestamp (ISO)}` | `session-manager.ts` 57–62, 277–284 |
| Entry types `message`, `thinking_level_change`, `model_change`, `usage`, `compaction`, `branch_summary`, `custom`, `custom_message`, `context_edit`, `label`, `session_info` | `session-manager.ts` 64–200 |
| `usage` entry `{kind, provider, model, usage, note?}`; kind `cache_warm` | `session-manager.ts` 79–89, 1244–1250; `core/cache-warmer.ts` 343 |
| `compaction.usage`, `branch_summary.usage` | `session-manager.ts` 91–122 |
| First write when a user or assistant message exists, then appends | `session-manager.ts` 1166–1188 |
| Messages appended at `message_end` | `core/agent-session.ts` 1147–1165 |
| Forks copy entries under a fresh header | `session-manager.ts` 1640–1700, 1836–1866 |
| `AssistantMessage`: `api`, `provider`, `model`, `responseModel?`, `responseId?`, `providerThinkingLevel?`, `thinkingLevel?`, `usage`, `stopReason`, `timestamp` (request start), `durationMs?` | `packages/ai/src/types.ts` 585–616 |
| `Usage`: `input` (non-cached), `output` (includes reasoning), `cacheRead`, `cacheWrite`, `cacheWrite1h?` (subset of `cacheWrite`), `reasoning?` (subset of `output`), `totalTokens`, `cost` | `types.ts` 459–487 |
| `StopReason`: `pending`, `stop`, `length`, `toolUse`, `error`, `aborted`, `deferred` | `types.ts` 489 |
| Tool calls are content blocks `{type:"toolCall", id, name, arguments}` | `types.ts` 444–448 |
| `toolResult` `{toolCallId, toolName, isError, timestamp, usage?, durationMs?}` | `types.ts` 640–656 |
| Pi's totals add assistant, `usage`, `toolResult.usage`, `compaction`/`branch_summary` usage | `modes/interactive/components/footer.ts` 124–138; `core/agent-session.ts` 4243–4275 |
| `durationMs` and `thinkingLevel` from pi-ai 0.99.0 (absent in 0.87.1); `usage` entries in coding-agent 1.0.0 | npm type declarations of `@earendil-works/pi-ai` and `@earendil-works/pi-coding-agent` |
| Thinking levels `off` … `max` | `packages/ai/src/models.ts` 1259 |
| No built-in sub-agents | `README.md` 19 |
| Installers, launcher, Node.js requirement | `README.md` 25–43; `https://pi.dev/install.sh` (launcher written by `write_managed_install_launcher`) |
| `process.title = "pi"` | `packages/coding-agent/src/cli/setup.ts` 5 |

## PI-Desktop

Read from the source of `vastsa/PI-Desktop` (LGPL-3.0) at `fc88b1a897bc33767bdb6d537d8c84095b822bb2` (2026-12-31,
v0.26.0-beta.2) and, for the fields older versions write, at the tag v0.24.0. Requested in GitHub issue #138, whose
reporter runs 0.24.0 on Windows 11 and made a synthetic session with its totals
(`spec/fixtures/pi-desktop/data/sessions/9f3c1a52-6c1e-4f0a-9a1d-2b7c4d5e6f70.jsonl`). No real transcript was read.

- PI-Desktop runs Pi's agent loop (`@earendil-works/pi-agent-core`) in a Node sidecar and keeps its sessions itself, in
  `<data>/sessions/<id>.jsonl`; a Rust host writes them and keeps `<data>/pi.sqlite` (projects, session settings, a
  usage ledger per turn).
- A row has the time its stream or tool began and durations beside it; only 0.25 and later record each request's own
  duration, first token and stop reason (`usage.modelCall`).
- The transcripts were chosen over the ledger: `turns.usage_json` is one merged sum per turn without a time per request.
  The ledger has more calls (replaced attempts, silent re-runs, cache warming, code-mode calls, sub-agents'
  compactions); METRICS 4.13 lists them as not counted.

| Fact | Where (repository paths at the commit above) |
| --- | --- |
| Data folder `$PI_DESKTOP_DATA_DIR`, else `~/.pi-desktop`; development builds `~/.pi-desktop-dev` | `apps/desktop/electron/main/data-paths.ts` 12–90 |
| Relocation pointer `storage-location.json` `{version, roots: {data, browser}, backups}` in Electron's app data folder; not used when the variable is set; the old folder stays as a backup | `apps/desktop/electron/main/storage/preferences.ts` 5–35; `storage/bootstrap.ts` 32, 104 |
| `pi-host` uses `$PI_DESKTOP_DATA_DIR`, else `~/.pi-desktop` | `apps/pi-host/src/config.ts` 85 |
| Files `<id>.jsonl`, `<id>.inflight.json`, `<id>.jsonl.layout`; retired `<id>.revisions.jsonl` | `crates/host-core/src/transcripts.rs` 7–17, 1581–1592; `transcripts/layout.rs` |
| Header `{type:"session", schema, sessionId, createdAt}`, schema 2; `storage` when no header is known; schema 1 rewritten at the next append | `transcripts.rs` 42, 117–122, 929–1000; `transcripts/binary_migration.rs` |
| Rows `message` `{id, role, toolName?, isError?, blocks, meta?, createdAt}`, `compaction` `{id, usage?, modelId?, createdAt, …}`, `tool_review_state` | `transcripts.rs` 47–115 |
| `meta` and the `tool_call` block | `crates/host-core/src/sessions.rs` 425–560 (`ui_to_record`); `sessions/usage.rs` 34 |
| Appends, updates of the last row, rewrites through a temporary file | `transcripts.rs` 929–985, 1453 (`update_message`); `transcripts/cut.rs` |
| A fork gets new row, call and compaction ids and keeps times and usage | `sessions.rs` 956 (`clone_records_for_fork`), 1774 (`fork_session_through`) |
| An assistant row's `createdAt` is `message_start`, reset by a retry inside the row | `packages/agent-runtime/src/runtime.ts` 8203–8262; `subagent.ts` 834 |
| `responseDurationMs` is pi-ai's `durationMs` from the request start, else the stream; `modelStreamDurationMs` the streams' sum | `runtime.ts` 8440–8453, 8619–8660, 8863–8885 |
| `modelCall` `{durationMs, firstTokenMs, stopReason}`, measured from the dispatch; `operationId` per request | `packages/agent-runtime/src/request-usage.ts`; `packages/shared/src/types/messages.ts` 22–54 |
| `inputTokens` excludes caches, `outputTokens` includes reasoning, `totalTokens` is their sum with the caches | `packages/agent-runtime/src/agent-messages.ts` 66–110; `packages/shared/src/message-usage.ts` 11–16 |
| Which rows are written, and when (assistant and tool rows at their end, a `Task` row again when its sub-agent settles) | `apps/desktop/electron/main/runtime/event-persistence.ts` 300–470 |
| Sub-agents' rows carry the `Task` call (`parentToolCallId`); a running `Task` has `details.status` `running` | `packages/shared/src/tool-call-lineage.ts`; `packages/agent-runtime/src/background-handoff.ts` 17–25; `subagent-scheduler.ts` 38 |
| Image requests' usage in `details.operations[].usage` | `packages/shared/src/event-usage.ts` 11–27; `apps/desktop/electron/main/services/image-generation-service.ts` 107–135 |
| PI-Desktop's own rate `outputTokens * 1000 / durationMs` | `packages/shared/src/model-statistics.ts` 24–67 |
| Sessions of Pi's own folder are continued there, not copied | `docs/adr/0254-native-pi-session-continuation.md` |
| `sessions.thinking_level`, `sessions.project_id` → `projects.path` | `crates/host-core/src/db/migrations.rs` 775–790 |
| The agent process: the app's executable as Node on `agent-runtime/sidecar.js` (`--use-system-ca` first on Windows and Linux); the Rust host `pi-desktop-host-core` runs the tools | `apps/desktop/electron/main/agent-sidecar.ts` 20–90; `docs/spec/03-runtime/07-process-model.md` 1–30, 356 |
| `pi-host` on a server: `~/.pi-desktop/pi-host/pi-host-<version>-<platform>/` | `apps/desktop/electron/main/remote/pi-host-release.ts` 77; `pi-host-bootstrap-script.ts` 110, 211 |
| 0.24.0 writes `operationId` and the `meta` durations but no `modelCall`, and has pi-ai 1.5.2 | the same files at the tag v0.24.0 |
