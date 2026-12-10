# Command Code — research notes

Command Code (commandcode.ai, by Langbase) is a terminal coding agent published on npm as `command-code`; its links
are `cmd`, `cmdc` (the Windows name, since `cmd` is the Windows shell), `command-code` and `commandcode`. A VS Code
extension runs the same agent inside the editor. Requested in GitHub issue #102.

Evidence (2026-12-09): **static analysis only**. The npm tarballs were downloaded with `npm pack` (no install, no
install scripts) and read with grep and Python; none of their code was executed, no account was signed in and no real
session file was available. The bundle is minified but keeps its function names (`__name(...)`), which are cited below.

| Package | Version | Published | Tarball sha256 | Read |
| --- | --- | --- | --- | --- |
| `command-code` | 1.96.1 (`latest`) | 2026-12-08 | `ce78d97f…f95c` | `dist/cli.mjs` (the CLI and its harness), `dist/index.mjs` (the launcher), `CHANGELOG.md`, `vsix/commandcode-vscode.vsix` (`extension/package.json` and `extension/dist/extension.js`, which bundles the same harness) |
| `command-code` | 1.0.0 | 2026-07-22 | `7e1b15d9…c539` | `dist/cli.mjs`: the session store, the recorder and the cost estimate, for the version eras |
| `command-code` | 0.52.5 (last 0.x) | 2026-07-21 | `f2e6a781…5904` | `dist/cli.mjs`: the session writer, for the version eras |

A third-party reader (tokscale, `crates/tokscale-core/src/sessions/commandcode.rs`) was compared; where it disagrees
with the bundle, the bundle is followed (below).

## Verdict

| | Command Code 1.0.0 – 1.96.1 |
| --- | --- |
| Transcripts on disk | yes: `<home>/.commandcode/projects/<slug>/<session id>.jsonl`, format version 3 (a tree of typed entries) |
| Usage per model call | yes: the assistant entry's `usage` `{inputTokens, outputTokens, cacheReadTokens, cacheWriteTokens, cacheWriteTokens1h?, costUsd?}` and `model` |
| Call end | `message.meta.createdAt` (Unix ms), taken right after the stream ended |
| Call start | not recorded; the latest input before it: the prompt's `message.meta.createdAt`, or the time the previous round's tool results were appended |
| Time to first token | not recorded (OpenTelemetry spans only) |
| Reasoning tokens | not recorded apart; `outputTokens` includes them |
| Input tokens | `inputTokens` includes the cache reads and writes (below) |
| Effort | recorded per call (`effort` on the assistant entry); `effort_change` entries for `/effort` |
| Speed tiers | none |
| Tool calls | `tool_use` blocks and `tool_result` blocks; no error flag, no per-tool times |
| Sub-agents | not written: they run in memory and only their total appears in the parent's tool result |
| Written when | a round's entries are appended together **after the round's tools ran** |

Supported as the source `commandCode` ("Command Code"), METRICS 4.22. Not yet verified with real sessions.

## Where sessions live

- **Root.** `getProjectsBasePath` = `${homeDir4(env)}/.commandcode/projects` with `homeDir4` = `HOME ?? USERPROFILE ??
  os.tmpdir()` (`Gu = ".commandcode"`, the exported `COMMAND_CODE_DIRECTORY_NAME`). No variable or setting moves it.
  The harness that writes sessions (`createNodeHarnessSession`, `createNodeRuntime`) reads `process.env`, so on
  Windows a set `HOME` wins over `%USERPROFILE%` (MSYS2 and Cygwin shells set one; Git for Windows sets it to the
  profile folder). The session picker and `/resume` use `getCommandSessionRuntime`, which forces `HOME` and
  `USERPROFILE` to `os.homedir()`; on macOS and Linux both name the same folder.
