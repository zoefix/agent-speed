# Alma — research notes

Evidence for METRICS 4.25. One source: Alma's public repository (`yetone/alma`) at commit `6cfdd3ed` (2026-12-31,
`package.json` version 0.4.3220), read, not run. Paths below are relative to that tree, line numbers at that commit.
**Alma itself was not installed or started, and no real `chat_threads.db` was seen**; what only a running Alma can
show is listed at the end. PR #140 (Dylanx42) reported the source and its three tables first.

Alma has two generations of code that write the same tables: the Electron and Node backend (`electron/`) and, since
2026-11, the Go server (`server-go/`), which keeps Node as a child for what is not ported yet. The desktop window is a
native Go app (`desktop-native/`).

## Folders

| Case | Folder | Source |
| --- | --- | --- |
| Any platform, `$ALMA_DATA_DIR` not empty | that folder, as it is | `server-go/internal/store/store.go:26-29`, `desktop-native/internal/sidecar/sidecar.go:77-80`, `electron/headless/electron-shim.ts:23` |
| macOS | `~/Library/Application Support/alma` | `store.go:32-33`, `gd1_datadir.go:21-23`, `electron-shim.ts:25-26` |
| Windows | `%APPDATA%\alma`, else `%USERPROFILE%\AppData\Roaming\alma` | `store.go:34-38`, `gd1_datadir.go:24-28`, `electron-shim.ts:27-28` |
| Linux, desktop app | `$XDG_CONFIG_HOME/alma`, else `~/.config/alma` (Electron's `userData`) | `store.go:46-72`, `sidecar.go:84-91` |
| Linux, `alma-server` on its own | `$XDG_DATA_HOME/alma`, else `~/.local/share/alma` | `store.go:40-43`, `gd1_datadir.go:30-33`, `electron-shim.ts:29-31`, `website/docs-src/guide/server.md:49` |

The name is lowercase in every one of these. `--data-dir` (`server-go/cmd/alma-server/main.go:118`,
`electron/headless/cli.ts:71`) replaces the folder without leaving a trace another program could read.
`ALMA_USER_DATA_DIR` exists for development and end-to-end runs only (`electron/personal/personalAgent.ts:373`). The
database is `<folder>/chat_threads.db` (`store.go:22`, `electron/database-sqlite.ts:410-411`).

## The database

Unencrypted SQLite, `journal_mode = WAL`, `busy_timeout` 5000, `synchronous = NORMAL`, `auto_vacuum = INCREMENTAL` in
new files (`store.go:122,164`; `electron/database-sqlite.ts:424-428`). A developer's profile measured 988 MB with a 22
MB `-wal` and 7 707 threads (`docs/perf/baseline-639fe6a95.md`). While idle the server returns free pages with `PRAGMA
incremental_vacuum`, so the file shrinks without being replaced, and converts old files with a full `VACUUM`
(`server-go/internal/activity/recorder/rotator.go:605-674`, `server-go/internal/startup/fts_indexes.go:218`,
`server-go/internal/datastorage/datastorage.go:122`). SQLite documents that `VACUUM` may renumber the `rowid`s of
tables without an `INTEGER PRIMARY KEY`, which all of these are.

DDL (`server-go/internal/schema/tables.go`): `chat_threads` 20-29, `providers` 141-152 (with `api_key`), `workspaces`
261-269, `agent_op_traces` 461-489, `agent_op_trace_steps` 492-516, `usage_records` 520-537, `aux_usage_records`
542-557, indexes 709-723; columns added by migrations: `chat_threads.workspace_id` 1478, `workspaces.is_session` 1545,
`workspaces.remote_host_id` 1711; later indexes on the time columns
`server-go/internal/startup/fts_indexes.go:148-151`. All times are text from JavaScript's `toISOString` or Go's
equivalent (`2006-01-02T15:04:05.000Z`).

Retention (`rotator.go:580-588`, `electron/services/activityRotator.ts:394-396`): steps 30 days, aux rows 90 days, by
`created_at`; the days can be changed by environment variables. Nothing deletes `agent_op_traces`. `usage_records` go
with their thread (foreign key, cascade); traces and aux rows have no foreign key and stay.

## Ops and steps

- **Writers.** `surface` is only ever `chat` (`server-go/internal/turns/trace.go:80-86`,
  `electron/server.ts:19898,33390`) or `subagent` (`server-go/internal/turns/task_finish.go:66-73`,
  `electron/tools/agentExecutor.ts:1992-1995`, `electron/go-task-run.ts:591-594`). A side chat is an ordinary thread,
  so its turns are `chat`.
- **Op**: `op_<message id>`, inserted `running` when the turn starts, `ON CONFLICT DO NOTHING` (`trace.go:74,88-112`;
  `electron/services/agentTracingService.ts:103-167`). Its counts are sums over its steps, also across a retry that
  keeps the message id (`trace.go:91-100,276-321`; `agentTracingService.ts:108-129`). A chat op's `model` is
  `providerID + ":" + modelID` and its `provider_id` Alma's own id; a sub-agent op's `model` is the bare id and its
  `provider_id` the AI SDK's label without its `.chat`-like ending (`electron/services/traceIdentity.ts:14-35`).
- **Step**: `<op id>__<n>`, inserted, never updated (`trace.go:252-262`). `step_type` is `call_tool` when the step has
  a tool call, else `call_llm` (`trace.go:207-210`, `agentTracingService.ts:209`). The hook runs at the `finish-step`
  event, which follows the execution of the step's tools (`server-go/ai/stream_text.go:444-479`; the AI SDK's
  `onStepFinish` behaves the same). A request cut before its end reaches no hook. An errored step is written for a
  chat with whatever usage arrived (often 0) and not for a sub-agent (`task_run.go:492-505`).
