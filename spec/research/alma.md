# Alma desktop: which rows represent model calls?

Basis for [METRICS 4.25](../METRICS.md#425-alma). Audited 2026-12-31 on macOS arm64 with the installed
Alma (alma.now) **0.4.3206**. Version sources: `Alma.app/Contents/Info.plist` and
`Contents/Resources/alma-server/VERSION`. Below, **server** means that directory's bundled
`lib/server.mjs`. It is minified: the search anchors and approximate character offsets refer to this build,
not stable API names. The running app also has a Go server. The JavaScript explains the writer paths it
implements; the database checks below test what actually reached disk, not which process wrote every row.

## Finding the store

The server's `g7n()` (177403), the implementation behind the user-data path, checks `ALMA_DATA_DIR` first.
The database constructor (search for `chat_threads.db`, near 1927797) joins that filename to the directory.

| Platform | Directory if no override | Evidence |
| --- | --- | --- |
| macOS | `~/Library/Application Support/alma` | `darwin` branch and a live WAL database, read with both the reference and AgentSpeedProbe |
| Windows | `%APPDATA%\alma`, falling back to `~\AppData\Roaming\alma` | `win32` branch; not run on Windows |
| Linux | `$XDG_DATA_HOME/alma`, else `~/.local/share/alma` | default branch; not run on Linux |

The independent `vibe-usage` implementation (`src/tools.js`, `src/parsers/alma.js`) agrees on macOS and
Windows but names the XDG **config** directory on Linux. Prefer the installed server's **data** directory.
Only if that has no database and there is no override, accept an existing `$XDG_CONFIG_HOME/alma/chat_threads.db`
(default `~/.config/alma/chat_threads.db`). These are alternatives, not two stores to add. The parser's
`VIBE_USAGE_ALMA_DB` override belongs to that tool. Agent Speed has locations and `--alma`.

The macOS executables observed were `Contents/Resources/alma-server/go/alma-server` and
`Contents/Resources/alma-server/runtime/alma-server`. Match these packaged server paths, not the whole
Electron app or a command named just `alma`. Other platforms' server packaging is unverified.

## Read-only audit and exclusions

The live check opened the existing database and WAL index read-only. Aggregate queries used a private
copy of the database and WAL, with SQLite opened read-only. No shared fixture contains production rows.
The reader only needs provider ids, names and types, thread ids and parent links, workspace paths, usage
and timing fields. It does not need messages, titles, provider settings, credentials or tool arguments.

* **External harnesses.** The server's ACP launcher registry (near 7405000) includes `codex-acp`,
  `claude-code-acp` and other adapters. The turn path also checks provider type `acp`. Of 5,568 trace
  headers, 3,947 had provider id `antigravity-acp`, 137 `codex-acp`, 42 `pi-acp`. The model can instead
  carry the adapter prefix. Registered ACP providers can have custom ids. Reject them *before* removing
  prefixes, for headers, their steps and both ledgers, even if the native source is disabled. This is the
  same ownership rule as OpenClaw (4.14): a mirrored Codex or Antigravity call belongs to the CLI store.
  A model authenticated through `plugin:openai-codex-auth:openai-codex` is not a Codex ACP invocation.
* **Choose one representation.** `agent_op_trace_steps.op_id` names `agent_op_traces.id`. The nonzero
  non-ACP chat and subagent traces numbered 1,025 and 268. Of these, 948 and 223 had step sums matching
  the headers; 77 and 45 had no steps. See the server's `ALMA_TRACE_STEPS_RETENTION_DAYS` (near 15369401,
  default 30 days). A terminal header without steps is a useful untimed aggregate, not a second ledger
  to add to surviving steps. Eight completed subagent traces with no steps had an empty thread id;
  five also matched subagent ledger totals. Keep these headers in the threadless bucket, not as sessions.
  A partially retained trace may undercount. A running header is never a bill.