- **Project folder.** `getProjectDirName` = `slugify(cwd) || "root"` (`@sindresorhus/slugify`: lower case,
  transliterated, camel case split, every other run of characters one `-`), e.g. `/Users/dev/projects/nova` →
  `users-dev-projects-nova`. Lossy: the working directory is read from the header instead.
- **Transcripts.** `<project folder>/<id>.jsonl` with `id` = `crypto.randomUUID()` (the transcript-exists checks test
  `vk = /^[0-9a-f]{8}-…-[0-9a-f]{12}$/i`). `isSessionTranscriptFileName`: ends in `.jsonl` and contains none of
  `.checkpoints.`, `.prompts.`, `.v2.bak`.
- **Sidecars, not transcripts** (`sessionSidecarPaths`): `<id>.meta.json` (title, model, `parentSessionId`,
  `forkedAt`, `entrypoint`, trace ids, compaction counters), `<id>.share.json`, `<id>.checkpoints.jsonl` (file
  snapshots for `/rewind`), `<id>.prompts.jsonl`, `<id>.scheduled-tasks.json`, `<id>.v2.bak` (the original of a
  migrated pre-1.0 file), rewrite temps `<path>.<pid>.tmp`; `<project folder>/mcp.json`.
- **Elsewhere in `~/.commandcode`** (never transcripts): `config.json`, `settings.json`, `auth.json` (keys from
  `/connect`), `providers.json`, `history.jsonl` (prompt history), `sessions/hooks-audit*.jsonl`, `file-history/`,
  `plugins/`, `plugin-data/`, `skills/`, `agents/`, `taste/`, `cache/`, `keybindings.json`.
- **Retention.** No automatic deletion of transcripts was found; the 30-day cleanups (`ga = 30`, `runCleanup`) apply to
  scratchpads and checkpoints. Sessions are deleted only from the picker (`deleteSessionV3`, to the trash when the
  `trash` command exists).
- `--no-session` writes nothing (`persist: false`). `--session <path>` resumes a transcript at any path and writes
  there. `--cloud` sessions run remotely.

## Line format (version 3)

`createSessionStoreV3`. The first line is the header; every other line is an entry (`isSessionEntryV3`: `type` in
`message`, `model_change`, `effort_change`, `compaction`, `branch_summary`, `custom`, `custom_message`, `label`,
`session_info`; string `id`; `parentId` null or a string; string `timestamp`).

- Header: `{"type":"session","version":3,"id","timestamp","cwd","parentSession"?}` (`isSessionHeaderV3` requires
  version 3 and string `id`, `timestamp`, `cwd`; `detectSessionFileVersion` refuses a newer version). The timestamp is
  taken when the session identity is created (`newSession`, a fork, a clone).
- Entry ids: `generateEntryId` = the first 8 hex digits of a random UUID, unique within the session. `timestamp` =
  `new Date().toISOString()` when the entry is appended (`appendEntry`).