- **`duration_ms`** is the time since the previous step's end, or since the op was started in this process
  (`trace.go:154-162`), and `created_at` is taken right after (`trace.go:252`). So a `call_tool` duration contains the
  tools; a `call_llm` duration contains everything Alma did between the last step and the request.
- **First token**: `agent_op_trace_steps.metadata` is never written. Each reply's `chat_messages.metadata.usage` has a
  `timeToFirstTokenMs`, but it is one value per turn, measured to the first visible text: thinking and tool calls
  before it are not a first token there (`server-go/internal/turns/finalize.go:600-730`, `helpers.go:199`).
  `chat_messages` is not read for it.
- **Left open**: ops of turns the process died in stay `running` until the next start stamps them `aborted` or `error`
  with `ended_at = updated_at` (`server-go/internal/startup/startup.go:433-450`).
- **Steering**: a message sent into a running turn is folded in and the turn continues in a new reply
  (`server-go/internal/turns/runner.go:4058-4077`, `setBubbleID`). A step is recorded only while the turn still writes
  the reply its op belongs to (`runner.go:3806-3809`), "a steered bubble has no op of its own" (`runner.go:3895`), and
  the turn finalizes the op of its last reply, which does not exist. The steps after the steering are therefore
  missing and the first op stays `running` until Alma starts again or an error in the thread closes its open ops
  (`agentTracingService.ts:326-339`).

## Usage rows

- `usage_records` (`server-go/internal/turns/usagerecord.go:71-110`, `electron/database-sqlite.ts:10309-10380`): id
  `usage_<message id>`, `timestamp` = the reply's time, `created_at` = the time of writing, `provider_id` = `model` up
  to its first colon (so `plugin` for every plugin). Since 0.4.3005 the counts are the sum of the turn's steps, kept
  across steering and compaction (`usagerecord.go:112-151`, `postmortem/413-usage-counted-only-the-last-request.md`);
  before, the last step's. Rows of older replies were filled in once from the messages
  (`electron/database-sqlite.ts:11150-11205`).
- `aux_usage_records`, by `purpose`:

| Purpose | Written by | One row per | Repeats steps |
| --- | --- | --- | --- |
| `tool` (default), `vision`, `channel` | the usage middleware around the model (`electron/usage-tracking.ts:71-134`, `server-go/internal/toolgen/toolgen.go:826-862`) | request with usage | no: chat turns and sub-agents get their model without it (`electron/ai-model.ts:333-352`) |
| `subagent` | the end of a successful run (`electron/tools/agentExecutor.ts:2397-2410`, `electron/go-task-run.ts:672-690`, `server-go/internal/turns/task_finish.go:115-177`) | run | yes, all of them |
| `turn`, since 0.4.3005 | a turn that ended without a reply's row: stopped, failed, about to be retried, its message deleted (`usagerecord.go:163-211`) | attempt | yes, but for the steps after a steering |

- A `turn` row is written before the next attempt starts (`runner.go:1444`, then `:834`), so the op that started last
  before it is the attempt's own.
- `input_tokens` includes cache reads and writes on every path: Anthropic's three counts are added up
  (`server-go/ai/anthropic/model.go:614-650`), the other providers report totals; `output_tokens` includes reasoning.