* **Message ledger.** The 4,683 rows of `usage_records` included 228 with no trace for their
  `message_id`: 140 ACP and 88 others. The latter had no matching step token pairs in the audit. Keep
  the untraced non-ACP rows. When traced, this ledger may represent just the last response: the example
  below has 71,692 input and 258 output there vs 666,096 and 3,945 in its trace.
* **Auxiliary ledger.** The server writes aggregate `purpose:"subagent"` usage (near 8729314 and
  13245099). It can refer to the *parent* thread. Of 324 such rows, 219 matched a trace by thread and
  token total; the single `turn` row also matched. Without a stable call join, omit both purposes, even
  though this can miss some old subagent usage. Do not discard independent helper calls on equality of
  counts or time. In 41,776 of 42,919 rows `timestamp = created_at`; the remaining differences are not
  documented durations either. Use `timestamp` only, never a speed.

Representative checks (counts, no content):

```sql
SELECT provider_id, count(*) FROM agent_op_traces
 WHERE provider_id IN ('antigravity-acp','codex-acp','pi-acp') GROUP BY provider_id;
SELECT count(*) FROM usage_records u
 WHERE NOT EXISTS (SELECT 1 FROM agent_op_traces t WHERE t.message_id = u.message_id);
SELECT t.duration_ms, count(*), sum(s.duration_ms), sum(s.input_tokens), sum(s.output_tokens)
 FROM agent_op_traces t JOIN agent_op_trace_steps s ON s.op_id = t.id
 WHERE t.duration_ms = 124435 GROUP BY t.id;
```

## What the clocks measure

The server's `recordStep` (8492066) starts with a tick at trace start. A step takes a positive finite
`endedAtMs` no later than now, otherwise `Date.now()`. Duration is the nonnegative difference from the
last tick, which advances only forward. `created_at` is a separate ISO timestamp at persistence, not the
beginning. The filtered tool-call array determines `call_tool` versus `call_llm`. The SDK finish-step path
(near 1051274) knows about response and tool execution times; the step callbacks (near 16185689 and
8726675) do not persist that split as separate clocks. A tool step can include tool execution.

One 11-step `gpt-6.3-astra` trace had ten tool steps and one final model-only step. Step durations summed
to **124,434 ms** vs **124,435 ms** wall time. Only the final 6,592 ms step with 258 output tokens yields
a speed sample (39.14 tokens/s). This is an elapsed step estimate, including request overhead, not a
provider decode timer. Counting tools as model time or assigning one turn interval to every step would
distort speed.

In `finalizeTurn` (near 16156300), `chat_messages.metadata.usage.timeToFirstTokenMs` measures from the
generation request to the first token. `streamingDurationMs` runs from the first token (or request) to
the last stream timestamp. The example had 2,429 and 121,932 ms respectively. The runtime can account
for tool busy time in its own estimate, but these message fields and `reasoningDuration` are not
per-step clocks. They cannot supply a step's first token, decode time or start time.

## Token accounting

`recordStep` copies AI SDK input and output totals. The detail counters come from cached input or
`inputTokenDetails.cacheReadTokens`, Anthropic cache creation or `inputTokenDetails.cacheWriteTokens`,
and reasoning or `outputTokenDetails.reasoningTokens`. The local snapshot gave:

| Table | Rows | Input + output = total | With cache reads | With reasoning | Reads + writes > input or reasoning > output |
| --- | ---: | ---: | ---: | ---: | ---: |
| agent_op_trace_steps | 41,517 | 41,517 | 11,974 | 7,415 | 0 |
| usage_records | 4,683 | 4,683 | 3,832 | 3,220 | 0 |
| aux_usage_records | 42,919 | 42,919 | 36,685 | 20,283 | 0 |

No nonzero write counters were observed; their mapping follows the writer and is covered synthetically.
The split fields in `vibe-usage` subtract details to produce exclusive buckets. METRICS 3.2 uses inclusive
totals instead. Keep input and output unchanged, bounding their subsets. See
[the synthetic generator](../tools/alma_fixtures.py) and [reference](../tools/alma_reference.py).