- `message`: `{message, usage?, model?, effort?}`; the last three only on assistant messages that have a usage record
  (`appendMessage`). `message` is the agent message as kept in memory: `role`, `content` (Anthropic-style blocks:
  `text`, `thinking`, `tool_use {id, name, input}`; user `tool_result {tool_use_id, content}`, `text`, `image`), and
  `meta` (`messageId` UUID, `source`, `createdAt`, `isMeta`, `injected`, `hookContexts`, …).
  - Prompt: `buildUserMessage`, `meta.source "user"`, `meta.createdAt = Date.now()` when the run starts.
  - Response: `agentLoop`, `{role:"assistant", content, meta:{source:"model", createdAt: Date.now()}}` right after
    `callModelWithRetry` returned and `model_request_end` was emitted.
  - Tool results: `runTools` → `buildMessage`, one user message holding every result of the batch, `meta.source
    "tool"`, **no `createdAt`**. `toolResult` writes no `is_error`; denials, hook blocks and failures are text.
  - Steering and follow-up messages (`queuedToMessages`): `meta.source` `steering`/`followup` (or the queue's own),
    `createdAt` when drained; stop-hook and final-turn messages: `stop_hook`, `final_turn`, with `createdAt`.
  - After a failed run (`runTurn`, `stopReason == "run_error"`): one user message `"Error: …"`
    (`buildRunErrorFeedbackContent`) with only `meta.messageId`.
- `usage` (`toSessionUsage`): `inputTokens`, `outputTokens`, `cacheReadTokens`, `cacheWriteTokens`, `cacheWriteTokens1h`
  (when the Anthropic provider reported `cache_creation.ephemeral_1h_input_tokens`; later 1.x), `costUsd` (the CLI's
  own estimate from its model catalog, when it can price the model).
- `model_change {model}` (`reconcileModelChange`, `/model`), `effort_change {effort}` (`recordEffortChange`,
  `/effort`), `compaction {summary, firstKeptEntryId, tokensBefore, …}`, `branch_summary`, `custom`,
  `custom_message` (mods), `label {targetId, label}`, `session_info {name}` (`/rename`).

### When lines are written

- `persistEntry`: nothing is written until the first assistant message is appended; then the whole file (header and
  every buffered entry) is written at once, and every later entry is one appended line (`appendLineToDisk`). A failed
  first run writes its prompt and error notice through `flushBufferedEntries`.
- The session recorder (`createSessionRecorder`) appends messages only in `onCommit`, which `agentLoop` calls **once
  per round, after the round's tools ran** (`r.onCommit?.(h)` after `runTools`, `runOnTurnEnd` and `turn_end`). So a
  round's prompt (first round only), response, tool results and steering messages appear together, with entry
  timestamps of that moment. The next request starts a few milliseconds later (`onRoundStart` reloads the settings,
  then the system prompt and context are prepared).
- The usage of a call is queued on `model_request_end` (`pushUsage`) and taken by the next assistant message the
  recorder appends; sub-agents do not emit to this queue (`subagentProgressTranslator`), so it stays aligned.
- Interrupting while the model streams throws inside `callModelWithRetry`: no response, no usage, nothing written for
  that round. Interrupting while tools run lets them return early and the round is committed normally; then the run
  stops without another line.
- `pause_turn` continuations and stream recovery stay inside `callModelWithRetry`: one message, summed usage.
- Pre-1.0 (format 2) files are migrated when they are opened: `migrateToV3` builds a header and new entries (no
  usage; `model` from `meta.json` on the last assistant message only) and `migrationWriteBack` replaces the file
  through a temp file and a rename, keeping the original as `<id>.v2.bak`.

### Usage semantics

- The gateway stream (`consumeStream`) and the provider SDK path read AI SDK 6's `totalUsage`: `inputTokens` (the
  total), `inputTokenDetails.cacheReadTokens`, `inputTokenDetails.cacheWriteTokens`, `outputTokens`. Nothing reads
  `outputTokenDetails.reasoningTokens` or `noCacheTokens`, so reasoning is inside `outputTokens` and never apart.
- 1.96.1's own cost (`estimateCatalogCostUsd`) charges `max(0, inputTokens − cacheReadTokens − cacheWriteTokens)` at
  the input price, then the cache parts at theirs: `inputTokens` includes the cache reads and writes.
- 1.0.0's cost (`estimateSessionCostUsd`) charged all of `inputTokens` plus the cache parts, from the same
  `totalUsage` fields: cached tokens were counted twice. tokscale matched such an older `costUsd` exactly and concluded
  that `inputTokens` excludes the cache; the 1.96.1 formula shows the opposite. `costUsd` is not used.

### Tree, rewind and copies

- The file is a tree (`parentId`). `/rewind` and `/tree` move the leaf in memory (`branch`, `resetLeaf`,
  `branchWithSummary`); nothing is rewritten, and the abandoned branch keeps its entries and usage. Those calls were
  made and billed, so they count.