- No row at all: the yes/no check whether a bot's reply promised something
  (`server-go/internal/chanops/chanops.go:509`, `server-go/internal/telegrambridge/brainops.go:294`),
  `/api/chat/completions` (`server-go/internal/completions/completions.go`) and the LLM proxy
  (`server-go/internal/llmproxy`).

## Other agents

A provider of the type `acp` runs an agent over the Agent Client Protocol: `claude-code-acp`, `codex-acp`, `gemini`,
`commandcode`, `dsh`, `agy-acp`, `agy` or a command the user gives (`electron/acp-launch.ts:171-260`,
`server-go/internal/acphost/g279_config.go`). They start with the user's own configuration folders, so they write the
transcripts their own sources read. Alma cuts such a turn into rounds: rounds that ended with tools have an empty
usage, the last one the agent's figure for its context (`server-go/internal/turns/acp_trace.go:148-168`,
`server-go/ai/usage.go:31-39`). A built-in sub-agent on such a provider has the label `acp`
(`server-go/ai/acp/model.go:193-194`). `claude-subscription`, `copilot` and plugins such as `openai-codex-auth` are
providers Alma calls itself (`electron/ai-model.ts:124,154-160`, `server-go/internal/turns/claudesubmodel.go:86-101`).
Only from 2026-06-02 to 2026-06-20 did a Claude subscription go through `claude -p`
(`postmortem/011-full-tool-catalog-leak.md:46-52`; `electron/claude-cli-model.ts`, no longer called), without an
option that would keep the command from writing its transcripts. A sub-agent started as a run of Claude Code or of an
ACP agent, the terminals of `herdr`, and swarm and legion agents run other programs and write no trace.

## Threads

`chat_threads.metadata.side.parent` names what a side chat is beside: a thread id, or `agent:<host>:<session>` for a
coding agent's session (`server-go/internal/sidechat/sidechat.go:3-50`). A branch copies messages, not traces.
Workspaces with `is_temporary` or `is_session` are folders Alma creates for one chat. `chat_threads.reasoning_effort`
defaults to `medium` and holds the thread's present setting; no table stores the effort or the service tier of a
request.

## Processes

`alma-server` (Go) and its child, Node under the same name: macOS
`Alma.app/Contents/Resources/alma-server/go/alma-server` and `…/alma-server/runtime/alma-server`
(`desktop-native/internal/daemon/daemon_test.go:11`), Windows `alma-server\go\alma-server.exe`
(`desktop-native/cmd/almapack/gs1_goserver.go:33`), Linux `/opt/alma-server`
(`website/docs-src/guide/server.md:15-16`) or `<data>/server/versions/<version>`. The window's process is `Alma`.

## A real database

The author of pull request #141 audited the database of an installed Alma 0.4.3206 on macOS (41,517 steps, 5,568 ops,
4,683 usage rows, 42,919 aux rows; counts only):

- 4,126 ops belong to other agents, with the provider ids `antigravity-acp`, `codex-acp` and `pi-acp`: ids of the
  entries Alma offers itself (`desktop-native/internal/app/settings_providers.go:222-229`).
- In every row input + output is the total, and the cached and reasoning counts lie within input and output.
- Of the ops with counts of their own, 948 chat turns and 223 sub-agent runs equal the sums of their steps; 77 and 45
  have no steps left. Eight sub-agent runs have an empty thread id.
- 228 usage rows have no op for their message, 88 of them Alma's own; no steps hold their counts.
- 219 of 324 `subagent` aux rows equal an op by thread and total.
- In a turn of ten requests with tools and a last one without, the steps' durations add up to the turn's.
- Of 106 finished turns of several requests with a usage row, 54 rows equal the sum of the steps and 52 only the last
  step, although the version is later than 0.4.3005.
- 2026-12-30 (UTC+8): Alma's Usage page has 425,922,434 tokens, 288,540,488 of them other agents'. The reference and the
  macOS app both count 207,281,214 against the remaining 137,381,946; the 52 rows explain 68,696,104 (98.3 %) of the
  difference. No sub-agent or date is counted twice.

## To verify with a running Alma

- A steered turn: that its first op stays `running` without the later steps, and that the last reply's row holds the
  total.
- A step with a long tool: that its row appears after the tool, with the tool inside `duration_ms`.
- Whether `rowid`s change after Alma's clean-up in practice.
- The processes' names on Windows and Linux.