- `/fork` (`createBranchedSession`), `/clone` (`cloneSessionFile`) and `--fork-session` (`forkFromV3`) write a new
  file: a fresh header (current time, `parentSession` = the source path) and the copied entries with their own `id`,
  `timestamp`, `usage` and `meta` (only `parentId` is relinked). Copies are older than the new header unless the copy
  is made within seconds of the last turn; the entry `id` plus `timestamp` names a response in every copy.

## Effort and models

- Efforts: `off`, `low`, `medium`, `high`, `xhigh`, `max` (the catalog's `reasoningEfforts`). The effort of a call is
  the session's per-model choice (`/effort`, `--effort`), else the configured `effort` (`settings.json` layers, a
  project's winning since 1.93.4); none when neither is set. The assistant entry's `effort` is what was sent.
- `model` is the id the call used: catalog ids (`claude-sonnet-4-6`, `gpt-5.5`, `deepseek/deepseek-v4-flash`,
  `MiniMaxAI/MiniMax-M3-Free`, `xiaomi/mimo-v2.6-pro`) or `<provider id>/<model>` for the user's own providers
  (`providers.json`). Phase models ("lanes") can differ from the session model; `model_change` records the session
  model only. No provider is written.
- No speed or service tier exists. `-fast`, `-ultrafast` and `-ultraspeed` ids are deployments of their own.

## Not recorded

- Sub-agents (`agent` tool, `runSubAgent`): an in-memory `run()` without a session store; the parent's tool result
  ends with `<usage>total_tokens: N … duration_ms: M</usage>` (input plus output, no split, no model).
- Compaction summaries, titles, taste learning (`createTasteObserver`, `createLearner`), branch summaries and other
  background model calls.
- Time to first token (`markFirstToken` feeds OpenTelemetry only).

## Processes

`dist/index.mjs` (the `bin` of all four names) checks the Node version and imports `dist/cli.mjs` into the same
process. npm, pnpm, bun, Volta and npx installs all run `node …/node_modules/command-code/dist/index.mjs`; Windows
shims run `node.exe` on that path. `/reload` relaunches the same script as a child. `cmd acp` serves editors from the
same process. The VS Code extension (`commandcode.commandcode-vscode`) bundles the harness and runs it inside the
editor's extension host, a process shared with other extensions; it writes the same transcripts.

## Version eras

| Versions | Transcript | Usage |
| --- | --- | --- |
| ≤ 0.52.5 (before 2026-07-22) | format 1/2: one flat line per message `{id, timestamp, sessionId, parentId, role, content, gitBranch, metadata:{version:2}}`, rewritten whole on every save | none |
| 1.0.0 – 1.96.1 | format 3 (this note) | per call; `costUsd` double-counted cache before the formula changed (not pinned) |

## Limits

- Static analysis of 1.96.1, with 1.0.0 and 0.52.5 read for the eras. The intermediate versions were not read.
- The usage semantics follow the code paths named above; a provider that reports `inputTokens` without its cache
  would make input too small (METRICS 4.22 keeps input at least the cache parts).
- Windows paths, the VS Code extension and `cmd acp` were read from the bundles only.

## Verify with real data

1. One interactive session with tools: `~/.commandcode/projects/<slug>/<id>.jsonl`, and `python3
   spec/tools/reference.py --dump-today --command-code ~/.commandcode` against `/usage`.
2. That `inputTokens ≥ cacheReadTokens + cacheWriteTokens` on every line, for a gateway model and a BYOK model.
3. A long tool (`sleep 60`): the response's `meta.createdAt` before the tool and the entry `timestamp` after it.
4. `/rewind` then a new prompt, `/fork`, `/clone`: the copies' ids and timestamps.
5. A failed request (no network): the `Error:` notice line without `createdAt`.
6. Processes: `ps -o pid,ppid,command` while a session runs, on macOS and Windows.
