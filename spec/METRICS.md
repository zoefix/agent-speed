# Agent Speed — Measurement Specification

This document is the single source of truth for how Agent Speed reads agent transcripts and turns them into
tokens-per-second. The macOS (Swift) and Windows (C#) implementations MUST follow it exactly and MUST pass the
shared fixtures in `spec/fixtures/`.

## 1. Vocabulary

| Term | Meaning |
| --- | --- |
| Source | `codex`, `claudeCode`, `claudeDesktop`, `deepseek` (display name **DSH**, DeepSeek Harness), `opencode`, `gemini` (Gemini CLI), `omp` (oh-my-pi), `antigravity` (Google Antigravity), `workbuddy` (Tencent WorkBuddy, China edition), `workbuddyAi` (WorkBuddy AI, international edition), `zcode` (ZCode), `kimi` (Kimi Code CLI), `grokBuild` (Grok Build), `pi` (Pi Coding Agent), `openclaw` (OpenClaw), `hermes` (Hermes Agent, Nous Research), `droid` (Factory Droid), `devin` (Devin CLI, Cognition), `qoder` (Qoder IDE, Alibaba), `qoderCli` (Qoder CLI), `codebuddyCode` (CodeBuddy Code, Tencent's CLI), `openbitfun` (OpenBitFun), `commandCode` (Command Code), `qianwenGo` (Qianwen Go, 千问 Go!: the Qianwen desktop app's local agent tasks; Windows and macOS only, 4.23), `minimaxCode` (MiniMax Code: the `mcode` CLI and the desktop app's local mode, 4.24), `alma` (Alma, 4.25). This is the append-only *source order*. |
| Agent | One transcript file. Agent id = absolute file path. Sub-agents have their own files and are separate agents. (PI-Desktop's sub-agents share their session's file and are part of its agent, 4.13; OpenCode: one per session row, 4.5; Antigravity: one per conversation database, 4.8; OpenClaw: one per transcript window, 4.14; Hermes Agent: one per session id of a log folder, 4.15; Factory Droid: one per session transcript with its settings file, 4.16; Devin: one per session of a CLI database, 4.17; Qoder IDE: one per chat session of a database, 4.18; OpenBitFun: one per session, 4.21; MiniMax Code: one per session of a runtime database, 4.24; Alma: one per thread and per sub-agent run of a database, 4.25.) |
| Response | One model API call that produced a usage record. |
| Phase | `generating` (a request is in flight), `tools` (model finished, waiting for tool results), `idle` |

Parsers normally emit one record per response. A native Grok model batch is one record with `requestCount` underlying
responses (4.12); the speed engine still processes its normalized tokens and duration with the same equations.
Factory Droid records no usage per response: its responses are the calls its transcript times, with tokens allocated
from cumulative session counters (4.16).

## 2. Locations

| Source | Root (the automatic entry, 2.1) | A user location (2.1) names |
| --- | --- | --- |
| Codex | `$CODEX_HOME/sessions`, else `~/.codex/sessions`; plus `<agent folder>/codex-home/sessions` for the folder of every OpenClaw agent database (4.14: the Codex runs OpenClaw starts in its agent-scoped Codex homes); plus the `sessions` folder of every Codex home Orca keeps, one per account (4.2 *Orca's Codex homes*) | a folder: the root itself |
| Claude Code + Claude Desktop | `$CLAUDE_CONFIG_DIR/projects`, else `~/.claude/projects` | a folder: the root itself |
| DeepSeek Harness (`dsh`, desktop app and CLI) | `$DSH_HOME/sessions`, else `~/.dsh/sessions` | a folder: the root itself |
| OpenCode (CLI and desktop app) | `$XDG_DATA_HOME/opencode/opencode.db`, else `~/.local/share/opencode/opencode.db` (same form on Windows under `%USERPROFILE%`) | the folder that contains `opencode.db`, or that file: one database |
| Gemini CLI (interactive, `-p`, ACP/IDE sessions) | `<home>/.gemini/tmp`; on macOS also `<home>/.cache/.gemini/tmp` (seatbelt sandbox, v0.63+). `<home>` = `$GEMINI_CLI_HOME`, else `~` | one `tmp` folder (its `settings.json`: 2.1) |
| omp (oh-my-pi: TUI, `-p`, RPC, ACP) | The default root plus one root per named profile (4.7). Default: `$PI_CODING_AGENT_DIR/sessions`, else on macOS `$XDG_DATA_HOME/omp/sessions` when `$XDG_DATA_HOME/omp` exists, else `~/<cfg>/agent/sessions`, where `<cfg>` = `$PI_CONFIG_DIR`, else `.omp`. Profiles: `~/<cfg>/profiles/<name>/agent/sessions` for every folder `<name>` | one `sessions` folder, without profiles |
| Antigravity (CLI `agy`, desktop app, IDE, IDE extensions; T3 Code's and Orca's Antigravity) | native stores: `~/.gemini/antigravity-cli`, `~/.gemini/antigravity`, `~/.gemini/antigravity-ide`; then T3 Code's stores `<t3>/userdata/providers/antigravity/*/antigravity-acp` with an existing `conversations` folder, with `<t3>` from `$T3CODE_HOME`, else `~/.t3`; then Orca's session folder `<data>/orca/agy-sessions` (`<data>`: macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux `$XDG_CONFIG_HOME`, else `~/.config`) and, on Windows, `~/.gemini/sessions` (4.8) | one store folder, or its `conversations` folder |
| WorkBuddy (desktop app `WorkBuddy`, China edition) | `~/.workbuddy/projects` (4.9) | the data folder or its `projects` folder: that `projects` folder |
| WorkBuddy AI (desktop app `WorkBuddy AI`, international edition) | `~/.workbuddy-ai/projects` (4.9) | the data folder or its `projects` folder: that `projects` folder |
| ZCode | `~/.zcode/cli/db/db.sqlite`; `$ZCODE_DATA_BASE_DIR` replaces the home base, with `.zcode/cli/db` underneath | a data directory, database folder, or `db.sqlite`: one database |
| Kimi Code CLI (TypeScript v2) | `$KIMI_CODE_HOME/sessions`, else `~/.kimi-code/sessions` | a data directory or its `sessions` folder: that `sessions` folder |
| Grok Build | `$GROK_HOME/sessions`, else `~/.grok/sessions` | a data directory or its `sessions` folder: that `sessions` folder |
| Pi (Pi Coding Agent: TUI, `-p`, RPC; PI-Desktop) | `<agent dir>/sessions` with `<agent dir>` = `$PI_CODING_AGENT_DIR`, else `~/.pi/agent`; plus Pi's own custom session folder when one is set: `sessionDir` of `<agent dir>/settings.json` and `$PI_CODING_AGENT_SESSION_DIR` (4.13); plus PI-Desktop's `<data>/sessions` with `<data>` = `$PI_DESKTOP_DATA_DIR`, else the folder PI-Desktop was moved to, else `~/.pi-desktop` (4.13 *PI-Desktop*) | one folder, without the others; PI-Desktop's data folder names its `sessions` folder (4.13) |
| OpenClaw (a Gateway on this computer, 2026.8.1+) | the agent databases `<state>/agents/<agentId>/agent/openclaw-agent.sqlite` of every state folder: `$OPENCLAW_STATE_DIR`, else `<base>/.openclaw` and every named-profile folder `<base>/.openclaw-<profile>`, with `<base>` = `$OPENCLAW_HOME`, else `~` (4.14) | a state folder, an agent folder or a database (4.14) |
| Hermes Agent (CLI, TUI, desktop app, messaging gateway, cron, ACP) | the log folders of the Hermes home: `<home>/logs` and `<home>/profiles/<name>/logs`, with `<home>` from `$HERMES_HOME` (4.15), else macOS `~/.hermes`, Windows `%LOCALAPPDATA%\hermes` | a Hermes home or one `logs` folder (4.15) |
| Factory Droid (CLI `droid`, interactive and `droid exec`; Factory Desktop) | `~/.factory/sessions`; no environment variable (4.16) | the `.factory` folder or its `sessions` folder (4.16) |
| Devin CLI (`devin`: interactive, `-p`, `devin acp`) | the CLI database (4.17): `$CHISEL_SESSION_DB`, else `$XDG_DATA_HOME/devin/cli/sessions.db`, else `~/.local/share/devin/cli/sessions.db` (Windows `%APPDATA%\devin\cli\sessions.db`) | a folder: the CLI folder that holds `sessions.db`, or its `devin` data folder: one database (4.17) |
| Qoder IDE (the agent chat of the editor; international and China editions) | `<data>/Qoder/SharedClientCache/cache/db/local.db` and `<data>/QoderCN/SharedClientCache/cache/db/local.db`, with `<data>` = macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux `$XDG_CONFIG_HOME`, else `~/.config` (4.18) | the IDE's data folder, its `SharedClientCache` folder, or the folder that holds `local.db`: one database (4.18) |
| Qoder CLI (`qodercli`, `qoderclicn`: interactive, `-p`) | `$QODER_CONFIG_DIR/projects`, else `~/.qoder/projects`; `$QODERCN_CONFIG_DIR/projects`, else `~/.qoder-cn/projects` (4.19) | a config folder or its `projects` folder: that `projects` folder |
| CodeBuddy Code (`codebuddy`, `cbc`: interactive, `-p`, ACP, Web UI) | `$CODEBUDDY_CONFIG_DIR/projects` when the variable is not blank, else `~/.codebuddy/projects` (4.20) | a config folder or its `projects` folder: that `projects` folder |
| OpenBitFun (desktop app; command-line edition `openbitfun`) | the ledger `<U>/data/token_usage/records`, with `<U>` = `$OPENBITFUN_USER_ROOT`, else `<config>/openbitfun` (macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux `$XDG_CONFIG_HOME`, else `~/.config`), and the home `$OPENBITFUN_HOME`, else `~/.openbitfun` (4.21) | a user data folder or its `token_usage` folder (a ledger), a home (`.openbitfun`), or a folder that is both (4.21) |
| Command Code (`cmd`, `cmdc`, `command-code`: interactive, `-p`, `cmd acp`; its VS Code extension) | `<home>/.commandcode/projects`, with `<home>` = `$HOME` when it is not blank (4.9 *Blank*; also on Windows), else `~`; no variable moves it (4.22) | a config folder or its `projects` folder: that `projects` folder |
| Qianwen Go (千问 Go!: the Qianwen desktop app's local agent tasks; Windows and macOS) | the data root `qwen-agent` in the app's Chromium user data folder: Windows `%LOCALAPPDATA%\Qianwen\User Data\qwen-agent`, macOS `~/Library/Application Support/Qianwen/qwen-agent` (no `User Data` level); no variable moves it. Linux has no Qianwen app and no such source (4.23) | a folder named `projects` (compared case-insensitively): one account's `projects` folder; any other folder: a data root (4.23) |
| MiniMax Code (`mcode`: interactive, `exec`, `acp`; the desktop app's local mode) | the database `<data>/v2/sqlite/runtime-state.sqlite` of the data folder `$MINIMAX_DATA_DIR`, else `$MAVIS_DATA_DIR`, else `~/.minimax`, and of every profile folder `~/.minimax-<profile>` (4.24) | a data folder, its `v2` folder or its `v2/sqlite` folder: one database (4.24) |
| Alma (the desktop app; its server `alma-server`, also on its own) | the database `chat_threads.db` of the data folder `$ALMA_DATA_DIR`, else macOS `~/Library/Application Support/alma`, Windows `%APPDATA%\alma`, Linux `$XDG_CONFIG_HOME/alma`, else `~/.config/alma`, and `$XDG_DATA_HOME/alma`, else `~/.local/share/alma` (4.25) | a data folder: one database (4.25) |

`~` is `HOME` on macOS and `%USERPROFILE%` on Windows. Claude Code and Claude Desktop share one root; each file is
assigned to a source by its `entrypoint` field (section 4.1). Ordinary Claude Desktop chat conversations are not stored
locally and are out of scope.

Discovery: recursive enumeration of `*.jsonl` (Codex also `*.jsonl.zst`, 5.3; DeepSeek: `session.v<N>.jsonl.zstd` or `session.v<N>.jsonl`; Gemini CLI:
fixed depths, see 4.6; omp and Pi: see 4.7 and 4.13; Antigravity: conversation databases, see 4.8; WorkBuddy and
CodeBuddy Code: fixed depths, see 4.9 and 4.20; OpenClaw: agent databases, see 4.14; Hermes Agent: `agent.log` and its rotated files, see
4.15; Factory Droid: one or two levels below the root, each transcript with its settings file, see 4.16; Devin: one
SQLite database, see 4.17; Qoder IDE: one SQLite database per edition, see 4.18; OpenBitFun: ledger files and session
folders at fixed depths, see 4.21; Command Code: one level below the root, see 4.22; Qianwen Go:
`<account>/projects/<project>/sessions/<session>/thread-events.jsonl` at fixed depths, see 4.23; MiniMax Code: one
SQLite database per data folder, see 4.24; Alma: likewise, see 4.25),
maximum depth 6, never follow symlinks, at most 20 000 files per root.
A source is *detected* when any of its roots (Antigravity: any store; WorkBuddy: the data folder) exists or it has data
today; what an undetected source shows is DESIGN 2b (unavailable sources), 4 and 5.
The app never writes inside these folders.
For ZCode, Kimi Code CLI, Grok Build, Hermes Agent and Factory Droid, the source's session count includes today's main
sessions only; subagents remain visible in the agent tree and ordinary forks remain separate sessions, as with
WorkBuddy.
For OpenClaw, a source is detected when a state folder (or a user location) exists; its session count is the
number of transcript windows that are not sub-agents (4.14).
For Devin, a source is detected when a CLI database exists; its session count is the number of sessions with a row
today (4.17). Qoder IDE likewise counts the chat sessions with a row today (4.18), OpenBitFun its sessions with a
response today, sub-agents not counted (4.21), MiniMax Code its sessions with a row today, sub-agents not counted
(4.24), and Alma its threads with a turn or a step today, sub-agents not counted (4.25).

### 2.1 Location lists

Every source group of the settings (DESIGN 5) has a *location list* (issue #45): Claude Code and Claude Desktop share
one, every other source has its own. The lists are named `codex`, `claude`, `dsh`, `opencode`, `gemini`,
`omp`, `antigravity`, `workbuddy`, `workbuddyAi`, `zcode`, `kimi`, `grokBuild`, `pi`, `openclaw`, `hermes`, `droid`,
`devin`, `qoder`, `qoderCli`, `codebuddyCode`, `openbitfun`, `commandCode`, on Windows and macOS `qianwenGo`
(Linux has no Qianwen Go, so its app has no such list), `minimaxCode` and `alma`.

- **Entries.** An entry is either `automatic` — every root of the table's *Root* column, derived from the environment
  whenever roots are resolved, exactly as before lists existed (Codex: the sessions root, the agent-scoped Codex home
  of every OpenClaw agent database and Orca's Codex homes; Gemini CLI: both `tmp` folders; omp: the default root and
  every profile; Antigravity: the native stores, T3 Code's stores and Orca's session folders; Pi: its sessions root,
  its custom session folder and PI-Desktop's `sessions` folder; OpenClaw: every state folder;
  Hermes Agent: the home; Devin: the CLI database; Qoder IDE: the database of each edition; Qoder CLI: both config
  folders; CodeBuddy Code: its config folder's `projects`; OpenBitFun: its ledger and its home; Command Code: the
  `.commandcode/projects` folder of its home; Qianwen Go: the app's `qwen-agent` data root; MiniMax Code: the database
  of its data folder and of every profile folder; Alma: the database of its data folder, on Linux of the desktop app's
  and of the server's) — or a *user location*: one absolute path, read as the table's
  last column says.
- **Shape.** 1 to 8 entries, each at most once. A user location is absolute and normalized (no `.` or `..` segment, no
  trailing separator). `automatic` appears at most once and, when present, first; user locations keep the order in which
  they were added. A list never edited is `[automatic]`; a stored list left empty once invalid entries are dropped is
  `[automatic]`.
- **Reading.** A source reads the union of its entries' roots, in list order. Roots are normalized and a root named
  twice is read once; a root that resolves (symbolic links followed, where the platform can resolve paths) to the same
  folder as an earlier root of the same source is not read again. The discovery limits of section 2 (depth 6, 20 000
  files, symbolic links never followed) apply per root. A file reachable from two roots (one root inside another) is
  one file: it is read once, under the first root in list order that reaches it, and that root's rules apply (omp and
  WorkBuddy sub-agents, the config files of EXECUTION-MODES). Nesting is judged by the normalized paths as listed: a
  root that is a symbolic link to a folder *inside* another root is read as its own root, so its files can be counted
  as sessions twice, while their records still count once (3.4). Codex goes further: a rollout found under two names is
  one file, however it got them (4.2 *Same file*). Response keys stay deduplicated across every root and source (3.4),
  and the startup reading order (5) spans every root.
- **Databases.** OpenCode and ZCode read one database per root; roots that name the same database file (a folder and
  its file, a symbolic link to it) are one database. Each database owns its responses like a file (3.4). A session id
  that another database of the same source already reads is skipped: at startup the databases are read in list order,
  so the earliest database that has the session keeps it, and a database found later never takes a session from
  another. A copied or backed-up database therefore adds no agents, sessions or tokens. OpenClaw reads the agent
  databases of every root, each database once (4.14); Hermes Agent the log folders of every root, each folder once
  (4.15). Devin reads one CLI database per root, like OpenCode and ZCode (4.17), Qoder IDE one `local.db` per root
  (4.18), MiniMax Code one `runtime-state.sqlite` per data folder (4.24), and Alma one `chat_threads.db` per data folder
  (4.25).
- **Detected, counted, named.** A source is detected when any of its roots exists (OpenCode, ZCode: any database file;
  WorkBuddy: any data folder). Its session count covers every root, each file, database session and log session once.
  The path a source reports (DESIGN 4, the dashboard's source rows) is its first detected root in list order, else its
  first root.
- **Configured values** (EXECUTION-MODES). A file-based agent takes the config files of the root it is read under. A
  source's own configured value is its first detected root's. Gemini CLI: the automatic roots share
  `<home>/.gemini/settings.json`; a user location's file is the `settings.json` in the folder that holds its `tmp`
  folder (in the location itself when its name is not `tmp`).
- **History** (8). The analysis reads the same union with the same rules. OpenCode and ZCode keep each database's
  identity on its own, keyed by the database path, so a database added to the list is analysed without the others
  being read again; the session rule above applies across the list's databases in list order. Files of a location that
  was removed keep their contributions like deleted files. The lists change what is read, not how a file is parsed:
  no analysis version bump, and nothing in METRICS 6 changes.
- **Editing** (DESIGN 5). A location the user adds is, in this order:
  1. refused when it is not an absolute path;
  2. refused (*already listed*) when it is the same location as a user location in the list. Two locations are the
     same when they name the same root or database, compared resolved: a WorkBuddy data folder and its `projects`
     folder, a `.factory` folder and its `sessions` folder, a Kimi Code CLI or Grok Build data directory and its
     `sessions` folder, an Antigravity store and its `conversations` folder, an OpenCode folder and its `opencode.db`,
     a ZCode data directory, its `.zcode/cli/db` folder and its `db.sqlite`, an OpenClaw agent folder and its
     `openclaw-agent.sqlite`, a Devin data folder and its `cli` folder (both name one `sessions.db`), a Qoder IDE data
     folder, its `SharedClientCache` folder and its `cache/db` folder (all name one `local.db`), a Qoder CLI config
     folder and its `projects` folder, a CodeBuddy Code or Command Code config folder and its `projects` folder, an
     OpenBitFun user data folder and its `data/token_usage` folder when neither is a home (both name one ledger), a
     MiniMax Code data folder, its `v2` folder and its `v2/sqlite` folder (all name one `runtime-state.sqlite`), a
     PI-Desktop data folder and its `sessions` folder. A Hermes home and its `logs` folder differ (the home has
     profiles), and so do a Qianwen Go data root and one account's `projects` folder in it (the root has every
     account);
  3. refused (*already in the default location*) when `automatic` is in the list and the location is the same as one of
     the roots the automatic entry reads now (the Codex homes of OpenClaw and Orca and PI-Desktop's folder included);
  4. when `automatic` is not in the list and the location is the default location (the automatic entry's first root),
     for every source but Codex, omp, Antigravity, Pi, OpenClaw and MiniMax Code: `automatic` is inserted first
     instead. For those six one chosen folder is narrower than the automatic set (Codex: the homes of OpenClaw and
     Orca; MiniMax Code: its profile folders), so it is added as a user location;
  5. refused when the list has 8 entries;
  6. otherwise appended.

  Any entry can be removed, the automatic one included, except the only remaining one: switching a source off is its
  toggle's job. Reset returns the list to `[automatic]`.
- **Migration.** A user who had chosen a folder in an earlier version (the single *Change…* setting) gets the list
  `[that folder]`, without `automatic`, so exactly the same folders are read after upgrading. The earlier setting is
  read only while the list value is absent and is never written again, so a downgrade restores the single folder.
  Storage is per platform (DESIGN 5); paths are stored absolute and `automatic` as a marker, never as a path.
- **Remote hosts** (REMOTE 3.3). Lists never apply to remote hosts: the relay reads every source's automatic roots.

## 3. Common rules

### 3.1 Timestamps
RFC 3339 / ISO 8601 with optional fractional seconds and `Z` or offset. Convert to Unix milliseconds (Int64).
Lines without a parseable timestamp are ignored except where stated.

A timestamp string is exactly `YYYY-MM-DD`, then `T`, `t` or a space, then `hh:mm:ss`, then optionally `.` and one or
more digits, then `Z`, `z`, `±hh:mm` or `±hhmm`, with ASCII digits only, nothing before or after it (no whitespace) and
at most 64 characters (after JSON unescaping). Year 0000–9999 of the proleptic Gregorian calendar (0000 is a leap
year), month 01–12, a day that exists in that month, hour 00–23, minute and second 00–59 (no leap second), offset hours
00–23 and offset minutes 00–59. Anything else is not a timestamp (`2026-10-20T10:00:00` without a zone, `+08` without
minutes, `24:00:00`). Digits after the third fraction digit are dropped. The value is computed arithmetically —
`(days since 1970-01-01 × 86 400 + seconds of the day − offset) × 1000 + milliseconds` — so every valid string has a
value, also before 1970 (negative) and past 9999-12-31 UTC (`9999-12-31T23:59:59-23:59`). Fixture cases: the
WorkBuddy session `orbit-timestamps` (`spec/tools/workbuddy_fixtures.py`; WorkBuddy accepts string timestamps, and
every source shares this parser).

### 3.2 Normalized token usage
Every response carries:

| Field | Codex (`usage` / `last_token_usage`) | Claude (`message.usage`) |
| --- | --- | --- |
| `input` (total input) | `input_tokens` (already includes cached) | `input_tokens + cache_creation_input_tokens + cache_read_input_tokens` |
| `cachedInput` | `cached_input_tokens` | `cache_read_input_tokens` |
| `cacheWriteInput` | `cache_write_input_tokens` (absent → 0) | `cache_creation_input_tokens` |
| `cacheWrite1hInput` (the part of `cacheWriteInput` written with a 1-hour lifetime) | 0 | `cache_creation.ephemeral_1h_input_tokens` (absent → 0), at most `cacheWriteInput` |
| `output` (includes reasoning) | `output_tokens` | `output_tokens` |
| `reasoning` | `reasoning_output_tokens` | `output_tokens_details.thinking_tokens` (absent → 0) |

Missing numeric fields are 0. Negative values are clamped to 0. `total = input + output`. Every other source has
`cacheWrite1hInput = 0` (their logs do not separate cache lifetimes; Claude Code writes about a third of its cache
with the 1-hour lifetime, which costs 2× input instead of 1.25×). On a repeated Claude line the field merges with
`max` like the others (4.1).

Token values and the cap: every token value read from a log is its number truncated toward zero and clamped to
0 … 10^12 (numbers: 3.6). So `12.9` counts 12; `-7`, `-1e999` and `0.5` count 0; `1e20`, `1e999` and an integer
literal too long for 64 bits count 10^12; any other value (string, boolean, null, object, array) counts 0. A
normalized field that adds values (the `input` of Claude, DeepSeek Harness, OpenCode, Gemini CLI and omp; the `output`
of OpenCode and Gemini CLI; the sums of WorkBuddy, 4.9) saturates at 10^12 too, so no field ever exceeds it. No real
response comes near; the cap keeps every total far from 64-bit overflow, and cost classes are clamped further (9.3).
Antigravity has its own, lower limit (4.8). Fixture cases: the WorkBuddy session `orbit-edge`
(`spec/tools/workbuddy_fixtures.py`).

Every response also carries `provider` (string or null): the API provider the agent says it used, only for pricing
(9.2). Codex: `payload.model_provider` of the file's first `session_meta` (`openai`, or the user's own key such as
`custom`). DeepSeek Harness: `data.message.source.provider`, else the latest `request/header` `config.provider`.
OpenCode: `data.model.providerID`. omp: `message.provider` (assistant) or the entry's `provider` (`model_usage`).
Pi: `message.provider` (assistant) or the entry's `provider` (`usage` entries); null in PI-Desktop's transcripts, whose
`providerId` is an internal id (4.13).
OpenClaw: `message.provider` (assistant).
Hermes Agent: the `provider=` field of the API-call line (4.15; `unknown` counts as null).
Factory Droid: `custom` for a model id that starts with `custom:` (the user's own model, 4.16).
WorkBuddy: `custom` for a model of the user's own provider (`custom:` / `custom-local:` ids, 4.9).
Alma: the type of the provider in Alma's settings (4.25). Every other source: null. Empty strings count as null.

Every response also carries `fast` (boolean): the request ran in a provider's fast mode, which has its own prices
(9.3). Claude: `message.usage.speed == "fast"` on any of the message's lines (merged with `or`). Every other source:
false (Codex records only the user's speed setting, not the tier a request was billed at).

### 3.3 Response timing
- `endMs` = timestamp of the usage record (Claude: the latest line of that message).
- `startMs` = when the request was sent, tracked per file as `pendingStartMs` (rules per source below). May be null.
- Valid interval: `startMs != null`, `endMs >= startMs`, `endMs - startMs <= 15 min`. Otherwise the response counts in
  totals but never in speed.
- `final`: whether the usage is the final usage. Codex responses are always final. A Claude response is final once any
  of its lines has a non-null `stop_reason`. Recent Claude Desktop versions often write only the streaming snapshot of
  sub-agent messages (output ≈ 8 tokens) and never the final usage; such responses are *unfinalized*.
- A response is *measured* when it is final and has a valid interval, and *unmeasured* when it is unfinalized and has a
  valid interval. Unmeasured responses never contribute measured speed; their time is estimated instead (6.3).
- Minimum duration: if `endMs - startMs < 500 ms`, use `startMs' = endMs - 500`.
- `speed = output / ((endMs - startMs') / 1000)` — this is end-to-end output speed and includes time to first token.
- `firstMs` = when the response's first content was written (Claude 4.1, Codex 4.2), or its first token arrived
  (Devin 4.17; WorkBuddy and CodeBuddy Code when the call's attempts are measured, 4.9; OpenBitFun with exact timing,
  4.21; Qianwen Go: `startMs` plus the usage item's `first_content_ms` when that fits inside the call's interval,
  4.23; MiniMax Code: `endMs` minus the step's decode time, 4.24; PI-Desktop: `startMs` plus the call's
  `firstTokenMs`, 4.13), else null: no other source's log says it. `firstMs − startMs` is the response's first-content
  latency (6.9 L); it is never part of the interval.

### 3.4 Deduplication
A global, bounded (65 536 entries, FIFO eviction) set of response keys shared by all files of all sources.
A key first seen in file A and later seen in file B is ignored in B (forks and resumes copy history). Claude: repeated
lines of the same key in the same file are merged (4.1, 4.4). Codex: every repeat of a key is skipped (4.2).

### 3.5 Copied history
For Codex, once `session_meta` has been read, any later line whose timestamp is earlier than `fileCreatedMs - 2000`
is copied history (forks and sub-agents copy their parent's records): ignore it completely (no totals, no speed, no
state change). For Claude and Factory Droid (4.16), copied history is removed by deduplication (3.4).

A paginated Codex sub-agent (multi-agent v2: `history_mode == "paginated"`) starts with a copy of its parent's records
written with fresh timestamps, so the timestamp rule misses them. Every line of such a rollout carries a top-level
`ordinal` (0 for the `session_meta` line), and the first `session_meta`'s `payload.subagent_history_start_ordinal` is
the first ordinal that belongs to the sub-agent (Codex: earlier records are "inherited model context"). When that
field is an *ordinal*, any later line whose own `ordinal` is an ordinal below it is copied history too: ignore it
completely, like the timestamp rule (no totals, no speed, no state change: no model, project, execution-mode facts,
work-signal actions or phase). An ordinal is an integer literal from 0 through 2^63 − 1; any other value (missing,
null, negative, fractional, exponent, string, beyond 64 bits) is no boundary for the field and catches nothing on a
line. Each line's own `ordinal` decides, never its position in the file: a malformed or truncated line does not shift
the boundary. Rollouts without the field (main threads, reverted threads with `history_base`, which start at a
non-zero ordinal and copy nothing) are unaffected. Adding this rule bumped the history analysis version (6), so days
whose logs still exist are recomputed.

### 3.6 Numbers
JSON numbers mean what Python's `json` reads: an integer literal is exact (any length), every other literal is the
nearest double (`1e999` is infinite). `NaN`, `Infinity` and `-Infinity` are not JSON: a line that contains them anywhere
is malformed (section 4).

- *Finite*: a number whose nearest double is finite. `1e999`, `-1e999` and integer literals beyond the double range
  (about 1.8 × 10^308) are not. A rule that asks for a finite number (the numeric timestamps and durations of 4.7 and
  4.9, the first-value rule of 4.9 Tokens) treats any other number like a missing value.
- *Truncated* (to an integer): toward zero, then saturated to the signed 64-bit range, so a millisecond value of
  `1e19` gives 2^63 − 1. A sum of milliseconds (omp `startMs + duration`) saturates too.
- Token values are truncated and capped as in 3.2.

## 4. Parsers

Each parser is a per-file state machine fed complete lines in order. It produces:
- response upserts (`key`, `source`, `agentId`, `model`, `startMs`, `endMs`, `firstMs`, normalized tokens; `firstMs`
  is null for every source but Claude, Codex, Devin, WorkBuddy, CodeBuddy Code, OpenBitFun, Qianwen Go, MiniMax Code
  and, in PI-Desktop's transcripts, Pi)
- the actions of 6.10 (sources with tool calls)
- phase updates (`phase`, `phaseSinceMs`, `inFlightStartMs`; `inFlightStartMs` is null whenever the phase is not
  `generating`)
- metadata (`project` = last path component of `cwd`, `cwdPath` = the full working directory, used only by 10.6,
  `model`, `isSubagent`)
- `lastLineMs` = the latest timestamp seen in the file

Lines that are not valid JSON objects are skipped and counted as malformed. Lines longer than 32 MiB are skipped.

### 4.1 Claude (Claude Code and Claude Desktop)

Source: the first line that has `entrypoint` decides: a value starting with `claude-desktop` (`claude-desktop`,
`claude-desktop-3p` on Windows) → `claudeDesktop`, anything else →
`claudeCode`. Before that, the file is `claudeCode`.

`isSubagent` = path contains a `subagents` directory component, or any line has `"isSidechain": true`.
`project` = basename of the latest `cwd`.

State: `pendingStartMs` (nullable), `preciseStart` (bool), `turnEndMs` (nullable), `phase`.

| Line | Action |
| --- | --- |
| `type == "api-request"` | `pendingStartMs = ts`, `preciseStart = true`, phase `generating` (`inFlightStartMs = ts`) |
| `type == "user"`, content contains a text block (or string content) starting with `[Request interrupted by user` | phase `idle`, `pendingStartMs = null`, `preciseStart = false`, `turnEndMs = ts` |
| `type == "user"` with `toolEndsTurn == true` (the result of a tool that ends the agent's run, such as a sub-agent's `StructuredOutput` or `SubagentHandback`; no request follows) | phase `idle`, `pendingStartMs = null`, `preciseStart = false`, `turnEndMs = ts` |
| other `type == "user"` | if not `preciseStart`: `pendingStartMs = ts`; phase `generating` (`inFlightStartMs = pendingStartMs`) |
| `type == "system"` with `subtype == "api_error"` (an attempt failed and Claude Code waits `retryInMs` before the next one, which starts with its own `api-request` line) | if the phase is `generating`: `inFlightStartMs = null` (no output is produced until the next attempt); nothing else changes |
| `type == "assistant"` | see below |
| anything else | only updates `lastLineMs` |

Assistant line:
1. `key = message.id`, else `requestId`, else `uuid`. A line with `message.model == "<synthetic>"` creates no response
   and is skipped; when it also has `isApiErrorMessage == true` (Claude Code gave up on the request: a rate limit, an
   overload after its retries, an authentication or request error) it first ends the turn: phase `idle`,
   `pendingStartMs = null`, `preciseStart = false`, `turnEndMs = ts`. Other synthetic lines (such as the one that
   closes a resumed interrupted turn) change nothing.
2. If `key` was first seen in another file: ignore the line entirely.
3. If `key` is new: create the response with `startMs = pendingStartMs` (may be null) and `firstMs = ts` (the line
   that created it), then `pendingStartMs = null`, `preciseStart = false`.
4. Merge: `endMs = max(endMs, ts)`, `firstMs = min(firstMs, ts)` (only a line of the same key in the same file with
   an earlier timestamp moves it), every token field = `max(previous, new)`, `model = message.model`.
5. `final = final || stop_reason != null`.
6. Phase from `message.stop_reason`: `"tool_use"` → `tools`; `null`/missing → `tools` when the line's
   `message.content` contains a block of type `tool_use`, otherwise `generating`; `"pause_turn"` → `generating`
   (`inFlightStartMs` = the response start, or `ts` if unknown); any other value → `idle`.
   Skipped for a replay: a line whose `ts` is not later than its response's `endMs` before step 4, when that response
   had ended before the line: it was final (step 5), or a line ended the turn after it (`endMs` not later than
   `turnEndMs`). Claude Code can append an earlier line of a message again, with its original timestamp: an older
   snapshot with `stop_reason` null after the message's `end_turn` (issue #79), or after the interruption that cut
   the message off (issue #101). A replay merges as above but changes neither the phase nor `inFlightStartMs`, also
   when the next request has already started. A message's lines before its first `stop_reason` while its turn runs
   (its other content blocks, such as parallel tool calls) and lines with a later timestamp are no replays.

### 4.2 Codex

Every line is an envelope `{ "timestamp", "type", "payload" }`.

State: `fileCreatedMs`, `subagentStartOrdinal` (nullable), `myAgentPath`, `pendingStartMs`, `streaming` (bool),
`firstOutputMs` (nullable), `sawModernUsage` (bool), `previousLegacyTotals` (nullable), `phase`.

Every later line first passes both copied-history rules of 3.5 (timestamp, then `ordinal` below
`subagentStartOrdinal`); a copied line does nothing below.

| Line | Action |
| --- | --- |
| first `session_meta` of the file | `fileCreatedMs = ts`; `subagentStartOrdinal = payload.subagent_history_start_ordinal` when it is an ordinal (3.5), else null; `project` from `payload.cwd`; `myAgentPath = payload.agent_path ?? "/root"`; `isSubagent = payload.thread_source == "subagent"` or `payload.source.subagent` exists; `threadId = payload.id`. Later `session_meta` lines (sub-agents copy their parent's) are ignored entirely. |
| `turn_context` | `model = payload.model`; `project` from `payload.cwd` when present |
| input (see below) | if not `streaming`: `pendingStartMs = ts`; phase `generating` (`inFlightStartMs = pendingStartMs`) |
| mailbox input (see below) | if not `streaming`: `pendingStartMs = ts`; the phase does not change |
| output (see below) | if not `streaming`: `firstOutputMs = ts`; then `streaming = true`; phase `generating` (`inFlightStartMs = pendingStartMs ?? ts`) |
| `token_usage_record` | modern usage (below) |
| `event_msg` + `payload.type == "token_count"` | if `sawModernUsage` and `streaming`: the response ended without a usage record — `streaming = false`, `pendingStartMs = ts`, phase `tools`. Otherwise legacy usage (below). |
| `event_msg` + `payload.type` in `task_complete`, `turn_aborted` | phase `idle`, `pendingStartMs = null`, `streaming = false` |

A `token_count` line whose `payload.rate_limits` is an object also goes to the quota reader (QUOTAS 3), whatever
the usage rules below do with it; copied history does not. The reader needs four more things of the rollout (QUOTAS 3,
10.1): the first `session_meta`'s `payload.creator_account_id` when it is a non-empty string (hashed at once, never kept
or logged), whether the line is the rollout's first with a usable window, the time of its turn (the latest
`task_started` or `user_message` event before it, else the first line read), and `isSubagent`.

Input lines:
- `event_msg` with `payload.type` in `task_started`, `user_message`
- `response_item` with `payload.type` ending in `_output`
- `response_item` with `payload.type == "message"` and `payload.role` in `user`, `developer`, `system`

Mailbox input (a message from another agent; an orchestrator may receive it while it is blocked, so it marks a
possible request start but is not proof that a request is in flight):
- `response_item` with `payload.type == "agent_message"` and `payload.recipient == myAgentPath`

Output lines:
- `response_item` with `payload.type == "reasoning"`, or ending in `_call`, or `message` with role `assistant`

Modern usage (`token_usage_record`):
1. Skip if copied history (3.5).
2. `sawModernUsage = true`. `key = payload.response_id`, else `"codex:" + threadId + ":" + ts`.
   (`threadId` = `payload.thread_id` ?? `session_meta.payload.id` ?? file path.) Skip if already seen anywhere.
3. Tokens from `payload.usage`. Ignore `turn_token_usage` and `thread_token_usage`.
4. Emit the response with `startMs = pendingStartMs`, `endMs = ts`, and `firstMs = firstOutputMs` when `streaming`
   is true (the output line that started this response), else null (the usage arrived without an output line since
   the request started, or after a `token_count` or `task_complete` ended the stream).
5. `pendingStartMs = ts`, `streaming = false`, phase `tools`.

Legacy usage (`event_msg` / `token_count`):
1. Ignore when `sawModernUsage` is true, when `payload.info` is null, or when copied history (3.5).
2. `total = info.total_token_usage`, `last = info.last_token_usage`.
3. If `previousLegacyTotals` is null → tokens = `last` (fallback `total`).
   Else `delta = total - previous` per field. If `delta.total_tokens == 0` → duplicate event, ignore (do not change
   any state). If any delta field is negative → tokens = `last`. Otherwise tokens = `delta`.
4. `previousLegacyTotals = total`.
5. `key = "codex-legacy:" + threadId + ":" + total.total_tokens`. Skip if already seen.
6. Emit with `startMs = pendingStartMs`, `endMs = ts`, `firstMs` as in modern usage step 4. Then
   `pendingStartMs = ts`, `streaming = false`, phase `tools`.

#### Orca's Codex homes

Orca (`stablyai/orca`, MIT; desktop app and headless runtime) runs Codex with a `CODEX_HOME` of its own for every
account signed in there. The automatic entry (2.1) reads each such home as it reads the default one: its `sessions`
folder is a Codex root, its `archived_sessions` sibling belongs to the daily history (8), and its `config.toml` holds
that root's configured values (EXECUTION-MODES). Quotas and accounts: QUOTAS 3 and 10. Rules:
`spec/tools/codex_homes_reference.py`; cases: `spec/fixtures/codex-homes-expected.json`, each a tree of folders, links
and rollouts to build in an empty folder, since a repository keeps no hard links.

- **Homes**, with `<data>` = Electron's app data folder as in 4.8, in this order after the default root and OpenClaw's
  Codex homes (section 2):
  1. `~/.codex`, only when the default root is not its `sessions` folder (`$CODEX_HOME` is set) and Orca keeps a home
     below, linked `sessions` included: Orca shares history through `~/.codex` whatever that variable says;
  2. account homes `<data>/orca/codex-accounts/<id>/home`;
  3. on macOS and Linux (also inside WSL), the headless runtime's account homes
     `~/.local/share/orca/codex-accounts/<id>/home`;
  4. the home older versions shared between accounts, `<data>/orca/codex-runtime-home/home`.
- **What counts**: a home whose `sessions` is a folder. `<id>`, `home` and `sessions` of an account home, and `home` and
  `sessions` of the runtime home, must be real folders: a symbolic link, or on Windows any reparse point (a junction),
  is never followed there; the folders above them may be links. Of each `codex-accounts` folder the first 256 folders
  count, in ordinal order of their names, those starting with `.` left out. Orca's marker file `.orca-managed-home` is
  not needed: homes are only read, and a rollout seen twice counts once (below). The homes of accounts removed from Orca
  count like the others.
- **While running**, the homes are resolved again at every rediscovery (5): a new account's rollouts appear within 10
  seconds, without restarting anything and with every tracked file kept, and a home that is gone leaves the list.
  While Codex has several homes (QUOTAS 3 *Several accounts*) a newly found rollout is read by its age, as at startup
  (5): one last changed before `todayStartMs - 15 min` starts at its end, since a new home can bring a long history
  and Orca moves whole histories between homes. One recursive watch on each `codex-accounts` folder serves all its
  accounts on macOS and Windows, its events outside `<id>/home/sessions` ignored; there is none per account. Where a
  watch covers one folder only (Linux), the homes' folders are watched like any root's.
- **Shared history.** Orca makes one session usable from several accounts in four ways. Each is read once and counted
  once:
  - *Linked folder* (the default of recent versions): Orca moves an account's rollouts into `~/.codex/sessions` and
    `~/.codex/archived_sessions` and replaces the home's two folders by links to them (Windows: junctions). A linked
    folder is no root, so these rollouts are read under `~/.codex` alone.
  - *Hard link* of one rollout, under the same file name, between `~/.codex/sessions` and a home: one file with two
    names (*Same file*, below).
  - *Symbolic link* to one rollout, where hard links fail: never followed (section 2), so only the original is read.
  - *Copy* into another account's home when a session is resumed there and cannot be linked: two files, two agents.
    The responses both hold count once by their keys (3.4), for the file read first (5), and what either adds later
    counts for it. An equal session id alone never drops a file, because either copy can go on.
- **Same file.** Two discovered Codex files with the same file name and the same identity are one file. The identity is
  the device and inode; on Windows the volume serial number and file index of an open handle, read only for files whose
  name was found more than once; an identity of 0, or one that cannot be read, equals nothing. The file is read under
  the name found first, in root order and then in ordinal path order; its other names are no agents, no sessions and are
  never read. A change reported for one of them is a change of the file in use. A name in use stays in use while it
  names that file, also when a name under an earlier root appears; when it goes away (Orca moved the file), the
  remaining name is read as a new file whose keys the first one already owns, as after a compression (5.3). The rule
  covers every Codex root, user locations included, and each analysis of the daily history, where the name that has
  stored contributions is the one in use, and contributions stored under a name that is gone stay and still own their
  keys, like a deleted file's. With a single Codex root (its archive is no other one) nothing is compared.
- **User locations** (2.1): a home's `sessions` folder is *already in the default location* while `automatic` is listed.
  A home added by hand before it was found automatically stays listed and is read once.
- **Known approximations.** Both copies of a session are listed and counted as sessions. Not read: account folders the
  user replaced by a link to another disk, what a history merge set aside (`sessions.orca-profile-merge`,
  `.orca-set-aside-rollouts`), Orca's token counts of its own background runs
  (`<data>/orca/background-run-usage/codex`), and development builds (`orca-dev`). Evidence: Orca's source at `801d847d`
  (`src/main/codex/history/rollouts/codex-account-home-discovery.ts`, `…/rollouts/codex-session-link.ts`,
  `…/shared-store/codex-account-history-links.ts`, `…/resume/codex-legacy-session-resume.ts`,
  `src/main/codex-accounts/managed-homes/guest-codex-account-homes.ts`); real folders for nine accounts were reported on
  Windows (issue #139). The layout on macOS and Linux, shared history and Windows hard links are not yet checked with a
  running Orca.

### 4.3 DeepSeek Harness (dsh)

Files are a sequence of independent zstd frames (section 5.1); the decoded stream is JSONL. Every event line has
`type`, `seq` (number) and `time` (Unix milliseconds, a number). Wrappers are unwrapped first: a line
`{"type":"event","event":{...}}` is processed as its inner event; a line `{"type":"snapshot","header":{...},
"records":[...]}` is processed as its header followed by each record (itself possibly an `event` wrapper) in order.

State: `sessionId`, `createdMs`, `parentSession`, `model`, `pendingStartMs`, `phase`.

| Event | Action |
| --- | --- |
| first header (`type == "session"`, or a snapshot `header`) | `sessionId = id`; `createdMs = createdAt`; `project` from `cwd`; `isSubagent = origin == "subagent"` or `delegationDepth > 0` or `parentSession` is a non-empty string; `parentSession = parentSession`. Later headers are ignored. |
| any event whose `time` is earlier than `createdMs - 2000` | fork-inherited history: ignore completely |
| `request/header` | `model = data.header.config.model` when present |
| `step/start` | `pendingStartMs = time`; phase `generating` (`inFlightStartMs = time`) |
| `assistant/message` | response (below) |
| `turn/end` | phase `idle`, `pendingStartMs = null` |
| anything else | only updates `lastLineMs` |

`assistant/message`:
1. `key = data.message.id`, else `"dsh:" + sessionId + ":" + seq`. Skip the event entirely if the key was seen anywhere.
2. When `data.usage` is an object, emit a response with `startMs = pendingStartMs`, `endMs = time`, `final = true`,
   `model = data.message.source.model ?? model`, and tokens `input = inputTokens + cacheReadTokens + cacheWriteTokens`,
   `cachedInput = cacheReadTokens`, `cacheWriteInput = cacheWriteTokens`, `output = outputTokens`, `reasoning = 0`
   (dsh does not report reasoning separately; it is included in `outputTokens`).
3. `pendingStartMs = null`; phase `tools` when `data.message.content` has a block of type `tool-call`, else `idle`.

`lastLineMs` is the latest `time` seen (excluding ignored inherited events). Verified against dsh's own session
statistics: the sum of `step/start → assistant/message` intervals equals dsh's `llmMs`, and the token sums equal its
`tokenUsage` totals.

### 4.4 Response upserts
A response is identified by its key. The first emission is a *completion* (used for live events, 6.4). Later
emissions with the same key in the same file are *updates*: the engine replaces the stored response.

### 4.5 OpenCode

OpenCode (2.x) stores everything in one SQLite database in WAL mode. It is opened read-only (`mode=ro`, never
written), with a busy timeout of 2 s, and every read is a short transaction so OpenCode's checkpoints are never
blocked. When OpenCode is not running it closes the database cleanly and deletes `opencode.db-wal` and
`opencode.db-shm`; a `mode=ro` open then either fails (macOS) or creates those two files (Windows `winsqlite3`), which
the app must never do. So: when the database header says WAL (bytes 18 and 19 are both 2) and no `-wal` file exists,
open with `immutable=1` directly, which reads the database file alone and creates nothing; otherwise open `mode=ro`,
and if that fails while no `-wal` file exists, fall back to `immutable=1`. Drop an immutable connection on the next
change of `opencode.db` or as soon as a `-wal` file appears, and reopen with `mode=ro`. A database without the tables `session_v2` and `session_message` is reported as unsupported (warning
`unsupportedFormat`) and contributes nothing.

Agents: one per session row. Agent id `opencode:<session_v2.id>`; `project` = basename of `session_v2.directory`;
`isSubagent = session_v2.parent_id IS NOT NULL`; parent link `opencode:<parent_id>` when that session is tracked;
`model` = the latest assistant `data.model.id`; `lastLineMs` = the latest `session_message.time_updated` of the
session.

Rows of `session_message` are processed per session in `seq` order; `data` is JSON:

| `type` | Action |
| --- | --- |
| `assistant` | Fork copies are ignored: skip rows whose `data.time.created < session_v2.time_created - 2000`. If `data.time.streamed` is absent the request is in flight: phase `generating`, `inFlightStartMs = data.time.created`, no response yet. Otherwise emit a response (key = row `id`) when `data.tokens` is an object: `startMs = data.time.created`, `endMs = data.time.streamed` (the stream end; tool execution between `streamed` and `completed` is not generation), `final = true`, `model = data.model.id`, tokens `input = tokens.input + tokens.cache.read + tokens.cache.write`, `cachedInput = tokens.cache.read`, `cacheWriteInput = tokens.cache.write`, `output = tokens.output + tokens.reasoning` (OpenCode reports reasoning separately), `reasoning = tokens.reasoning`. Phase afterwards: `tools` when `data.finish == "tool-calls"`, else `idle`. A later update of the same row replaces the response (4.4). |
| `compaction` | When `data.tokens` is an object: a response with the same token mapping, `startMs = data.time.created ?? null`, `endMs = data.time.completed ?? time_updated`, `model = data.model.id`. No phase change. |
| `idle` | phase `idle` |
| anything else | no change |

Verified on real data: per-session sums of these responses equal OpenCode's own `session_v2.tokens_*` totals except
for small background calls (titles) that OpenCode never stores as messages.

### 4.6 Gemini CLI

#### Format eras

| Versions | Session file | What changes for us |
| --- | --- | --- |
| ≤ v0.38 | `session-*.json` (sub-agents `<id>.json`): one pretty-printed JSON object, rewritten in place | Legacy snapshot (below) |
| v0.39 – v0.63 | `*.jsonl`, append-only | Full-history checkpoints `{"$set":{"messages":[…]}}` (v0.44+); failed requests (v0.54+) and aborted requests (v0.57+) are rolled back with a checkpoint |
| ≥ v0.64 | `*.jsonl`, append-only | `$patch` deltas replace checkpoints; rollbacks write `$rewindTo` |

Other version boundaries used below: ≤ v0.31 a response without text is first written when its tool calls finish;
v0.44+ every tool-result submission writes a `user` record; v0.54+ usage and thoughts are written only for the
successful stream attempt; v0.37+ sub-agents live in a per-parent directory; v0.29+ project directories are slugs.

#### Layout and discovery

- `<root>/<projectDir>/chats/<file>` — main sessions. `<file>` = `session-<YYYY-MM-DDTHH-MM>-<sessionId[0:8]>.jsonl`
  (UTC minute; a same-minute collision inserts `-<n>` before the short id).
- `<root>/<projectDir>/chats/<parentSessionId>/<sessionId>.jsonl` — sub-agents (v0.37+). Both ids have every
  character outside `[A-Za-z0-9_-]` replaced by `_`. Nested sub-agents are stored flat under the *main* session id.
- v0.33 – v0.36 wrote sub-agents as `session-*.json` directly in `chats/` (identified only by `kind`).
- `<projectDir>` is a slug of the project folder name (`agent-speed`, `agent-speed-1`, …) containing a `.project_root`
  file with the absolute project root (v0.29+; lowercased on Windows), or, for older versions, the SHA-256 hex of
  the project root. `<root>/../projects.json` maps project roots to slugs.
- Discovery: regular files (never symlinks) ending in `.jsonl` or `.json` whose path relative to the root is exactly
  `<projectDir>/chats/<file>` or `<projectDir>/chats/<dir>/<file>`. Nothing else under `tmp` is a session
  (`checkpoint-*.json`, `logs.json`, tool outputs, plans). Temporary and backup files (`*.tmp-<pid>`,
  `*.unreadable-<ms>`) do not match.
- Docker/Podman sandbox sessions are written to an ephemeral host temp directory and are out of scope.

`.jsonl` files use the line reader of section 5. `.json` files are whole-document snapshots (Legacy, below).
The startup reading order (section 5) covers all Gemini roots together.

#### Record classification

Every line is one JSON object, classified in this order (Gemini's own loader uses the same order):

1. `$rewindTo` is a string → rewind
2. `$patch` is an object → patch
3. `id` is a string → message record (`type`: `user`, `gemini`, `info`, `warning`, `error`)
4. `$set` is an object → metadata update
5. `sessionId` and `projectHash` are strings → header (first line of every file)
6. anything else → ignored

A message record is the complete message. The same `id` is appended again whenever the message changes (tool calls
attached, rarely tokens attached late, tool results masked); a later record replaces the earlier one and keeps the
original `timestamp`. A message `timestamp` is its creation time, never its update time. A tool call `timestamp` is the
time its batch of tool calls finished (all calls of a batch share it).

#### Timing model

- A `user` record is written immediately before the API request is sent: after compression, tool-output masking, model
  routing and loop detection, before `BeforeModel` hooks and connection retries. From v0.44 tool results are submitted
  as a `user` record too; before v0.44 the next request starts right after the tool calls are recorded on the previous
  `gemini` message.
- A `gemini` record is created once, after the last stream chunk (and after `AfterModel` hooks), already carrying the
  final `tokens` (from v0.32; earlier only when the response had text). The stream start is never recorded.
- Therefore `startMs` = latest `user` record, or the tool-call completion time when no `user` record followed it;
  `endMs` = the `gemini` record `timestamp`. The duration includes time to first token, 429 back-off and mid-stream
  retries of the same request.

State: `sessionId`, `pendingStartMs`, `pendingMarker` (id of the record that set `pendingStartMs`),
`seenToolCallIds` (set), `phase`; all start empty / `idle`.

| Record | Action |
| --- | --- |
| header | `sessionId`; `isSubagent` when `kind == "subagent"`; `startTime`, `lastUpdated` count for `lastLineMs`. A header that carries a `messages` array (a legacy object written on one line) is replayed like a legacy file. |
| `$set` | `lastUpdated` counts for `lastLineMs`; `kind`, `sessionId` as in the header; a non-empty string `summary` → phase `idle`, `pendingStartMs = null` (a sub-agent writes it when it finished; a main session only receives it from a later process); a `messages` array → checkpoint (below). Other keys are ignored. |
| `$rewindTo` | phase `idle`, `pendingStartMs = null` (user `/rewind`, cancelled or failed request). Responses are never removed. |
| `$patch` | if phase is `generating` and `$patch.removeIds` contains `pendingMarker` → phase `idle`, `pendingStartMs = null`. Nothing else. |
| `user` | `pendingStartMs = ts`, `pendingMarker = id`, phase `generating` (`inFlightStartMs = ts`) |
| `error` | phase `idle`, `pendingStartMs = null` (the interactive CLI writes it when a request failed) |
| `info` whose `content` is exactly the string `Request cancelled.` | phase `idle`, `pendingStartMs = null` (the interactive CLI writes it when the user cancels, before any rollback record) |
| other `info`, `warning`, other types | only `lastLineMs` |
| `gemini` | see below |

Message records without a parseable `timestamp` are ignored.

`gemini` record:
1. `key = id`. If the key was first seen in another file, ignore the record entirely (including its tool calls).
2. If `tokens` is an object:
   - New key: emit a response with `startMs = pendingStartMs`, `endMs = ts`, `final = true`, `model = model`. Exception:
     when the record already carries tool calls with parseable timestamps and `ts >=` the earliest of them, the
     message was created when its tools finished (≤ v0.31), the stream end is unknown, and `startMs = null`. Then
     `pendingStartMs = null`, `pendingMarker = null`. Phase `tools` when `content` has no visible text (a string
     that is empty after trimming, or no non-thought `text` part) or contains a `functionCall` part; otherwise `idle`.
   - Known key (same file): replace the tokens, `model = model ?? previous`, `endMs = max(endMs, ts)`. Phase unchanged.
3. Tool calls: the entries of `toolCalls` that have a string `id` not yet in `seenToolCallIds` are new (add them).
   If there are new calls:
   - one of them is named `complete_task` with `status == "success"` → phase `idle`, `pendingStartMs = null`
     (a sub-agent finished);
   - else all new calls have `status == "cancelled"` → phase `idle`, `pendingStartMs = null` (nothing is submitted);
   - else phase `generating`, `pendingStartMs` = the latest `timestamp` of the new calls (else `ts`),
     `pendingMarker = id`, `inFlightStartMs = pendingStartMs`.
4. A `gemini` record without `tokens` and without new tool calls changes nothing (synthetic turns: compression
   acknowledgement, binary-content acknowledgement, interrupted-response placeholder).

Step 2 runs before step 3, so a record that both creates a response and reports finished tools ends in the phase of
step 3.

Checkpoint (`$set.messages`, v0.44 – v0.63): for every `gemini` message in it that has `tokens` and whose key is not
owned by another file: a known key is updated as in step 2; an unknown key (only possible when reading started
mid-file) is emitted with `startMs = null`. A checkpoint changes no other state, except: if phase is `generating` and
no message in it has `id == pendingMarker`, the in-flight request was rolled back → phase `idle`,
`pendingStartMs = null`.

Tokens (`tokens` is Gemini's `usageMetadata`; missing fields are 0, negatives clamp to 0):

| Field | Value |
| --- | --- |
| `input` | `tokens.input + tokens.tool` |
| `cachedInput` | `tokens.cached` |
| `cacheWriteInput` | 0 |
| `output` | `tokens.output + tokens.thoughts` |
| `reasoning` | `tokens.thoughts` |

`tokens.input` is `promptTokenCount` (already includes cached content); `tokens.output` is `candidatesTokenCount`
(excludes thoughts); `tokens.tool` is `toolUsePromptTokenCount`: results of server-side tools (search grounding, code
execution, URL context) fed back to the model as input and not part of `promptTokenCount`. `tokens.total` is the sum of
all four, so normalized `input + output == total`. `tokens.total` itself is not used.

Metadata:
- `lastLineMs` = the latest parseable timestamp among header/`$set` `startTime` and `lastUpdated`, message `timestamp`,
  `toolCalls[].timestamp` and `thoughts[].timestamp` of every record, including records ignored by deduplication.
  Messages inside checkpoints are not scanned.
- `model` = the model of the latest response created or updated in this file.
- `project` = basename of the trimmed contents of `<projectDir>/.project_root` (split on `/` and `\`); else the key of
  `<root>/../projects.json` `projects` whose value equals the `<projectDir>` name; else null. The session file itself
  never records the working directory. Read once per project directory and cache.
- `isSubagent` = `kind == "subagent"` (header or `$set`), or the file is inside `chats/<dir>/`.

#### Legacy `.json` (≤ v0.38)

The file is one JSON object `{sessionId, projectHash, startTime, lastUpdated, messages[], kind?, directories?,
summary?}`, rewritten in place (not atomically) on every change. Whenever its size or modification time changes, read
the whole file (files over 64 MiB are not read and carry the `partialHistory` warning) and parse it. On a parse failure
(caught mid-write) count one malformed line and keep the previous state. On success reset the file's parser state
(never the dedupe set) and replay: the object as a header, then each `messages` element in order as a message record
with the rules above. Responses of earlier snapshots missing from the new one (rewound) stay recorded; same-key
emissions are updates (4.4). The startup rules of section 5 apply (files modified before `todayStartMs - 15 min` are
not read).

#### Deduplication and copied history

- `key` = message `id` (random UUID), shared global dedupe set (3.4): the first file that emits a key owns it.
- Resuming a `.jsonl` session appends to the same file; nothing is copied.
- Resuming a legacy `.json` session (v0.39+) copies its header and every message, unchanged, into a new file with the
  same name plus `l` (`….json` → `….jsonl`); the `.json` stays. The copied responses are owned by the `.json` (older
  modification time, read first) and ignored. If the `.json` was not read, the copies count with their original
  timestamps, normally before today.
- When a `.jsonl` cannot be reloaded on resume, Gemini rewrites it atomically (rename): the identity change resets the
  file (section 5); the same keys merge as same-file updates.
- `$set.messages` checkpoints repeat messages already in the file; they merge by key.

#### Known approximations

- `tools` vs `idle` after a response: Gemini writes a response's tool calls only after they finish, so a response
  that has text *and* calls tools shows `idle` while its tools run (and while they await approval). A final answer
  with empty text after a tool result shows `tools` until the 300-second staleness rule.
- Before v0.44 the next request's start is the tool-completion time, which also includes compression, masking and
  routing that run before the request.
- Up to v0.53 Gemini writes a `gemini` record for an invalid stream attempt before retrying; the retry's response
  then has `startMs = null` (totals only). v0.54+ record only the successful attempt, so tokens of failed attempts are lost.
- LLM calls that Gemini does not record (chat compression, model-routing classifier, next-speaker check, loop
  detection, session summaries, helper tools) are not counted; totals are lower than Gemini's `/stats`.
- Before v0.54 failed requests are not rolled back and before v0.57 cancelled ones are not: the interactive CLI's
  `error` / `Request cancelled.` records end the phase; in `-p` and ACP sessions the phase stays `generating` until
  staleness. A quota fallback that adds tool results without sending them also leaves `generating` until staleness.
- If the previous `gemini` message has no tokens when a new response's usage arrives, Gemini attaches the new usage
  to that older message: the response is emitted under the older key with an invalid interval (totals only).
- Derived from the Gemini CLI source (v0.66, evidence in `spec/research/gemini-cli.md`); not yet verified against real
  session files.

Reasoning effort and speed: Gemini CLI records neither (EXECUTION-MODES); only a configured effort is read, from
`<home>/.gemini/settings.json` (a user location's own file: 2.1).

### 4.7 omp (oh-my-pi)

omp (`can1357/oh-my-pi`, MIT) is a fork of pi (`badlogic/pi-mono`) with its own JSONL session files. Upstream pi
(`~/.pi/agent/sessions`, no request durations) is out of scope. Every model response is written once, complete, after
its stream ended, with omp's own request start (`message.timestamp`) and measured request duration
(`message.duration`); nothing is written while a request is in flight. Evidence: `spec/research/omp.md`.

#### Format eras

| Versions | Change | Effect on these rules |
| --- | --- | --- |
| ≤ 2.3 | binary `pi`, root `~/.pi/agent/sessions`, session version 2 | out of scope |
| 3.0 – 6.9.0 | root `~/.omp/agent/sessions`, session version 3; assistant messages have no `duration` | `endMs` = entry timestamp |
| 6.9.69+ | `duration` and `ttft` on assistant messages | `endMs = timestamp + duration` |
| 16.3+ | the first physical line is a fixed 256-byte `title` slot, rewritten in place | ignored |
| 17.2.5 – 17.2.8 | bucket folders named `<scope>-<basename>-<sha256>` (17.2.9 migrates them back) | none |
| 18.1+ | `model_usage` entries (side calls), `completedAt` on assistant messages, `runtime` on entries | side calls count in totals; second `endMs` fallback |

omp migrates older session files on load and rewrites them on its next write; files written today come almost
entirely from 18.x.

#### Roots and discovery

- Automatic roots (section 2): the default root, then one root per named profile. Profile names are the folders in
  `~/<cfg>/profiles` and, on macOS when `$XDG_DATA_HOME` is set, in `$XDG_DATA_HOME/omp/profiles`. A profile's root is
  `$XDG_DATA_HOME/omp/profiles/<name>/sessions` on macOS when `$XDG_DATA_HOME/omp/profiles/<name>` exists, else
  `~/<cfg>/profiles/<name>/agent/sessions`. Profiles ignore `$PI_CODING_AGENT_DIR`. `XDG_*` variables are never used on
  Windows. Roots that do not exist are skipped; a path listed twice is scanned once.
- Sessions written to custom folders (`--session-dir`, `--session`, `PI_CODING_AGENT_SESSION_DIR`; omp lists them in
  `<agent dir>/custom-session-files/`) are read only when a user location (2.1) points at their folder.
- A root that is also the Pi root (4.13), or lies inside it, is not read as omp: omp inherited Pi's
  `PI_CODING_AGENT_DIR`, and before Pi was a source users pointed the omp setting at `~/.pi/agent/sessions`. Those
  files are Pi's.
- Layout: `<root>/<bucket>/<YYYY-MM-DDTHH-MM-SS-mmmZ>_<sessionId>.jsonl` are main sessions (`<bucket>` encodes the
  working directory, `sessionId` is a UUIDv7); `<root>/<bucket>/<stem>/<name>.jsonl` belong to the session
  `<stem>.jsonl` (task sub-agents `<AgentId>.jsonl`, advisors `__advisor.jsonl` / `__advisor.<slug>.jsonl`, seance
  consults); a sub-agent's own children nest the same way under `<stem>/<AgentId>/`.
- Discovery: regular files (never symlinks) whose name ends in `.jsonl` and whose path relative to the root has at
  least two components, within the depth limit of section 2. Every file or folder whose name starts with `.` is
  skipped (`omp gc --compress` stages copies in `.omp-gc-compress-*`; rewrite temps are `.<name>.jsonl.<id>.tmp`).
  Windows move-aside backups (`*.jsonl.<id>.bak`), archives (`*.jsonl.gz` under `<agent dir>/archive`, outside the
  root) and artifacts (`*.log`, `*.md`, `*.patch`, `draft.txt`) do not match. Collab replicas (`~/.omp/collab`),
  `omp render` working copies and sub-agents of `--no-session` runs are outside every root.

Writes are single-line appends or full rewrites through a temp file renamed over the transcript (a new identity:
section 5 resets the file). The title slot is overwritten in place without changing the file size.

#### Record classification

Every line is one JSON object, classified by `type`:

1. `title` — the title slot. Ignored entirely.
2. `session` — the header. Only the first one counts; later headers are ignored entirely.
3. `message` — by `message.role`: `user`, `developer`, `assistant`, `toolResult`; any other role (`bashExecution`,
   `pythonExecution`, `fileMention`, `custom`, `hookMessage`) only updates `lastLineMs`.
4. `model_usage` — a side model call.
5. `custom` with `customType == "session_exit"` — the omp process ended.
6. anything else (`model_change`, `thinking_level_change`, `service_tier_change`, `compaction`, `branch_summary`,
   `custom_message`, other `custom`, `label`, …) — only `lastLineMs`; the two selections also set the entry's branch
   context (EXECUTION-MODES).

Lines before the header are ignored. Entries other than the header without a string `id` (version-1 files from before
2026) or without a parseable `timestamp` are ignored entirely. When reading a file starts at an offset greater than 0
(section 5), its header is read first: the first line of type `session` among the first two lines of the file (the
title slot precedes it since 16.3).

#### Timing model

- An assistant `message` entry is appended once, at the end of its stream and before its tools run. Partial streaming
  output is never persisted; there is no record while a request is in flight.
- `message.timestamp` (Unix ms) is taken when the provider call starts, immediately before the request is built and
  sent; it is never rewritten (not on in-provider retries, not on copies). `message.duration` (ms, monotonic) runs from
  that instant to the end of the stream. `message.completedAt` (18.1+) is the wall clock when the message ended.
- Therefore `startMs = message.timestamp`; `endMs = startMs + duration` (truncated to whole milliseconds; `duration`
  has sub-millisecond digits) when `startMs` is known and `duration` is a finite number ≥ 0, else `completedAt`
  (truncated) when it is a finite number > 0, else the entry `timestamp`. The interval includes request building, time
  to first token and in-provider retries with their back-off; it excludes agent-level work before the call.
- The input entry (`user`, `developer`), or the tool result that completes a batch, is written a few milliseconds
  before the next request starts; it starts the in-flight estimate.

State: `headerMs` (nullable), `pendingToolCalls` (set of ids), `phase` (starts `idle`).

| Record | Action |
| --- | --- |
| header | `headerMs` = its `timestamp`; `project` from `cwd`; the header `timestamp` counts for `lastLineMs` |
| any entry whose `timestamp` is earlier than `headerMs - 2000` | copied history (forks, branches, imports, moves): ignore completely |
| `message` / `user` or `developer` | phase `generating`, `inFlightStartMs = ts`; `pendingToolCalls` cleared |
| `message` / `assistant` | response (below) |
| `message` / `toolResult` | remove `message.toolCallId` from `pendingToolCalls`. If `message.toolName == "yield"` and `message.isError` is not `true` → phase `idle` (a sub-agent's final yield ends its run). Else if phase is `tools` and `pendingToolCalls` is empty → phase `generating`, `inFlightStartMs = ts`. |
| `model_usage` | side-call response (below); no phase change |
| `custom` / `session_exit` | phase `idle`, `pendingToolCalls` cleared |
| anything else | only `lastLineMs` |

`message` / `assistant` (`m` = `message`):
1. Skip the entry (only `lastLineMs`) unless `m.model`, `m.provider` and `m.api` are strings and `m.usage` is an
   object (omp's own statistics apply the same guard).
2. `stamp` = `m.timestamp` truncated to an integer when it is a finite number > 0, else the entry `timestamp` (ms).
   `key = "omp:" + id + ":" + stamp` (decimal). If the key was first seen in another file, ignore the entry: no
   response and no phase change (it still counts for `lastLineMs`). A repeat in the same file is an update (4.4).
3. `stopReason` = `m.stopReason`; a missing or non-string value counts as `aborted`.
4. When at least one of `usage.input`, `usage.output`, `usage.cacheRead`, `usage.cacheWrite` is > 0, emit a response:
   `startMs = m.timestamp` when it is a finite number > 0 (else null), `endMs` as in the timing model, `final = true`,
   `model = m.model`, tokens below. When `stopReason` is `error` or `aborted`, `startMs = null` (totals only: failed
   and interrupted requests carry partial or no output). Messages whose four fields are all 0 (abort placeholders, the
   synthetic message that closes a resumed interrupted turn) produce no response.
5. Phase, also when step 4 emitted nothing: `stopReason` `error` or `aborted` → `idle`, `pendingToolCalls` cleared.
   Else when `m.content` has blocks of type `toolCall` with a string `id` and `stopReason` is `toolUse`, `stop` or
   `length` → `tools`, `pendingToolCalls` = those ids (omp runs tool calls under `stop` too; under `length` it writes
   skipped results and continues). Else when `stopReason == "stop"` and `m.stopDetails.type == "pause_turn"` →
   `generating`, `inFlightStartMs = endMs` (omp samples again). Otherwise `idle`.

`model_usage` (18.1+) records side calls billed to the session (`purpose`: `auto-thinking`, `job-widget`, `ttsr`,
`memory`, `find`, `task-completion-probe`, `auto-prewalk`, `auto-graph`, `unexpected-stop`, …). Same guard as step 1
on the entry's own `model`, `provider`, `api` and `usage`; `key = "omp:" + id + ":" + <entry timestamp ms>`,
deduplicated like step 2. When one of the four token fields is > 0, emit `startMs = null`, `endMs = ts`,
`final = true`, `model = model`. These responses never set the agent's `model`.

Verification target (once real files are available): per file, the token sums equal what `omp stats` stores for it (it
reads exactly the assistant messages and `model_usage` entries), and each response's speed equals omp's own
`output * 1000 / duration`.

#### Tokens

`usage` is omp's normalized `Usage` (every provider maps into it). Missing or non-numeric fields are 0, negatives clamp
to 0.

| Field | Value |
| --- | --- |
| `input` | `usage.input + usage.cacheRead + usage.cacheWrite` |
| `cachedInput` | `usage.cacheRead` |
| `cacheWriteInput` | `usage.cacheWrite` |
| `output` | `usage.output` |
| `reasoning` | `usage.reasoningTokens` (absent → 0) |

`usage.input` is non-cached input only; `usage.output` already includes thinking and tool-call arguments, and
`reasoningTokens` is a subset of it (absent when the provider does not report it). `usage.totalTokens` and
`usage.orchestration` are not used (see approximations).

#### Metadata

- `project` = basename of the header `cwd` (split on `/` and `\`); null before the header is read.
- `model` = `message.model` of the latest assistant response created or updated in this file.
- `isSubagent` = the file's path relative to its root has three or more components (it lives inside a session's
  artifacts folder: task sub-agents, advisors, seance consults). The header's `parentSession` is not used (forks and
  branched main sessions carry it too).
- `lastLineMs` = the latest parseable `timestamp` of the header and of every entry that is not copied history,
  including entries ignored by deduplication and entries without usage.

#### Deduplication and copied history

- The key combines the entry `id` with the message's own `timestamp`; both survive every copy omp makes, and omp's
  statistics deduplicate on the same pair (first file wins). The shared dedupe set (3.4) applies.
- Copies with a fresh header: `/fork`, `/tree` branches, `--fork`, seance consults, the move to a sibling file when
  another process owns the session, `persistCopy`. Copied entries keep their `id` and `timestamp` while the new header
  gets the current time, so the copied-history rule removes them even when the source file is gone. A header
  timestamp is set only when a session identity is created, never by lazy materialization or rewrites.
- Imports: `/resume @claude` converts a Claude Code transcript into a new omp session, keeping each record's original
  timestamp and Claude's usage under new entry ids (`/resume @codex` imports no usage). Those API calls are already
  counted under `claudeCode` with other keys; the copied-history rule removes them.
- Copies without a fresh header: forks and moves also copy the source's artifacts folder in the background, which
  duplicates its sub-agent transcripts byte for byte. Only the dedupe set removes them; the copies are extra idle
  agents without responses of their own.
- Rewrites of the same file (migrations, `/rename` without a title slot, discarding a failed retry turn, recovery,
  `omp gc --compress` on macOS, which replaces the file): section 5 resets the file and the same keys merge as
  same-file updates. A response removed by a rewrite stays recorded.
- Resume appends to the same file.

#### Known approximations

- `usage.orchestration` (provider-side orchestration tokens: billed and part of `totalTokens`, but not part of the
  conversation) is not counted, so normalized `input + output` can be lower than `totalTokens`.
- Error and aborted responses count in totals only; their partial streams never contribute speed.
- In-flight state is inferred from neighbouring records. A brand-new session has no file until its first assistant
  message completes, so the first request of every new session is invisible while in flight (it appears with its full
  timing when it ends).
- Agent-level retries (overload, rate limit, network) start a new request without writing a record: the phase stays
  `idle` during the back-off and the retried request; its response still has exact timing.
- Interrupting while tools run writes aborted tool results and ends the turn without a final record: the phase shows
  `generating` until the 300-second staleness rule.
- In-provider retries keep the original `timestamp`, so their back-off lowers the measured speed. Providers that run
  tools inside one stream (Cursor exec channel, Devin, GitLab Duo workflows) include that tool time in `duration`.
- Calls omp does not record are not counted (compaction summaries, titles, branch summaries, unpersisted refusals and
  empty error turns, every side call before 18.1); totals match `omp stats`, not the provider bill.
- GitLab Duo writes no `duration`; before 18.1 its responses end at the entry timestamp (a few ms after the stream).
- Sub-agents nested deeper than the depth limit are not tracked.
- Derived from the omp source (v18.12.6, evidence in `spec/research/omp.md`); not yet verified against real session
  files.

### 4.8 Antigravity

Google Antigravity (the `agy` CLI, which replaced Gemini CLI for personal accounts on 2026-06-18; the 2.x desktop app;
the Antigravity IDE; IDE extensions) runs a local language server that keeps one SQLite database per conversation.
Every model call is a `PLANNER_RESPONSE` step row that carries its own usage and timestamps. Evidence:
`spec/research/antigravity.md`.

#### Format eras

| Era | Conversation store | Effect on these rules |
| --- | --- | --- |
| Antigravity IDE 1.x, agy before 1.0.7 | `conversations/<id>.pb`, `implicit/<id>.pb`: encrypted protobuf | out of scope (never decrypted) |
| agy 1.0.7 – 1.4.4, desktop app and IDE 2.x (since about June 2026) | `conversations/<id>.db`: SQLite (WAL) with protobuf blobs | read (below) |
| forks in agy 1.2.17 | both `<id>.pb` (at fork time) and `<id>.db` (once the fork continues) | only the `.db` |
| newer builds | also `brain/<id>/.system_generated/logs/transcript.jsonl` | out of scope (no usage) |

The database schema (`PRAGMA user_version = 1`, 7 tables) and the protobuf field numbers below are unchanged from agy
1.0.7 to 1.4.4; the IDE writes the same schema (verified at 2.2.1).

#### Stores and discovery

- Stores (section 2): `~/.gemini/antigravity-cli` (CLI), `~/.gemini/antigravity` (desktop app, IDE extensions, IDE
  1.x), `~/.gemini/antigravity-ide` (IDE 2.x). A store is the language server's `--app_data_dir`; no environment
  variable moves it. A store folder whose name ends in `-backup` (`antigravity-backup` holds a copy of `antigravity`)
  is never read, not even when a user location (2.1) names it. A user location that names a folder called `conversations`
  is used as that folder directly.
- T3 Code's stores (section 2): T3 Code (desktop app and `t3` server, macOS, Linux and Windows) runs Antigravity over
  ACP (10.5) with one store per provider instance, `<t3>/userdata/providers/antigravity/<instance>/antigravity-acp`
  (`<instance>` is the SHA-256 of the instance id; T3 Code starts the CLI with `--gemini-dir <instance folder>
  --app-data-dir antigravity-acp`). `<t3>` is `$T3CODE_HOME` trimmed when that is not empty, `~` alone meaning the home
  folder and a leading `~/` or `~\` the home folder joined with the rest; when the result is not an absolute path
  (macOS and Linux: starting with `/`; Windows: a drive letter, `:` and a separator, or `\\`) no T3 Code store is looked
  for, since T3 Code resolves it against its own working folder. Unset or blank: `~/.t3`. A `--base-dir` on T3 Code's
  command line is not known and not followed, and development builds' `<t3>/dev` is not read. The automatic entry adds,
  after the native stores, the `antigravity-acp` store of each direct folder of `<t3>/userdata/providers/antigravity`
  that is not a symlink and whose store has a `conversations` folder, in ordinal order of the folder names; folders of
  deleted instances count like the others, and missing or unreadable folders are ignored. Roots are resolved at
  monitor startup and on history analysis (including Refresh): a new instance needs a monitor restart for live
  tracking, while new conversations in a resolved store use the existing watcher. No instance is saved in settings.
  User locations keep their meaning: a providers or instance folder named as one reads nothing.
- Orca's session folders (section 2): Orca (desktop app, 1.4.295 and later) runs each Antigravity chat as its own
  `agy acp` with a store of its own, the chat's slot `<sessions>/<slot>` (`--app-data-dir`; `<slot>` is a hash of the
  chat id, and agy's folder stays `~/.gemini`). `<sessions>` is `<data>/orca/agy-sessions`, `<data>` being Electron's
  app data folder: macOS `~/Library/Application Support`, Windows `%APPDATA%` (unset or blank:
  `~\AppData\Roaming`), Linux `$XDG_CONFIG_HOME` when not blank, else `~/.config`. On Windows, a slot that cannot be
  named relative to `~/.gemini` (the two on different drives) is `~/.gemini/sessions/<slot>` instead. Orca deletes a
  chat's slot with the chat, and moves an older conversation's database into the slot when the chat resumes it (the
  shared dedupe set keeps its responses counted once).
  - The automatic entry adds, after T3 Code's stores, each session folder as one root, whether or not it exists (like
    the native stores): new chats need no restart and no watcher of their own. A session folder's databases are
    `<sessions>/<slot>/conversations/<uuid>.db` for every direct folder `<slot>` that is not a symlink and whose name
    does not end in `-backup`, in its `conversations` folder when that is not a symlink either; the discovery rules
    below apply inside it.
  - A conversation that names no workspace shows its store's folder name; one whose store lies directly in a folder
    named `agy-sessions`, or in `sessions` inside `.gemini`, shows `orca` instead of the slot's hash, however its root
    was given. A session folder's configured value (Metadata, below) comes from `~/.gemini/config/config.json`, as
    Orca passes no `--gemini-dir`; a slot named as a user location is a store like any other.
  - Not read: Orca's own account homes (an agy `--gemini-dir` inside Orca's state folder) and development builds'
    `orca-dev`. User locations keep their meaning: a session folder named as one reads nothing, a slot is a store.
  - Evidence: Orca's `src/main/antigravity/antigravity-session-store.ts` (2026-12); the layout verified on Windows
    (issue #105), macOS and Linux follow Electron's `appData` and are unverified.
- Discovery: regular files (never symlinks) directly inside `<store>/conversations/` whose name is a UUID (8-4-4-4-12
  hexadecimal digits, any case) followed by `.db`. Not sessions: `*.db-wal`, `*.db-shm`, `*.pb`, `implicit/`,
  `*.trajectory.json` (sidecars of third-party exporters), `conversation_summaries.db` (in the store folder), `brain/`,
  `annotations/`, `log/`.
- Each database is one agent: agent id = absolute path of the `.db`; conversation id = its file name without `.db`. It
  counts as one file for discovery statistics and the 20 000-file limit.
- Gemini CLI (4.6) never reads below these stores, so nothing is counted twice between the two sources.

#### Opening and querying

Each database is opened with the rules of 4.5: read-only (`mode=ro`, never written), busy timeout 2 s, short read
transactions; when the header says WAL (bytes 18 and 19 are both 2) and no `-wal` file exists (a closed
conversation), open with `immutable=1`; otherwise open `mode=ro`, falling back to `immutable=1` only when no `-wal`
file exists; an immutable connection is dropped on the next change of the `.db` or as soon as a `-wal` appears. Never
create a file. A database that cannot be opened or queried contributes nothing and is retried on its next change; one
without a `steps` table with the columns below carries the warning `unsupportedFormat` and contributes nothing (no agent).

Only these queries run (`?` = the cursors of 5.4, `-1` for a complete read). The size guards keep large blobs unread:
`gen_metadata` rows embed the whole prompt and reach hundreds of MB, so a row whose `size` column exceeds 1 MiB (or is
not an integer) or whose blob exceeds 1 MiB is never loaded whole; it is skimmed instead (below).

```sql
SELECT idx, step_type, status, CASE WHEN length(metadata) <= 1048576 THEN metadata END FROM steps WHERE idx > ? ORDER BY idx, rowid
SELECT idx, rowid, CASE WHEN typeof(size) = 'integer' AND size <= 1048576 AND length(data) <= 1048576 THEN data END, CASE WHEN typeof(data) = 'blob' THEN length(data) END FROM gen_metadata WHERE idx > ? ORDER BY idx, rowid
SELECT idx, CASE WHEN length(data) <= 1048576 THEN data END FROM executor_metadata WHERE idx > ? ORDER BY idx, rowid
SELECT CASE WHEN length(data) <= 1048576 THEN data END FROM trajectory_metadata_blob ORDER BY rowid LIMIT 1
```

`step_payload` (prompts, responses, file contents) and the other blob columns are never read. NULL integers count as
0; a NULL blob (absent or too large) is skipped without counting as malformed.

**Skimming a large generation row.** A `gen_metadata` row whose `data` came back NULL but whose blob length (the
query's last column) is from 1 to 67 108 864 bytes (64 MiB) is read in pieces through incremental blob I/O on its
`rowid` (`sqlite3_blob_open` read-only and `sqlite3_blob_read`; never `substr`, which loads the whole value), so
memory stays small however large the row is. The message is walked field by field from offset 0 as in the wire format
below: each field's key and varint (at most 20 bytes) are read at its offset, and its payload is passed over by its
length without being read, except `step_indices` (field 2: a varint, or a packed payload of at most 65 536 bytes,
read) and, inside each `chat_model` (field 1, walked the same way), `response_model` 19 and `model_display_name` 21
(read when 1 to 4096 bytes long; longer counts as missing). A later `chat_model` resets both names, as the last one
wins when the row is decoded whole. The row yields the same generation as a whole decode would: its step indices and
its two names. agy writes `step_indices` first and `chat_model` last, with the two names at its very end, so the walk
reads a few hundred small pieces; it stops, and the row counts as malformed and is skipped, after 4096 reads, at a
read past the blob or any malformed field (as a whole decode would). Rows over 64 MiB are skipped unread. The tables have no primary key: rows
with the same `idx` are processed in `rowid` order, the later one replacing the earlier.

#### Protobuf wire format

Blobs are protobuf messages, decoded by a small hand-written walker (no protobuf library). A message is a sequence of
fields; each starts with a varint key, field number `key >> 3`, wire type `key & 7`:

| Wire type | Payload |
| --- | --- |
| 0 | varint: at most 10 bytes, 7 bits each, least significant group first |
| 1 | 8 bytes (fixed64, double) |
| 2 | a varint length, then that many bytes (string, bytes, nested message, packed repeated scalars) |
| 5 | 4 bytes (fixed32, float) |

Field number 0, wire types 3, 4 (groups), 6 and 7, a varint longer than 10 bytes, and a field that runs past the end of
its buffer make the blob malformed. Unknown fields of every valid wire type are skipped, and so is a known field
whose wire type differs from the one its type uses (except packed repeated scalars). proto3 omits default values:
a missing number is 0, a missing string is empty, a missing message is absent. A non-repeated field that occurs more
than once takes its last occurrence; where one value of a repeated message field is needed, its first occurrence is
used. Repeated scalars (`step_indices`) are accepted packed (wire type 2) and unpacked (wire type 0). Varints are
unsigned 64-bit; `int32` and `int64` fields reinterpret them as signed 64-bit (negative `int32` values are 10-byte
varints). Strings are UTF-8 (invalid sequences become U+FFFD). A `Timestamp` is `{1: seconds (int64), 2: nanos
(int32)}`; it is valid when `seconds > 0` and then equals `seconds * 1000 + nanos div 1 000 000` ms (nanos outside
0 … 999 999 999 count as 0). A blob that is malformed, including any nested message these rules read, counts as one
malformed line and is ignored.

Fields used (all others are ignored):

| Message (column) | Fields (number) |
| --- | --- |
| `CortexStepMetadata` (`steps.metadata`) | `created_at` 1, `viewable_at` 6, `finished_generating_at` 7, `completed_at` 8, `model_usage` 9, `last_completed_chunk_at` 22, `started_at` 32 (all `Timestamp` except 9) |
| `ModelUsageStats` | `input_tokens` 2, `output_tokens` 3, `cache_read_tokens` 5, `message_id` 7 (string), `thinking_output_tokens` 9, `response_output_tokens` 10, `response_id` 11 (string), `service_tier` 13 (string) |
| `CortexStepGeneratorMetadata` (`gen_metadata.data`) | `chat_model` 1, `step_indices` 2 (repeated uint32) |
| `ChatModelMetadata` | `response_model` 19 (string), `model_display_name` 21 (string) |
| `ExecutorMetadata` (`executor_metadata.data`) | `termination_reason` 1 (enum), `last_step_idx` 3 (int32), `cascade_config` 10 → `planner_config` 1 → `model_name` 28 (string) and `completion_config_override` 56 → `thinking_level` 19 (int32) |
| `CortexTrajectoryMetadata` (`trajectory_metadata_blob.data`) | `workspaces` 1 (repeated) → `workspace_folder_absolute_uri` 1 (string); `created_at` 2; `parent_conversation_id` 5 (string); `workspace_uris` 7 (repeated string); `subagent_spec` 8; `nesting_depth` 17 (int32) |

Column enums: `step_type` 14 = `USER_INPUT`, 15 = `PLANNER_RESPONSE`; every other value is a tool or system step (for
example 8 `VIEW_FILE`, 21 `RUN_COMMAND`, 127 `INVOKE_SUBAGENT`). `status` 1 `PENDING`, 2 `RUNNING`, 3 `DONE`,
4 `INVALID`, 5 `CLEARED`, 6 `CANCELED`, 7 `ERROR`, 8 `GENERATING`, 9 `WAITING`, 11 `QUEUED`, 12 `INTERRUPTED`.
*Open* statuses are 1, 2, 8, 9 and 11; every other value is *terminal*. `ModelUsageStats.model` and
`CortexStepMetadata.generator_model` are enums whose current values are placeholders; they are not used.

#### Step rows

The trajectory metadata gives `createdMs` (= `created_at`), `project`, `isSubagent` and the parent link (6.7); while
it is missing, every read retries it.

Rows of `steps` are processed in `idx` order:
1. Skip a row whose `metadata` is NULL. Skip a row and count one malformed line when its `metadata` does not decode or
   a token field of its `model_usage` exceeds 10 000 000.
2. If `createdMs` is known, `created_at` is valid and `created_at < createdMs - 2000`, the row is copied history (a
   fork): ignore it completely.
3. Every valid timestamp of the row's metadata counts for `lastLineMs`. The row with the highest `idx` processed so far
   is the *latest row* (a re-read row replaces its earlier version).
4. When `step_type == 15`, the status is terminal, `model_usage` is present and one of its five token fields is > 0,
   the row is a response:
   - `key` = `model_usage.response_id` when non-empty, else `model_usage.message_id` when non-empty, else
     `"antigravity:" + conversation id + ":" + idx`. If the key was first seen in another database, no response.
   - `endMs` = `finished_generating_at`, else `last_completed_chunk_at`, else `completed_at`; `startMs` = `created_at`
     (null when invalid). When none of the three is valid, `endMs` = the latest valid timestamp of the row and
     `startMs = null`; a row without any valid timestamp gives no response.
   - Status 6, 7 or 12 (cancelled, error, interrupted) → `startMs = null` (totals only).
   - `final = true`, `model` as in Metadata, tokens below. A later version of the row is an update (4.4).

A `PLANNER_RESPONSE` row with an open status is in flight and produces no response yet, even when it already carries
usage.

#### Phase

After every read (the startup read included) the phase is a function of the rows read so far:
1. No latest row → `idle`.
2. An `executor_metadata` row with `termination_reason != 0` and `last_step_idx >=` the latest row's `idx` (the run that
   contains it has ended) → `idle`.
3. Otherwise by the latest row:

| Latest row | Phase |
| --- | --- |
| `PLANNER_RESPONSE`, open status | `generating`, `inFlightStartMs = created_at` |
| `PLANNER_RESPONSE`, terminal status | `idle` (a response with tool calls is followed by its tool rows at once) |
| `USER_INPUT`, status 6, 7 or 12 | `idle` |
| `USER_INPUT`, any other status | `generating`, `inFlightStartMs = created_at` (the model call follows at once) |
| other step, open status | `tools` |
| other step, `DONE` | `generating`, `inFlightStartMs = completed_at`, else `created_at` (the next model call) |
| other step, any other terminal status | `idle` |

An invalid timestamp makes `inFlightStartMs` null. The staleness rule (6.7) applies.

#### Timing model

- A `PLANNER_RESPONSE` step is created when the planner starts the model call and is filled while the stream arrives;
  `finished_generating_at` marks the end of generation. The duration therefore includes time to first token and the
  planner's retries of the same call (`retry_infos`), as with Gemini CLI.
- The matching `gen_metadata` row's `time_to_first_token + streaming_duration` should be close to `endMs - startMs`; it
  is not used (and agy ≤ 1.1.17's `chat_start_metadata.created_at` neither).

#### Tokens

`model_usage` of the planner row (`ModelUsageStats`); missing fields are 0.

| Field | Value |
| --- | --- |
| `input` | `input_tokens + cache_read_tokens` |
| `cachedInput` | `cache_read_tokens` |
| `cacheWriteInput` | 0 |
| `output` | `output_tokens`; when it is 0, `thinking_output_tokens + response_output_tokens` |
| `reasoning` | `thinking_output_tokens` |

Unlike Gemini CLI's `usageMetadata`, `input_tokens` excludes cached input, and `output_tokens` already includes
thinking (`output_tokens == thinking_output_tokens + response_output_tokens` on every audited real row).
`cache_write_tokens` (4) is deprecated and 0.

#### Metadata

- `model` of a response: `chat_model.response_model` of the `gen_metadata` row with the lowest `idx` whose
  `step_indices` contains the row's `idx`, else that row's `chat_model.model_display_name`; else the `model_name` of
  the `executor_metadata` row with the smallest `last_step_idx >=` the row's `idx` (ties: lowest `idx`); else null.
  Empty strings count as missing. The model is resolved from the rows read so far; when a later read changes it, the
  response is updated (4.4). Serving variants (`-exp-b`) and routing labels (`gemini-pro-default`) are shown as they
  are.
- Agent `model` = the model of the response with the highest `idx` that has one.
- `project` = basename of the first `workspace_uris` entry, else of the first `workspaces` entry's
  `workspace_folder_absolute_uri`, else null. A URI (a scheme of two or more characters, such as `file:` or
  `vscode-remote:`) loses its scheme and authority (`//host`) and is percent-decoded as UTF-8 (invalid escapes stay as
  they are) before splitting on `/` and `\`; `file:///c%3A/Users/dev/projects/orbit` gives `orbit`.
- `isSubagent` = `parent_conversation_id` non-empty, or `nesting_depth > 0`, or `subagent_spec` present.
- `lastLineMs` = the latest valid timestamp among the processed rows' metadata and `createdMs`.
- Effort and speed: from the same rows (EXECUTION-MODES), resolved from the rows read so far, so a later read can
  update a response (4.4) like its model. Outside the stores only one key of `<folder of the store>/config/config.json`
  is read, `userSettings.vertexServiceTier`, as a configured value.

#### Deduplication and copied history

- The shared dedupe set (3.4) applies to response keys: the first database that emits a key owns it. This removes the
  same conversation found in two stores (some machines hold byte copies in `antigravity` and `antigravity-ide`) and
  history copied by `/fork`.
- The copied-history rule (step 2) also drops forked rows that have no response id.
- `/rewind` and cleared steps never remove counted responses.

#### Known approximations

- Antigravity timing semantics are not yet verified against real data: the meaning of `created_at` and
  `finished_generating_at` for planner rows is inferred from field names, Windsurf-era semantics and one sanitized
  timing sample (1.65 s and 2.36 s for two short answers).
- Whether a planner row with status `GENERATING` is written before its stream ends is unknown; if it is not, the
  in-flight phase comes only from the user-input and finished-tool rules.
- Error, cancelled and interrupted planner responses count in totals only.
- Model calls that are not planner steps (context checkpoints, titles, summaries, side questions) exist only in
  `gen_metadata`, which is not scanned for responses, and usage of failed retry attempts (`retry_infos[].usage`) is
  not counted: totals are lower than Antigravity's own `/usage`.
- Usage written to a row after it reached a terminal status is seen only by the next complete read (startup, history).
- Legacy encrypted conversations, transcript-only conversations, the Gemini macOS app's Antigravity integration and
  the Python SDK runtime contribute nothing.
- Derived from public reverse-engineering projects and the protobuf descriptors of agy 1.0.10 – 1.4.4 (evidence in
  `spec/research/antigravity.md`); not yet verified against real conversation databases.
- Whether the executor row is written only when a run ends is unknown; if it is, a response's effort from the model
  name appears when its run ends. On a fork, whether copied executor rows keep their ranges is unverified.

### 4.9 WorkBuddy

Tencent WorkBuddy is an Electron desktop agent in two editions built from one code base. They differ only in branding,
service and data folder, so they are two sources with one parser. Each conversation runs in an embedded CodeBuddy Code
CLI, which appends one plain-text JSONL transcript per session. Before CLI 2.184.0 no line records when a request
started, so the start is inferred from the line before it, as for Gemini CLI; from 2.184.0 the call's measured duration
gives it. The standalone CLI writes the same format (4.20). Evidence: `spec/research/workbuddy.md`,
`spec/research/codebuddy.md`.

| Source | App (macOS bundle id) | Windows executable | Data folder | Service |
| --- | --- | --- | --- | --- |
| `workbuddy` | `WorkBuddy.app` (`com.tencent.workbuddy.mac`) | `WorkBuddy.exe` | `~/.workbuddy` | workbuddy.cn |
| `workbuddyAi` | `WorkBuddy AI.app` (`com.workbuddy.workbuddy-ai`) | `WorkBuddyAI.exe` | `~/.workbuddy-ai` | workbuddy.ai |

#### Format eras

One format, two inspected versions: app 5.8.3 (China edition) and 5.8.4 (international edition), both embedding
CodeBuddy Code 2.161.0 with byte-identical transcript code, and the standalone CodeBuddy Code 2.184.0 (4.20), whose
transcript code is its own WorkBuddy build's and adds the *measured attempts* of every call (`rawUsage.model_calls`,
*Timing model*) and a few fact lines. Other versions have not been inspected, so the parser is tolerant: unknown line
types and fields are ignored, and a timestamp may be a number or an ISO string.

#### Roots and discovery

- Root (section 2): `<data folder>/projects`. A user location (2.1), per source, names the data folder or its
  `projects` folder and reads that `projects` folder. The app's own `WORKBUDDY_CONFIG_DIR` / `CODEBUDDY_CONFIG_DIR` are **not**
  honoured: both editions read the same names, `CODEBUDDY_CONFIG_DIR` also moves the standalone CodeBuddy Code CLI, and
  the app sets them only on itself and its children (a launched app sees no shell variables).
- The standalone CodeBuddy Code CLI (`~/.codebuddy`, same format) is its own source, `codebuddyCode` (4.20). The Windows fallback
  folders of older releases (`C:\ProgramData\WorkBuddy\users\<hash>\.workbuddy` and others) are not read: 5.8 merges them
  into the data folder at launch.
- Layout: `<root>/<slug>/<session>.jsonl` is a main session (`<slug>` is the working directory with `/`, `\` and `:`
  replaced by `-`; `<session>` is a UUID); `<root>/<slug>/<session>/subagents/agent-<id>.jsonl` is a sub-agent, filed
  under its main session (the code files a sub-agent under its parent's runtime session id, which for a main session is
  the file name).
- Discovery: regular files (never symlinks) whose name ends in `.jsonl` and does not start with `.`, whose path
  relative to the root is exactly `<slug>/<file>` or `<slug>/<dir>/subagents/<file>`, where neither `<slug>` nor
  `<dir>` starts with `.` and `<slug>` is not `cloud`. Nothing else is a transcript: `<session>.meta.json` and legacy
  `agent-<id>.meta.json`, `<session>/tool-results/`, `<session>/subagents/workflows/**/journal.jsonl`, and everything
  outside `projects` (`traces/`, `logs/`, `sessions/`, `usage-data/`, `app/`, `models.json`) is never opened. Two
  files of the data folder are read for one value each, never for usage (*Metadata*): `workbuddy.db` and
  `settings.json`.
- `cloud/` holds mirrors of conversations that ran on Tencent's servers, rebuilt from the service: every record of a
  request shares one timestamp, usage is per request and the files are rewritten when they are reconciled. They are not
  read; cloud conversations are out of scope like Claude Desktop chats (section 2), and DESIGN 5 says so.
- Writes are appends of one line at a time (a failed append is truncated back); forks write a new file. The CLI's own
  30-day cleanup is turned off by the app; its data-retention setting deletes whole files.

#### Line format and classification

Every line is one JSON object: `id`, `parentId`, `timestamp` (Unix ms, a number), `type`, `role`, then the item's own
fields, `providerData`, the session's working directory `cwd` (on every line except `summary`, `topic` and
`session-meta`) and `sessionId`. `timestamp` is valid when it is a finite number > 0, truncated (3.6: `0.5` gives 0,
`1e19` gives 2^63 − 1), or a timestamp string (3.1); lines without a valid timestamp are ignored entirely. Only `id`,
`type`, `role`, `status`, `timestamp`, `cwd`, `callId` and the `providerData` fields named below are read; content,
arguments and tool output never are (WorkBuddy records no tool actions, 6.10).

Values of the wrong type count as absent: `id` and `providerData.messageId` only as non-empty strings, `callId` only
as a string (a `callId` that is an object or an array opens and closes no call), `providerData` only as an object, flags
only as `true`. A repeated member takes its last value, as with `json.loads`. *Blank* means empty or whitespace only,
with Python's `str.isspace()` as whitespace (U+0009–U+000D, U+001C–U+0020, U+0085, U+00A0, U+1680, U+2000–U+200A,
U+2028, U+2029, U+202F, U+205F, U+3000); *trimmed* removes that whitespace at both ends.

| Line | Meaning |
| --- | --- |
| `message`, `role == "user"` | input; written just before the request it starts. With `providerData.skipRun == true` it starts no request (a note the CLI adds). |
| `function_call_result` | the result of one tool call (`callId`); the results of a step are written together when every tool of the step finished |
| `reasoning`, `function_call`, `message` with `role == "assistant"` | output items of one model call, written one by one after the stream ended. An assistant `message` with `providerData.skipRun == true` is a notice written by the CLI (hook output, interruption, error, content-filter notice), never model output. |
| `model-usage` | usage of a model call whose last output item lacked raw usage, or that had no output item to carry it (reasoning only, empty); written when the run ends, with the earlier time the stream ended |
| anything else (`session-meta`, `credit-usage`, `summary`, `ai-title`, `custom-title`, `topic`, `file-history-snapshot`, `goal-progress`, `goal-result`, `goal-state`, `resend-fork-notice`, `turn-metrics`, `acp-terminal-state`, `request-recovery`, `context-usage`, `checkpoint-restore`, `role == "system"`, unknown types) | only `lastLineMs` and `cwd` |

#### Timing model

- Before CLI 2.184.0 the transcript has no request start, time to first token or duration (they exist only in the
  CLI's memory and telemetry; `turn-metrics`, written only by interactive sessions and never by the runtime WorkBuddy
  uses, measures turns, not calls). From 2.184.0 the line that carries a call's usage also carries the call's measured
  attempts (below).
- A user line is appended after the `UserPromptSubmit` hooks, while the request is being assembled; compaction that the
  new message needs runs before it and writes its own lines first. A model call's output items are created after the
  stream's final event and appended a few milliseconds apart; the last one carries the usage. Tool results are stamped
  when the CLI picks them up, which can be a few milliseconds after the next request was sent.
- Therefore, without measured attempts, `startMs` = the latest input line before the call (the user line, or the tool
  result that completed the step) and `endMs` = the line that carries the call's usage (the latest when several do).
  The interval includes time to first token and the assembly of the request; there is no record while a request is in
  flight, so the phase comes from the input lines.
- *Measured attempts* (CLI 2.184.0 and later): `providerData.rawUsage.model_calls` is an array with one object per
  attempt of the call, the attempt that produced the response last (`attempt_no`; `duration_ms`, from the attempt's
  start to the end of its stream; `time_to_first_token_ms`, to its first chunk with content, reasoning or a tool call;
  `result`, `finish_reason`, `model`, `output_tokens`). A line has a *measured start* when `rawUsage` is an object whose
  `model_calls` is a non-empty array whose last element is an object with a finite `duration_ms` (3.6) whose truncated
  value `d` is > 0: the measured start is `ts − d` (saturating). It also has a *first token*, `ts − d + t`, when that
  element's `time_to_first_token_ms` is a finite number whose truncated value `t` is > 0 and ≤ `d`. Only the last
  element is read: earlier attempts failed, wrote no usage and are not part of the call's interval. The interval
  `[ts − d, endMs]` excludes the request's assembly and includes the time to first token.

State: `pendingStartMs`, `openCalls` (tool call id → response key), `phase`.

| Line | Action |
| --- | --- |
| any line | `lastLineMs`; a string `cwd` that is not blank sets `project` and `cwdPath` (the latest wins) |
| user `message`, not `skipRun` | `pendingStartMs = ts`, `openCalls` cleared, phase `generating` (`inFlightStartMs = ts`) |
| user `message` with `skipRun` | nothing else |
| `function_call_result` | remove its `callId` from `openCalls`. Not `skipRun`: `pendingStartMs = ts`, and when `openCalls` is empty phase `generating` (`inFlightStartMs = ts`). With `skipRun` (a rejected or cancelled tool; no request follows): when `openCalls` is empty, phase `idle`, `pendingStartMs = null`. A tool that failed (`status == "incomplete"` without `skipRun`) continues the turn. |
| assistant notice (`skipRun`) | `status == "incomplete"` or `providerData.error` is an object (interrupted or failed request) → phase `idle`, `pendingStartMs = null`, `openCalls` cleared; otherwise nothing (hook output while tools run) |
| output item with `providerData.isPartialAborted == true` | nothing else (a draft saved on interruption, without usage; the notice follows) |
| other output items, `model-usage` | below |

Output items and `model-usage`:
1. `key = providerData.messageId` (a non-empty string; one per model call, on every item of the call — the call's tool
   results repeat it, but they are not output items), else `"workbuddy:" + id` (a non-empty string). A line with
   neither has no key and is ignored entirely, like a line whose key was first seen in another file: no response, no
   phase change, `openCalls` and `pendingStartMs` unchanged (only the any-line row applies).
2. Usage: when `providerData.usage` or `providerData.rawUsage` is an object and the normalized `input` or `output` is
   > 0 — a new key emits a response with `startMs` = the line's measured start, else `pendingStartMs`; `firstMs` = the
   line's first token (null without one); `endMs = ts`, `final = true`, `model` and `provider` below, then
   `pendingStartMs = null`; a known key (same file) is an update (4.4): `endMs = max`, every token field
   `= max(previous, new)`, `model = new ?? previous`, `provider = new ?? previous` (so a `custom` model keeps its
   provider when a later line of the call lacks the prefix), and when no earlier line of the call had a measured start
   and this one has, `startMs` and `firstMs` become this line's (the first measured start of a call is kept).
3. Phase:
   - `model-usage`: the run has ended → phase `idle`, `pendingStartMs = null`, `openCalls` cleared.
   - First, drop the `openCalls` entries of other keys (calls left without a result).
   - `reasoning`: nothing.
   - `function_call`: `openCalls[callId] = key`; phase `tools`.
   - assistant `message`: when `openCalls` is empty — `providerData.agent == "compact"` (a compaction call) → phase
     `generating`, `pendingStartMs = ts`, `inFlightStartMs = ts` (the request it made room for follows); otherwise
     phase `idle`. When calls of the same key are open (text written after them), nothing.

A tool waiting for the user's permission keeps the phase `tools`. There is no end-of-turn line: the turn ends with the
final assistant message.

#### Tokens

`providerData.usage` is agents-core's `Usage` (`inputTokens`, `outputTokens`, `inputTokensDetails[]`,
`outputTokensDetails[]`); `providerData.rawUsage` is the service's OpenAI-style usage of the same call and is sometimes
missing. Values follow 3.2: missing or non-numeric values are 0, numbers are truncated and clamped to 0 … 10^12.

- *The first value > 0 of* a list of candidates: the first candidate, in the order listed, that is a finite number
  > 0 (3.6), truncated. Later candidates are not consulted, even when the chosen value truncates to 0 (`0.5`); 0 when
  no candidate qualifies (a `1e999` or a non-number is skipped like a missing one). A candidate inside an object that is
  missing or not an object is missing.
- `inputTokensDetails` and `outputTokensDetails` are arrays of objects; a single object counts as an array of that one
  object. Entries that are not objects, and any other value, count 0.
- Σ and `cachedInput + cacheWriteInput` saturate at 10^12 (3.2).

| Field | Value |
| --- | --- |
| `cachedInput` | max of Σ `usage.inputTokensDetails[].cached_tokens` and the first value > 0 of `rawUsage.cache_read_input_tokens`, `rawUsage.prompt_tokens_details.cached_tokens`, `rawUsage.prompt_cache_hit_tokens` (in this order) |
| `cacheWriteInput` | the first value > 0 of `rawUsage.cache_creation_input_tokens`, `rawUsage.prompt_cache_write_tokens` (in this order; else 0) |
| `input` | max of `usage.inputTokens`, `rawUsage.prompt_tokens` and `cachedInput + cacheWriteInput` |
| `output` | max of `usage.outputTokens` and `rawUsage.completion_tokens` |
| `reasoning` | max of Σ `usage.outputTokensDetails[].reasoning_tokens` and `rawUsage.completion_tokens_details.reasoning_tokens` |

Input follows the OpenAI convention: `inputTokens` (= `prompt_tokens`) already includes cache reads and writes (the
CLI's own cost code subtracts both from it). DeepSeek's `prompt_cache_miss_tokens` are uncached input, never cache
writes, although the CLI counts them as writes. The `max` keeps a value that one of the two objects lacks (DeepSeek's
hits are often only in `rawUsage`). `totalTokens`, `requests`, `credit`, `model_calls` (timing only) and the line's
top-level `message.usage` (derived by the CLI, with DeepSeek misses as writes) are not used.

#### Models and cost

- `model` = `providerData.model` (the model the stream reported; the CLI falls back to the requested id), else
  `providerData.requestModelId`: the first of the two that is a string and not blank, trimmed; neither → null. A
  `model` that is only whitespace therefore falls back to `requestModelId`. `requestModelName` (a display name) is not
  used.
- A `custom:` or `custom-local:` prefix (a model of the user's own provider, from `models.json`; the prefix is never
  sent to the provider), matched without regard to ASCII case (`Custom:`, `CUSTOM-LOCAL:`), is removed and the
  response's `provider` is `custom` (9.2 then prices the remaining id). The rest is trimmed; when it is empty
  (`custom:`), `model` is null — `requestModelId` is not consulted — and `provider` is still `custom`.
- Built-in ids are mostly the provider's own (`glm-5.3`, `kimi-k3`, `deepseek-v4-pro`, `gpt-5.5`, `hy3`) and resolve
  with 9.2. Hosting suffixes of DeepSeek ids (`-sg`, `-volc`, `-lkeap`, `-taiji`: the same model served from another
  region or cloud) are `modifierSuffixes` of `deepseek-` in the price table and price as DeepSeek's own model, the
  way Bedrock regions do. Suffixes whose meaning is unknown (`-pay`, `-x`, `-1`, `-2`) stay unpriced.
- Routing slots — `auto`, `auto-chat`, `default`, `default-model…`, `fast-model`, `balanced-model`, `primary-model`,
  `deep-model`, and the legacy `default-1.1` / `default-1.2` (labelled Claude 3.7 / 4.0 Sonnet in the China catalog) —
  are chosen by Tencent's service; they are `unknown` entries of the price table. When the stream names the model it
  chose, `providerData.model` carries that name and the call is priced normally.
- WorkBuddy bills its users in credits (`credit-usage` lines); they are not used. Cost is API-equivalent (9).

#### Metadata

- `project` = basename of the latest `cwd` (split on `/` and `\`); `cwdPath` = that `cwd`. A chat without a chosen
  folder runs in the app's default workspace folder, whose name then shows as the project.
- `model` = the model of the latest response created or updated in this file.
- `isSubagent` = the file's path relative to the root is `<slug>/<dir>/subagents/<file>` (the folder structure only;
  a `subagents` folder above the root does not count). Parent: 6.7.
- `lastLineMs` = the latest valid timestamp of any line, including lines ignored by deduplication.
- Effort (EXECUTION-MODES, *Current values*): no line records one, so a response has no effort fact. The agent's
  current effort is `<data folder>/workbuddy.db`, `SELECT thought_level FROM sessions WHERE id = ?` with the transcript's
  file name without `.jsonl`: a regular file (a symlink is not followed), opened read-only with the rules of 4.5, in a
  short read, closed right after it, and only when the file changed since the last read (checked at rediscovery,
  section 5); a file, table, column or row that is missing, or a NULL, gives nothing. Both editions, the same schema from migration `0008_add_session_thought_level` on.
  Only these two columns are ever selected: the database also holds titles and usage. Sub-agents have no row. The
  configured value is `reasoningEffort` of `<data folder>/settings.json`.

#### Deduplication and copied history

- `key` = `messageId`, in the shared dedupe set (3.4): the first file that emits a key owns it.
- A fork (`/fork`, editing and resending a message) writes a new file whose copied lines have new `id`s but keep
  `timestamp`, `providerData` (with `messageId` and usage) and `cwd`. The source file is older, is read first and owns
  every copied call; if it no longer exists, the copies count with their original timestamps. A fork's `session-meta`
  follows the copy and carries no creation time, so there is no timestamp rule as in 4.7: deduplication alone removes
  copies. Copied input lines change the fork's phase like any line until its first new line.
- A call whose usage appears twice in the same file (its last output item, then the end-of-run `model-usage` that adds
  the raw usage) merges as an update. A retried call gets a new `messageId`; usage of failed attempts is not written.
- Resuming a session appends to the same file.

#### Known approximations (to verify with real data)

- Derived from the code of WorkBuddy 5.8.3 / 5.8.4 (CLI 2.161.0, evidence in `spec/research/workbuddy.md`) and of
  CodeBuddy Code 2.184.0 (`spec/research/codebuddy.md`); no real session file has been read. Verify with
  `python3 spec/tools/reference.py --dump-today --workbuddy <data folder>` (or `--workbuddy-ai`, `--codebuddy-code`).
- Without measured attempts the start is inferred: work done between the user line and the request (memory context,
  other interceptors) counts as generation time, and a tool result picked up late moves the start a few milliseconds
  past the real request start. Calls after a pre-message compaction start at the user line written after it.
- With measured attempts the interval starts `d` before the usage line, which is written a few milliseconds after the
  stream ended, so the start is a few milliseconds late. That `duration_ms` and `time_to_first_token_ms` mean what the
  code says has not been checked against a stopwatch.
- Whether the service reports the chosen model for routing slots (otherwise those calls stay unpriced), and what the
  catalog suffixes mean.
- Whether `prompt_tokens` includes cache writes for Anthropic models behind Tencent's OpenAI-style service (`input` is at
  least `cachedInput + cacheWriteInput` either way).
- Whether a sub-agent's folder always has its main session's file name, also for nested sub-agents (otherwise they are
  still found, but show without a parent).
- A compaction call is measured only when its prompt line precedes it; after a compaction the user started by hand, the
  phase stays `generating` until the staleness rule (6.7). A turn that ends with a content-filter notice or a silent
  abort (no final message, no error notice) does the same.
- Calls without transcript lines are not counted: prompt enhancement, titles and replays run in a runtime without
  session persistence. Cloud conversations are not counted.
- That `sessions.id` is the transcript's name is inferred from `--session-id`; if it is wrong, the session-current
  effort never matches. `thought_level` is what the user selected: the CLI still clamps it to the model's levels, and
  `alwaysThinkingEnabled: false` turns thinking off without changing either value.

### 4.10 ZCode

Read the native SQLite store with short, read-only transactions using the same WAL/immutable safeguards as OpenCode.
The `session` table supplies identity, directory and parent links. Every session is one agent whose id is
`<database path>#<session id>`. `model_usage` is the sole token source; `message`, `part`, `turn_usage` and the app's
task index must not be added to its totals. A source with unsupported tables or columns is not parsed as another harness.

A terminal `model_usage` row with `completed_at` emits `key = "zcode:" + id`, `startMs = started_at`,
`endMs = completed_at`, `model = model_id`, `provider = provider_id`, `final = true`. Rows still running do not emit
responses. Input is `input_tokens` (already includes cache); cache read/write and reasoning are separate details,
not extra input/output. All numeric normalization follows 3.2. Startup includes calls that started before midnight
but completed today. The latest native user/assistant message and pending tool parts supply in-flight phase when
usage is not written until completion. Reading never creates or migrates the upstream database.

Effort and speed (EXECUTION-MODES) come from `model_usage.variant` (a misnamed column: the reasoning level, CLI 0.15+),
`provider_id`, `model_id` and `query_source`, and from `metadata.highspeed` of the user message
`parent_user_message_id` names. `variant` and `parent_user_message_id` may be absent, which gives no fact.

### 4.11 Kimi Code CLI

Discover only `sessions/<workDirKey>/<sessionId>/agents/<agentId>/wire.jsonl`, without following symlinks. `main`
is the main agent; other agent folders are children. Each file is its own agent. Metadata comes from native
`state.json` and `config.update.environmentDisclosure.cwd`; no credential file or conversation body is retained.
This adapter targets the TypeScript v2 wire journal; the old Python `kimi-cli` layout is not assumed compatible.

Wire records are flat objects with millisecond `time`. The adapter accepts `context.append_message`,
`agent.message.appended`, `human.agent.message.appended`, and `context.append_loop_event` / `step.end`.
Assistant usage may be on the message, its nested history entry's `meta.usage`, or the step-end event.
Identity is the provider/message id (or step uuid); `key = "kimi:" + identity`. A mirror of the same response
updates that key instead of counting another request. The shared deduper also excludes copied fork history.
`usage.record`, context token counters and parent `subagent.completed.usage` are not additional responses.

`input = inputOther + inputCacheRead + inputCacheCreation`, `cachedInput = inputCacheRead`,
`cacheWriteInput = inputCacheCreation`, `output = output`; absent details use the existing 3.2 rules.
`llm.request.time` is the pending start. Where it is absent, first-token latency plus stream duration can reconstruct
the interval; it includes time to first token. Streaming partial messages do not count as completed responses.
Turn, tool and request events drive the existing phase state machine; all speed calculations remain sections 3 and 6.
Effort comes from `llm.request.thinkingEffort` and from `profile.bind` and `config.update` (EXECUTION-MODES); the model
variant from the exact model ids. `~/.kimi-code/config.toml` is not read.

### 4.12 Grok Build

Discover only `sessions/<encoded-cwd>/<sessionId>/updates.jsonl`. Native `summary.json` supplies the working directory,
current model, session kind, parent relationship and `reasoning_effort`, the session's current effort
(EXECUTION-MODES, *Current values*: it attributes no response). `chat_history.jsonl`, whose assistant lines echo the
effort a Responses API call used, is never read: it holds the conversation, has no timestamps to match batches with,
and is a cache that Grok rebuilds without that field. The persisted JSONL envelope is
`{timestamp: <Unix seconds>, method, params: {sessionId, update, _meta}}`; prefer
`params._meta.agentTimestampMs` over the second-resolution envelope time.
Phase (5): `user_message_chunk`, `agent_message_chunk`, `agent_thought_chunk` and `response_started` are generating,
in flight from the first of them; `tool_call` and `tool_call_update` are tools, except with `status` `completed` or
`failed`: the model works again, so the phase is generating with a new in-flight start at that event (issue #52;
the next thought chunk is often written minutes later); `turn_completed`, `turn_cancelled` and `turn_failed` are idle.
When the native summary is not readable yet, activity can be tracked but numeric batches wait for metadata so a
late child relationship cannot cause double-counting. The live parser keeps at most 256 pending numeric batches;
the history reader can replay the full journal once metadata becomes available.

The canonical token record is the persisted `turn_completed` update's `usage`. Prefer its `modelUsage` buckets;
when there are none, use the flat usage (or its compatible `totals` object) with the current model. Do not also add
the companion cumulative `usage.json`, `signals.json`, turn-level totals or context-window counters. Buffered
`response_started` / `response_completed` messages are not assumed to be persisted.

For each model bucket:

- `key = "grok:" + prompt_id + ":" + model`, with native event id as the fallback identity.
- `input = inputTokens`, already including `cachedReadTokens` and `cacheCreationTokens`;
  `output = outputTokens`, which includes `reasoningTokens` (the xAI Responses API of the default models), except when
  `reasoningTokens > outputTokens`: then the provider counted reasoning apart (xAI Chat Completions, the default API of
  a custom model) and `output = outputTokens + reasoningTokens`; `reasoning = min(reasoningTokens, output)` (issue
  #51). A batch with reasoning counted apart but no larger than its output cannot be told apart and reads as included.
  Provider remains null because the native record does not name one. The model is the name Grok Build's backend
  served, often the API id with `-build` (`grok-4.7-build`, issue #60); `-build` is a `modifierSuffixes` entry of
  `grok-` in the price table, so it prices as the API model (`grok-4.7`). Grok Build bills its users in credits;
  the cost stays API-equivalent (9).
- `endMs` is the completion event time. A positive `apiDurationMs` within the existing 15-minute interval limit gives
  `startMs = endMs - apiDurationMs`; otherwise `startMs = null`, as for any other response without a valid interval.
- `requestCount` is native `modelCalls`, clamped to 1–100000. Other sources default to 1. Totals, model breakdowns,
  history, unpriced-request counts and reporting use this multiplicity; no per-call token values are fabricated.
- A later version of the same key is an upsert, including changes to its request count.

Grok folds child usage into its parent ledger. A session explicitly marked `subagent` or `subagent_fork` with a
parent id therefore contributes activity/parent links, while the parent's native batch is the single accounting
source. Ordinary forks remain independent, with copied prompt/model keys deduplicated. This avoids counting the
same child twice or retracting usage already sent by the append-only report ledger. Background usage missing from
an upstream incomplete parent batch cannot be reconstructed from that batch.

Batch normalization changes neither the existing speed formula, rolling window, interval validation, estimator,
missing-number rules nor pricing formula. The upstream file does not preserve each call's separate timeline: a
batch's API duration is represented as one interval ending at its completion. Intra-batch concurrency cannot be
reconstructed; independent sessions still add through the normal engine. API-equivalent cost is calculated by the
existing price book on the native model batch, so tier selection and rounding can differ from individual-call bills.
A child session folds its tokens into its parent's batch, so a parent's effort does not describe every call of a batch;
the ledger's rule (EXECUTION-MODES) can report the parent's value for them. Evidence and executable checks:
`spec/research/harnesses.md`, `spec/tools/harness_reference.py`, and `spec/fixtures/harness-expected.json`.

### 4.13 Pi (Pi Coding Agent)

Pi (`earendil-works/pi`, MIT; npm `@earendil-works/pi-coding-agent`, before 2026 `@mariozechner/pi-coding-agent`) is
the upstream of omp and writes the same JSONL family (session version 3). Every rule of 4.7 applies — record
classification, timing model, state and phase table, assistant steps 1–5, tokens, metadata, deduplication and copied
history, known approximations — with the differences below. Evidence: `spec/research/pi.md`; fixtures:
`spec/tools/pi_fixtures.py` (`spec/fixtures/pi`). The sessions of PI-Desktop belong to this source too, with a format
and rules of their own (*PI-Desktop*, at the end).

- **Roots** (section 2): the default root `<agent dir>/sessions` holds one folder per working directory
  (`--<cwd>--`, the path without its leading separator and with `/`, `\` and `:` replaced by `-`) and in it one file
  per session, `<YYYY-MM-DDTHH-MM-SS-mmmZ>_<uuid>.jsonl`. A custom session folder (`sessionDir` in
  `<agent dir>/settings.json` when it is a non-empty string, a leading `~` meaning the home folder;
  `$PI_CODING_AGENT_SESSION_DIR`; `--session-dir`) holds the session files directly, without working-directory
  folders. The settings file is read (never written) at startup and on rediscovery; a root that does not exist is
  skipped and a path listed twice is scanned once.
- **Discovery**: regular files (never symlinks) whose name ends in `.jsonl`, at least one component below the root,
  within the depth limit of section 2; every file or folder whose name starts with `.` is skipped.
- **Sub-agents**: Pi has none of its own; packages that add them write a session's children into a folder named after
  the session file (`<stem>/<name>.jsonl` next to `<stem>.jsonl`). A file is a sub-agent when its folder's path plus
  `.jsonl` is a regular file; that file is its parent when it is tracked.
- **Records**: there is no `title` slot, no `model_usage` and no `session_exit`; tool results never end a run (no
  `yield`), and `stopDetails` is never written. Any other `type` only updates `lastLineMs`, except the side usage
  below.
- **Keys**: `"pi:" + id + ":" + stamp` (the stamp of 4.7 step 2) for assistant messages, `"pi:" + id + ":" + <entry
  timestamp ms>` for side usage, deduplicated like omp's.
- **Timing**: `endMs = startMs + durationMs` (truncated) when `startMs` is known and `message.durationMs` is a finite
  number ≥ 0 (pi-ai 0.99+), else the entry `timestamp`; there is no `completedAt`.
- **Stop reasons**: `pending` and `deferred` are treated like `error` and `aborted` (no `startMs`, phase `idle`): the
  result of a deferred request is fetched later, without its timing.
- **Tokens**: as omp, with `reasoning = usage.reasoning` and `cacheWrite1hInput = usage.cacheWrite1h` (a subset of
  `cacheWrite`, 9.3; absent → 0).
- **Side usage** (Pi's own totals add all of them): a `usage` entry (`kind` such as `cache_warm`, with its own
  `provider`, `model` and `usage`, the guard of 4.7 step 1 on those three without `api`); the `usage` of a `toolResult`
  message (a tool's own model calls; model null); the `usage` of a `compaction` or `branch_summary` entry (the summary
  call; model null). Each emits a response with `startMs = null`, `endMs = ts`, `final = true` when one of the four
  token fields is > 0, and never sets the agent's `model`.
- **Effort** (EXECUTION-MODES): see the Pi native rule there.

Approximations beyond omp's: side usage has no timing and, apart from `usage` entries, no model (it is unpriced);
`responseModel` (the concrete model the provider reports) is not used, like omp's.

#### PI-Desktop

PI-Desktop (`vastsa/PI-Desktop`, LGPL-3.0; Electron and Rust) is a desktop app around Pi's agent loop that keeps its
sessions itself: one JSONL transcript per session, in a line format of its own. They belong to this source (same key,
colour, switch and location list), read by the rules below instead of those of 4.7. No response is in both places: a
session of Pi's own folder that PI-Desktop opens (a *native Pi* session) stays there in Pi's format, and the sessions it
imports carry no usage. Evidence: `spec/research/pi.md` (*PI-Desktop*: its source at v0.26.0-beta.2 and v0.24.0) and the
synthetic session of issue #138, a fixture with the reporter's totals; rules: `spec/tools/pi_desktop_reference.py`;
fixtures: `spec/tools/pi_desktop_fixtures.py` (`spec/fixtures/pi-desktop`, `spec/fixtures/pi-desktop-expected.json`).

##### Locations and files

- The data folder `<data>` is `$PI_DESKTOP_DATA_DIR` without surrounding white space when that is an absolute path (a
  relative one depends on PI-Desktop's own working folder and counts as unset), else the folder the relocation pointer
  names, else `~/.pi-desktop`, on every OS. `pi-host`, its headless runtime for servers, uses the same folder.
- The relocation pointer, written when the user moves the data, is `<app data>/PI-Desktop/storage-location.json`, with
  Electron's `<app data>` as for Orca (4.8). It counts when it is a regular file (never a symlink) of at most 1 MiB
  that holds a JSON object whose `roots.data` is an absolute path. The old folder stays behind as a backup, so only the
  folder in force is read, never both.
- The root is `<data>/sessions`, after Pi's own roots. The variable and the pointer are read whenever roots are
  resolved, at startup and on rediscovery, like Pi's settings file. A user location that holds a regular file
  `pi.sqlite` is a data folder and names its `sessions` folder; any other folder is itself the root. Development
  builds (`~/.pi-desktop-dev`) are not read.
- Files are `<session id>.jsonl`, directly in the root, found by the discovery rule above. Their neighbours
  `<id>.jsonl.layout`, `<id>.inflight.json` and `*.tmp` do not match it. A name that ends in `.revisions.jsonl` (the
  discarded answers of old versions) is skipped under every root of this source.
- Each file's own first line decides its format, whatever its root: a JSON object with `type` `session` and a string
  `sessionId` (Pi's header has an `id` instead), or with `type` `storage`, makes it a PI-Desktop transcript; any other
  file follows Pi's rules above. Reading that starts at an offset greater than 0 (5) reads the first line first.

##### Lines

Every line is one JSON object. `headerMs` is the first line's `createdAt`; it is null for `storage` and when it is no
timestamp. The other lines count by `type`: `message` (by `role`: `user`, `assistant` and `tool`; any other role, such
as `system`, only updates `lastLineMs`) and `compaction`. Any other line (`tool_review_state`, a second header, unknown
types) is ignored entirely, and so is a `message` or `compaction` without a string `id`, without a timestamp (3.1) as
`createdAt`, or with a `createdAt` earlier than `headerMs - 2000`. The last is copied history: a fork is a new file with
the time of the fork in its header, new row and compaction ids, and the original times and usage. `schema` (1, 2 or
absent) changes nothing here: version 2 only moved images into an envelope of their own (`binaryStorage`).

A row is appended when it is complete: an assistant row when its stream has ended, a tool row when the tool has ended.
A row that changes later keeps its `id`. It is appended once more when it is the last line; otherwise the whole file
is rewritten through a temporary file renamed over it, a new identity that section 5 reads from the start, where the
same keys merge as updates (4.4) and the file's actions carry on, so a tool result read again is not delivered twice
(6.10). This happens when a sub-agent that ran in the background ends (its `Task` row), when a reply saved early is
completed (`status` `streaming`, below), and when the user regenerates an answer or edits a message, which removes the
rows from that point on.

##### Timing

`createdAt` of an assistant row is the moment its stream opened, after the provider's first response: neither the start
of the request nor the end of the answer. The durations beside it place both:

| Field | Runs |
| --- | --- |
| `meta.usage.modelCall.durationMs` (0.25+) | from the dispatch of the request to the end of its stream |
| `meta.usage.modelCall.firstTokenMs` (0.25+) | from the dispatch to the first text or thinking token |
| `meta.responseDurationMs` (not on sub-agents' rows) | as `modelCall.durationMs`, measured by Pi (1.1+; PI-Desktop 0.24 has 1.5); the stream alone when Pi gives none |
| `meta.modelStreamDurationMs` (not on sub-agents' rows) | from `createdAt` to the end of the stream; the sum of the streams when the answer was retried inside one row |

With `C` = `createdAt`, `D` = `modelCall.durationMs`, else `responseDurationMs`, and `M` = `modelStreamDurationMs`, each
used when it is a finite number ≥ 0 and truncated to whole milliseconds (3.6):

- `endMs = C + min(M, D)` when both are known, `C` plus the known one when one is, else `C`.
- `startMs = endMs - D` when `D` is known, else null.
- `firstMs = startMs + firstTokenMs` (truncated) when `startMs` is not null, `D` is `modelCall.durationMs` and
  `firstTokenMs` is a finite number from 0 to `D`; else null.

With both durations the interval is the request exactly. With `D` alone its length is right, so its speed is, but it
lies later by the wait for the provider's first response.

##### Assistant rows

`m` = `meta`, `u` = `m.usage`; a value that is not an object counts as an empty one.

1. A row with `m.status == "streaming"` is the unfinished part of a reply, saved because the user wrote into the
   running turn: no response; its lane (*Work state*) is `generating` since `createdAt`.
2. The row's *calls* are the elements of `u.operations` that are objects with a non-empty string `operationId`, when
   there is one (a rollup of several requests, whose own numbers are then not used); else `u` itself, when `m.usage` is
   an object.
3. A call's key is `"pi-desktop:" + operationId` when that is a non-empty string, else `"pi-desktop:" + id` with the
   row's `id`. A call whose key was first seen in another file gives no response, and a row whose calls all are such
   changes no lane either. A repeat in the same file is an update (4.4).
4. A call's stop reason is `modelCall.stopReason` when that is a string, else `m.status` when that is `error` or
   `aborted`, else unknown.
5. A call with at least one of its four token counts > 0 emits a response: `startMs`, `endMs` and `firstMs` as above,
   `final = true`, `model` = its `modelId`, else `m.modelId` (non-empty strings), `provider` null. `startMs` and
   `firstMs` are null when its stop reason is `error`, `aborted`, `deferred` or `pending` (as Pi's), and on every call
   of a row with two or more: the row has one time for all of them, and its `D` is then `responseDurationMs` alone.
6. The lane follows the last call's stop reason (a row without calls: `m.status`, as in step 4): `toolUse` → `tools`;
   anything else, also unknown → the lane ends.

A status `error` with another stop reason keeps its times: the answer arrived whole, and PI-Desktop marked it (an empty
answer, a tool call written as text).

##### Tool rows and side usage

A tool row's *block* is the first object of type `tool_call` in `blocks`; its end `E` is the block's `completedAt` when
that is a timestamp, else `createdAt + durationMs` when that is a finite number ≥ 0, else `createdAt`.

*Side usage* emits a response with `startMs` and `firstMs` null and `final = true` when one of its four counts is > 0,
and never sets the agent's model:

- image requests: every element of the block's `result.details.operations` whose `usage` is an object with a non-empty
  string `operationId`; key as above, `endMs = E`, `model` = its `modelId`, tokens as below;
- a `compaction` row's `usage`, the summary call: key `"pi-desktop:" + id`, `endMs = createdAt`, `model` = the row's
  `modelId`, tokens in Pi's names (*Tokens* above, with `cacheWrite1h`).

A sub-agent's own requests each have an assistant row, tagged with the `Task` call that started it, so they count like
the session's and need no rollup: `subagentUsage` and its events go to PI-Desktop's ledger only.

##### Tokens

| Field | Value |
| --- | --- |
| `input` | `inputTokens + cacheReadTokens + cacheWriteTokens` |
| `cachedInput` | `cacheReadTokens` |
| `cacheWriteInput` | `cacheWriteTokens` |
| `output` | `outputTokens` |
| `reasoning` | `reasoningTokens` (absent → 0) |

`inputTokens` is uncached input only (`totalTokens` is the sum of the four counts, and is not used); `outputTokens`
already includes reasoning. `cacheWrite1hInput` is 0, except for a compaction. `cost` and `costStatus` are not used, as
Pi's cost is not: only some calls have one (it is absent when `costStatus` is `unknown`), it comes from PI-Desktop's own
catalog or the provider's bill, and one price table for every source keeps days comparable and lets them be priced
again (9.7). `providerId` is an internal id, so `provider` is null (3.2) and a model run locally is unpriced, not free.

##### Work state

A session and its sub-agents share one file and are one agent. The state is a set of *lanes*, each `generating` since a
time, `tools` since a time, or ended: the session's own, and one per sub-agent, named by the `Task` call that started it
(`m.parentToolCallId`, a non-empty string on that sub-agent's rows). A row with a non-empty string
`m.nestedParentToolCallId` (a call made inside a code-mode tool that is still running) changes no lane.

| Row | Its lane |
| --- | --- |
| `user` | `generating` since `createdAt`; on the session's own lane, every sub-agent's lane ends |
| `assistant` | steps 1 and 6 above; `tools` and the end count from `endMs` |
| `tool` | `generating` since `E` |

A `Task` row (block `name` `Task`, a string `callId`) of the session also says how its sub-agent stands, when
`result.details.status` is a string: `running` (it works on in the background) → the lane `callId` is `generating`
since `E`; any other value → that lane has ended for good, and later rows of that sub-agent change no lane (a
rewritten `Task` row stands before them).

The agent is `generating` when a lane is, with `inFlightStartMs` and `phaseSinceMs` = the latest of their starts; else
`tools` when a lane is, since the latest of theirs; else `idle`, since the latest `endMs` or `E` that ended a lane (also
one that was not open).

##### Metadata and actions

- The session id is the file's name without `.jsonl`. `isSubagent` is false and there is no parent, wherever the file
  lies: a transcript is one main session, and its sub-agents' responses are its own.
- `project` = basename (split on `/` and `\`) of the path of the session's project, else `pi-desktop` (a session without
  a project). `cwdPath` is null: the agent process does not run in the project's folder (10.6). The path is not in the
  transcript but in `pi.sqlite`, in the folder that holds the transcript's folder, read with the rules of WorkBuddy's
  `workbuddy.db` (4.9 *Metadata*: a regular file, opened as in 4.5, closed after a short read, and only when it or its
  `-wal` changed, at rediscovery; anything missing gives nothing). Only these two queries run, with the session id:
  `SELECT p.path FROM sessions s JOIN projects p ON p.id = s.project_id WHERE s.id = ?` and
  `SELECT thinking_level FROM sessions WHERE id = ?`.
- `thinking_level` is the session's current effort (EXECUTION-MODES *Session-current facts*); no row records one, so a
  response has no effort fact.
- `model` = the model of the latest response created or updated by an assistant row of the session itself, not of a
  sub-agent, that names one.
- `lastLineMs` = the latest of the header's `createdAt` and, over the rows not ignored above, `createdAt`, an assistant
  row's `endMs` and a tool row's `E`; rows whose keys another file owns count too.
- Actions (6.10): the tool rows without `m.parentToolCallId` and `m.nestedParentToolCallId`. A row is written when the
  tool has ended, so it is call and result in one. A row with neither `completedAt` nor `durationMs` is a note
  PI-Desktop adds about background work, not a call.

##### Known approximations

- The transcripts are read, not the usage ledger (`turns.usage_json` of `pi.sqlite`). Both are written as each request
  ends, but the ledger keeps one sum per turn without the time of any request, so it could give neither speed nor a
  request's own day. What only the ledger has is not counted: attempts a retry replaced in the same row, a silent
  answer that was asked for again, cache warming, model calls of code-mode scripts, and the compactions of sub-agents.
  One-shot calls for plugins, computer use and live voice are in no transcript either. A session's totals can therefore
  be lower than PI-Desktop's own usage view.
- An answer removed by regenerating or editing stays in today's live totals, but the daily history (8) analyses the
  file as it is and no longer has it; the retired `.revisions.jsonl` files are not read either.
- A part of a rollup that its operations do not explain (sums from versions without operation ids) is not counted.
- The reply being written (`<id>.inflight.json`) is not read: it holds text and no token counts, and the row before it
  already shows the request in flight.
- Before 0.25 no row says that the model asked for tools, so the agent shows `idle` while its tools run, until the
  first one ends. Of parallel tool calls, the first to end already shows `generating`.
- A sub-agent's first request is not visible before it ends, unless the sub-agent runs in the background. Several lanes
  that generate at once are one in-flight estimate. After an interruption that leaves no assistant row, or a quit
  while sub-agents run, the phase stays until the 300-second rule (6.3).
- Verification target: a response's speed equals PI-Desktop's own rate, `outputTokens * 1000 / modelCall.durationMs`
  (`packages/shared/src/model-statistics.ts`), and a session without the calls named above has the ledger's totals.
- Not yet checked on real files: `modelCall` (0.25+), the relocation pointer, and `pi-host`. The totals of the
  reporter's session (0.24.0, Windows 11) are checked by the fixture.

### 4.14 OpenClaw

OpenClaw (`openclaw/openclaw`, MIT; npm `openclaw`) is an agent gateway for chat channels, its web app and its
desktop companions; its agent runtime grew out of Pi. From 2026.8.1 (agent database schema 8 and later, also the
extended-stable lines 2026.8.3x and 2026.9.3x) the Gateway keeps every session transcript in one SQLite database per
OpenClaw agent (a configured persona, not a sub-agent), one transcript entry per row, in the JSONL entry format of Pi
(session version 3 or 4). Evidence: `spec/research/openclaw.md`; fixtures: `spec/tools/openclaw_fixtures.py`
(`spec/fixtures/openclaw`). Out of scope: 2026.7.x and older (JSONL files under `<state>/agents/<agentId>/sessions`),
PostgreSQL agent stores, incognito threads (memory only), remote Gateways and Gateways inside WSL (the Windows Hub's
default setup).

OpenClaw counts here only the requests its own runtime sends. A turn that OpenClaw hands to another agent runtime —
Claude Code (`claude-cli`), the Codex app server, an ACP agent — is mirrored into the transcript as one message with
the whole turn's usage and no request timing, while that agent writes every request to its own log: those mirrors
count nothing here (*delegated* below). Claude Code's requests count under `claudeCode` (it shares the user's
`~/.claude`), Codex's under `codex` (its rollouts are in OpenClaw's agent-scoped Codex homes, a Codex root of
section 2, or in the user's own Codex home), and an ACP agent's under its own source when Agent Speed reads it.

#### Roots and discovery

- **State folders** (section 2): `$OPENCLAW_STATE_DIR` when it is set (a leading `~` is the home folder), and then
  nothing else. Otherwise `<base>/.openclaw` and every folder `<base>/.openclaw-<name>` whose `<name>` matches
  `^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$` and is not `default` in any letter case (named profiles; `--dev` is the profile
  `dev`), where `<base>` is `$OPENCLAW_HOME` when it is set (a leading `~` is the home folder), else the home folder.
  Profile folders are listed in ordinal order after `.openclaw`. Folders that do not exist are skipped; a path listed
  twice is read once.
- **Databases**: for every folder `<agentId>` of `<state>/agents` (not a symlink, name not starting with `.`), the
  regular file (not a symlink) `<state>/agents/<agentId>/agent/openclaw-agent.sqlite`. Nothing else matches (the
  sentinel `incognito-openclaw-agent.sqlite`, archives, `-wal`, `-shm`, `.seal`).
- **User location** (2.1): one folder or file. A folder that contains
  `openclaw-agent.sqlite` is an agent folder (OpenClaw's `agents.entries.*.agentDir`) and contributes that database;
  any other folder is a state folder; a file named `openclaw-agent.sqlite` is used directly.
- **Opening**: read-only, exactly like OpenCode (4.5): `mode=ro`, busy timeout 2 s, `immutable=1` when the header says
  WAL and no `-wal` file exists, short read transactions; reading never creates a file. Only the tables
  `session_windows`, `session_nodes`, `transcript_events` and `transcript_rewrite_watermarks` are read, and of
  `trajectory_runtime_events` the rows of *Trajectory rows*: the same database holds OpenClaw's credentials
  (`auth_profile_*`) and memory, which are never selected. A database without
  `session_windows` or `transcript_events` (agent schema 1 of 2026.5–2026.7, which held no sessions) contributes
  nothing and is reported as unsupported (warning `unsupportedFormat`).

#### Windows and agents

- One agent per **transcript window**, a row of `session_windows` (a reset, rollover, fork or recovery starts a new
  window of the same logical session). Agent id `<database path>#<session_id>`.
- `isSubagent` = the window's `spawned_by` is a non-empty string (children of `sessions_spawn`, whose session key is
  `agent:<agentId>:subagent:<uuid>`). Parent: the window `session_nodes.current_session_id` of the session key
  `spawned_by` in the same database, when it is tracked; a parent in another agent's database is not linked.
- **Delegated window**: `acp_owned = 1`, or `agent_harness_id` (trimmed, lower-cased; the runtime of the window's
  latest run) is non-empty and not `openclaw`, `pi`, `auto` or `default`. Every other window is *embedded*. A missing
  column counts as empty or 0.
- **Rows**: the window's `transcript_events` in `seq` order. The entry is `event_json` when it is not null, else the
  zstd frame in `event_zstd` (agent schema 23+; that column is selected only when it exists), decoded with at most
  `event_utf8_bytes` (≤ 4 MiB) of output. A row that fails to decode, is not valid UTF-8 or is not a JSON object counts
  as one malformed line (section 4); an entry longer than 32 MiB is skipped like a long line. The entries are fed in
  order to the state machine below, like the lines of a Pi file.

#### Records

Every rule of 4.7 and 4.13 applies to the entries — the header, record classification, state and phase table,
assistant steps 1–5, tokens, metadata (`project` = basename of the header `cwd`; `model` = the latest response's
`message.model`), deduplication and copied history (`headerMs − 2000`) — with these differences:

- **Keys**: `"openclaw:" + id + ":" + stamp` (the stamp of 4.7 step 2).
- **Timing**: there is no duration field. `startMs = message.timestamp` (taken when OpenClaw's provider transport
  creates the response, before the request is built and sent) and `endMs` = the entry `timestamp`, the time the
  finished message was appended (a few milliseconds after the stream ended).
- **Stop reasons**: `stop`, `length`, `toolUse`, `error`, `aborted`; a missing or other value counts as `aborted`
  (4.7 step 3).
- **Tokens**: as Pi, with `reasoning = usage.reasoningTokens` (absent → 0; OpenClaw's own transports do not report
  reasoning) and `cacheWrite1hInput = usage.cacheWrite1h` (at most `cacheWrite`). A message whose
  `usage.usageReport.state` is `unavailable` (provisional stream counters, which OpenClaw's own accounting drops) emits
  no response.
- **No side usage**: only assistant messages emit responses (OpenClaw writes no `usage` entries and no usage on tool
  results, compactions or branch summaries).
- **Mirrors** (delegated turns): an assistant message is a mirror when `message.__openclaw.mirrorOrigin` is a
  non-empty string (the Codex app server; imported history), when `message.api == "cli"` and
  `message.provider == "claude-cli"`, when `message.provider` starts with `acp-`, or when its window has
  `acp_owned = 1` or the runtime (`agent_harness_id`, as above) `codex`, `claude-cli` or one starting with `acp`. A
  mirror emits no response and sets no model; it still counts for `lastLineMs` and, in an embedded window, for the
  phase.
- **Untimed responses**: an assistant message that is not a mirror, when its window is delegated or
  `message.api == "cli"` (the Gemini CLI backend, whose own logs live in a temporary folder that OpenClaw removes; the
  GitHub Copilot and Muse harnesses; other CLI backends), emits its response with `startMs = null`: the usage of a
  whole turn, written when the turn ended.
- **Phase**: an embedded window follows the 4.7 phase table. A delegated window stays `idle` (its turns run in another
  program, whose own log shows their live state when Agent Speed reads it).
- **Effort and speed**: from *Trajectory rows* (EXECUTION-MODES). `thinking_level_change` entries are written when a
  session starts and when a level is selected explicitly, not for a level a single message asks for, so they are not
  used, and neither is `session_nodes.entry_json`.
- **Actions** (6.10): tool calls and results as Pi; a mirror's calls add none.

#### Trajectory rows

Each attempt of a run writes `session.started` and then `trace.metadata` to `trajectory_runtime_events`, whose other
rows (`prompt.submitted`, `context.compiled`, `model.completed`, …) hold the conversation and are never read. The
table is optional: a database without it gives no facts. One query, per window, selects the rows in SQL (user's
decision, 2026-10-30), with `?1` the window and `?2` the highest `seq` read so far (`-1` at first):

```sql
SELECT e.seq, e.created_at, e.event_json, e.event_payload, e.event_codec, e.event_utf8_bytes
FROM trajectory_runtime_events e
WHERE e.session_id = ?1 AND e.seq > ?2 AND (
  (e.event_codec IS NULL AND length(e.event_json) <= 262144
    AND instr(e.event_json, '"type":"trace.metadata"') > 0)
  OR (e.event_codec = 'br' AND e.event_utf8_bytes <= 262144 AND length(e.event_payload) <= 262144
    AND EXISTS (SELECT 1 FROM trajectory_runtime_events p
                WHERE p.session_id = e.session_id AND p.seq = e.seq - 1 AND p.event_codec IS NULL
                  AND instr(p.event_json, '"type":"session.started"') > 0)))
ORDER BY e.seq
```

A database from 2026.8 has no `event_codec`, `event_payload` or `event_utf8_bytes` (and no compressed rows): that query
keeps the first arm without the column. Compressed rows have an empty `event_json`, so nothing in them can be matched
in SQL; the row right after a plain `session.started` is `trace.metadata` by construction. A `session.started` of 1 KiB
or more is compressed itself, and the `trace.metadata` after it is then not selected: that attempt is unknown.
`fixtures/parser-expected.json` lists in `openclaw.traceSeqs` the rows this query may return.

- **Decoding**: a row with `event_codec` NULL is `event_json`. A row with `br` is a Brotli stream (RFC 7932), decoded
  with at most `event_utf8_bytes` (1 … 262 144) of output and in memory only; it counts only when the output has
  exactly that length. Then the text must be UTF-8 and a JSON object whose top-level `type` is `trace.metadata`.
  Anything else is ignored and is not a malformed line, and nothing of it is kept.
- **Kept**: `created_at`, `data.model.thinkLevel` and `data.model.fastMode`; everything else of the row is discarded at
  once, the redacted configuration, skills and system prompt report included. A row without `data.model` is kept
  without facts. The facts and how they reach responses are EXECUTION-MODES.
- **Reading**: in the transaction that reads the window's transcript rows, before them; every row of a window at its
  first read. A row read later than the responses it covers updates them (4.4): OpenClaw buffers a recorder's rows
  until 32 are waiting or the attempt ends, so a row is often newer in the database than the attempt's first answers.
  A rewritten window (below) reads its rows again. Live reports keep what they froze.

Startup and reading (section 5): an agent database takes part in the startup order with the modification time of
the newer of `openclaw-agent.sqlite` and its `-wal`; within a database the windows are read in `created_at` order, ties
by `session_id`. Windows whose `transcript_updated_at` (else `created_at`) is within `todayStartMs − 15 min` or later
are read completely at startup; older windows start after their last row, reading only their header (the first row
whose entry has type `session`) first, as omp does for a file read from an offset (4.7). While running, change
detection watches the database and its `-wal` (file watcher plus the 1-second fallback, like 5.2). On a change, one
short transaction reads
`session_windows` (a few thousand rows at most) and `transcript_rewrite_watermarks`, then the rows with a `seq` above
the last one read of every window whose `transcript_updated_at` advanced, and all rows of a new window. A window whose
watermark `generation` changed, or whose highest `seq` dropped, was rewritten: it is reset (parser state, never the
dedupe set) and read again from its first row; the same keys merge as same-file updates (4.4). The source counts as
one "file" per database for discovery statistics.

#### Known approximations

- `endMs` is the append time: it includes OpenClaw's work between the end of the stream and the write
  (`message_end` hooks, the database transaction), normally milliseconds. `startMs` includes building the request and
  preparing credentials; retries inside a transport keep the original `timestamp`, so their back-off lowers the
  measured speed. Older OpenClaw versions behave the same (checked at 2026.8.1).
- Streams with asynchronous tool calls first write the finished part as an assistant message with empty usage
  (`toolUse`): it emits nothing and moves the phase to `tools`, and its tool results to `generating`; the final part
  carries the usage and the full interval.
- Delegated turns count under the agent that ran them only when Agent Speed reads that agent's log: ACP agents it
  does not read (GitHub Copilot CLI, Kilo Code, Qwen Code), Codex homes OpenClaw was told to put elsewhere
  (`appServer.codexHome`, a remote app server) and Claude Code on a paired remote node are not counted anywhere.
- Untimed responses are whole turns: a turn of several model calls counts as one request, without speed, and its
  price tier is chosen from the summed tokens.
- `agent_harness_id` names the runtime of a window's latest run only. A window whose runtime changed between runs
  (for example a model switch from an API model to a Codex-run one) treats all its messages by the latest runtime:
  earlier embedded requests lose their speed (or, after a switch to `codex`, `claude-cli` or ACP, their tokens).
- A CLI backend turn in an embedded window shows `generating` from its user message until the mirror arrives, while
  the CLI's own log shows the same turn; the live estimate (6.3) can count that time twice.
- Side calls (compaction summaries, session titles, memory, recaps, `/btw` side questions) are not stored as
  transcript entries and are not counted; totals follow OpenClaw's own session report (`/usage cost`), not the
  provider bill.
- Windows that OpenClaw's maintenance prunes (`session.maintenance.pruneAfter`, default 30 days) or moves to cold
  archive files are not read again; a history rebuild (section 8) cannot recover them.
- Trajectory rows expire sooner than transcripts: at most 10 MiB per window, 14 days and 512 MiB per database. A
  rebuild leaves older responses with an unknown effort. `OPENCLAW_TRAJECTORY=0` turns the rows off. An attempt can
  make several model calls and `trace.metadata` describes the attempt, so a `/think` inside one is not seen; while an
  attempt's rows are still buffered, its responses show the previous attempt's value as current.
- Derived from the OpenClaw source (2026.10.7, evidence in `spec/research/openclaw.md`); not yet verified against real
  databases.

### 4.15 Hermes Agent

Hermes Agent (`NousResearch/hermes-agent`, MIT; Python, the AI agent, not the JavaScript engine of the same name) runs
as a CLI and TUI, a desktop app, a messaging gateway, cron jobs and an ACP agent. It keeps no transcript with usage:
its sessions database (`state.db`) has only cumulative per-session counters. The source is Hermes's log,
`logs/agent.log`, which has one line per model API call of the agent loop with that call's tokens and duration, tagged
with the session id; besides the logs only three keys of each profile's `config.yaml` (Codex runtime and *Effort and
speed*, below) and one value of `state.db` (*Effort and speed*) are read. Evidence:
`spec/research/hermes.md`; fixtures: `spec/tools/hermes_fixtures.py` (`spec/fixtures/hermes`). Out of scope: Hermes on
another computer (remote gateways, SSH backends), inside WSL, and homes inside containers that this computer does not
see as folders.

#### Roots and discovery

- **Home** (section 2): `$HERMES_HOME` (trimmed) when it is not empty and, after a leading `~` is replaced by the
  home folder, an absolute path; else macOS `~/.hermes`, Windows `%LOCALAPPDATA%\hermes`
  (`%USERPROFILE%\AppData\Local\hermes` without `LOCALAPPDATA`). Hermes points `$HERMES_HOME` at a profile when it
  runs one, so a value that is the default home or lies inside it (compared case-insensitively on Windows) means the
  default home, a value whose parent folder is named `profiles` means that parent's parent, and any other value is a
  home of its own. The data-folder suffix of desktop channel builds (`$HERMES_DATA_DIR_SUFFIX`, baked into their
  bundle) is not used.
- **Log folders**: `<home>/logs` (the default profile), then `<home>/profiles/<name>/logs` for every folder `<name>`
  of `<home>/profiles` (not a symlink) that does not start with `.`, in ordinal order. Folders that do not exist are
  skipped; a path listed twice is read once. A user location (2.1) names a Hermes home (a folder that has a `logs`
  folder: that home's log folders as above) or one log folder (any other folder).
- **Files**: regular files (never symlinks) directly in a log folder named exactly `agent.log` or `agent.log.<n>`
  (`<n>` one or more ASCII digits): the live log and its rotated copies. No other log is read: `errors.log` repeats
  the warnings, `gateway.log` and `gui.log` exclude the agent loop, `install.log`, lock files and compressed copies do
  not match. Outside the log folders only `config.yaml` and `state.db` are read (below); `sessions/`, `.env` and
  `auth.json` are never opened.
- **Log sets**: each log folder is one *log set* with one parser state, shared by its files, in which every session
  id is one agent: agent id = the log folder's absolute path + `#` + the session id (empty for lines without one).

#### Lines

Files are UTF-8 (an invalid byte sequence reads as U+FFFD), split at `\n` with one trailing `\r` removed; the line
limit of section 4 applies. A *record line* is

```
YYYY-MM-DD HH:MM:SS,mmm LEVEL[ [<session id>]] <logger>: <message>
```

a 23-character timestamp (ASCII digits, the calendar and clock ranges of 3.1 with years 1970–9999; anything else
is not a record line), a space, a level (`DEBUG`, `INFO`, `WARNING`, `ERROR`, `CRITICAL`), an optional session tag, a
space, the logger name, `: ` and the message. Hermes writes the tag ` [<id>]` when the writing thread has a session
context. For the loggers below, the text after the level is
either ` <logger>: <message>` (no session; the id is empty) or ` [<id>] <logger>: <message>`, where `<id>` is the
non-empty text up to the first occurrence of `] <logger>: `. Every other line (other loggers and messages, the
continuation lines of multi-line messages, foreign text) is ignored and is not malformed.

Only four kinds of record line are read (in the patterns of this section `.` matches any character, line separators
such as U+2028 included):

| Kind | Logger, level | Message |
| --- | --- | --- |
| turn start | `agent.turn_context`, `INFO` | matches `^conversation turn: session=[^ ]* model=(.*?) provider=[^ ]* platform=([^ ]*) history=-?[0-9]+ msg=` |
| API call | `agent.conversation_loop`, `INFO` | starts with `API call #` (grammar below) |
| turn end | `agent.conversation_loop`, `INFO` or `WARNING` | starts with `Turn ended: ` or `Turn ended with pending tool result` |
| turn failed | `agent.conversation_loop`, `ERROR` | after an optional leading `[…]` group (the agent's log prefix, such as `[subagent-0]`) and spaces, starts with `API call failed after ` or `Non-retryable client error: ` |

The turn-start message continues with a preview of the user's message (`msg=` and a Python `repr`); only the two
groups of the pattern are read and nothing after `msg=` is ever looked at or kept. No other part of any line is kept
either: tool lines, which quote tool output, are not read (Hermes Agent records no tool actions, 6.10).

**Time.** The timestamp is the wall clock of the writing process (Python's `time.localtime`, milliseconds truncated),
without a zone. It is converted with the time-zone rules of this computer at the time of reading: a wall time that
occurs once is that instant; one that occurs twice (the hour repeated when clocks go back) is the earlier instant; one
that does not occur (the hour skipped when clocks go forward) is converted with the offset in force before the change,
so `02:30` in a skip from `02:00` to `03:00` is `03:30` after it. This is Python's `datetime.timestamp()` of a naive
local time with `fold = 0`. Fixtures name the zone they use (`timeZone`); implementations take the zone as a parameter
so the fixtures can be checked anywhere.

#### API-call lines

The message must match, as a whole:

```
^API call #([0-9]+): model=(.*?) provider=([^ ]*) in=(-?[0-9]+|\?) out=(-?[0-9]+|\?) total=(-?[0-9]+|\?) latency=(-?[0-9]+(?:\.[0-9]+)?)s(?: cache=(-?[0-9]+)/-?[0-9]+ \(-?[0-9]+%\))?(?: write=(-?[0-9]+))?(?: .*)?$
```

(N, model, provider, in, out, total, latency, cache read, cache write). A message that starts with `API call #` and
does not match is counted as a malformed line of the log set and otherwise ignored. Hermes appends ` id=…` and
` upstream=…` (which may contain spaces) and, for a response without usage, ` usage=unavailable`; these are not
read.

1. `key = "hermes:" + <session id> + ":" + N + ":" + <the 23-character timestamp text>` (N as written). The local
   timestamp text keeps the key independent of the time zone; the session id, N and the time together identify one
   call (N alone restarts when a gateway builds a new agent for a message). A key that was already seen, in any file,
   is a copy (a failed tool can quote `agent.log`): the line is ignored — no response, no phase change — except for
   `lastLineMs`. Repeats in the same file are ignored the same way.
2. When `in` or `out` is `?` (the provider returned no usage), or input and output below are both 0 (ACP-backed
   providers report zeros), there is no response.
3. Otherwise emit a response: `endMs` = the line's time; `startMs = endMs − d`, where `d` = latency × 1000 computed
   exactly from its decimal digits and truncated to whole milliseconds (both saturated as in 3.6), when latency does
   not start with `-`, else `startMs = null` (a wall-clock step); `final = true`; `model` = the model group (empty →
   null); `provider` = the provider group (empty or `unknown` → null); tokens:

   | Field | Value |
   | --- | --- |
   | `input` | `in` (Hermes's `prompt_tokens`: uncached input + cache read + cache write) |
   | `cachedInput` | the cache read of ` cache=<read>/<prompt> (<p>%)`, else 0 |
   | `cacheWriteInput` | ` write=<n>`, else 0 |
   | `output` | `out` |
   | `reasoning`, `cacheWrite1hInput` | 0 (not on the line) |

   Values follow 3.2 (integers exact, negatives 0, capped at 10^12). `total` and the prompt and percentage of `cache=`
   are not used.

**Timing.** Hermes takes the request start once per loop iteration, before it builds the request and before its own
retries, and computes `latency` when the response has been received and checked; the line is written a few
milliseconds later. So the interval includes request building, time to first token, streaming and Hermes's in-call
retries with their back-off, and `startMs` is exact to about ±50 ms (latency has one decimal). The valid-interval and
minimum-duration rules of 3.3 apply as usual.

#### Agents and phase

State per agent: `phase` (starts `idle`), `inFlightStartMs`, `model`, `isSubagent`, `lastLineMs`. An agent exists
from its first record line of the four kinds.

| Line | Action |
| --- | --- |
| any of the four kinds | `lastLineMs` = the latest line time of the agent |
| turn start | phase `generating`, `inFlightStartMs = ts` (while the Codex runtime switch is on: `idle`, null; below); `model` = the model group when not empty; `isSubagent` = the platform group is `subagent` |
| API call (accepted, also without usage) | `model` = its model when not empty; when phase is `generating`, `inFlightStartMs = ts` (the next request, or the turn's end, follows) |
| turn end, turn failed | phase `idle` |

- An API call outside a turn (a plugin side question or `/btw`, which runs one request without a turn) changes no
  phase. Background review and side-question turns reuse their session's id and count as its turns.
- There is no `tools` phase: Hermes logs a tool only when it ends, and concurrent tools log from threads without a
  session tag. Tool time therefore shows as `generating`.
- `project` and `cwdPath` are null (the log names no working directory). `isSubagent` comes from the turn line
  (`delegate_task` children run with platform `subagent`); `parentId` is null, since the log does not link a child to
  its parent.
- Effort and speed facts (EXECUTION-MODES): none; the log records neither.

#### Effort and speed

The log has no effort and no tier per request, so a response stays unknown. An agent's current values come from two
files of the log folder's parent, the same folder `config.yaml` is found in (no file for a log folder of another name;
EXECUTION-MODES, *Current values*):

- **`state.db`** (user's decision, 2026-10-30; it replaces the rule that it is never opened): a regular file (a symlink
  is not followed), opened read-only with the rules of 4.5, so no `-wal` or `-shm` is ever created, for one short read
  of one query per session id and closed right after it
  (Hermes defers its database maintenance while a foreign process holds the file, so no connection is kept):
  `SELECT CASE WHEN length(model_config) <= 65536 THEN model_config END FROM sessions WHERE id = ?`. It runs only when
  `state.db` or its `-wal` changed since the last read, at rediscovery (section 5), so at most once per 10 seconds. A
  file, table, column or row that is missing, a NULL, or text that is not a JSON object gives nothing. Of the object
  only `reasoning_config` is taken: an object with `enabled: false` is `off`; else its `effort` string; anything else
  nothing. The rest of the row and every other table (`messages`, `system_prompt`) are never selected.
- **`config.yaml`**: the scalars `reasoning_effort` and `service_tier` of a top-level `agent` block, read in the same
  pass, from the same bytes and with the same line rules as `openai_runtime` below, as configured values. A line that
  has indentation 0 ends the block and opens one when it matches
  `^(agent|"agent"|'agent')[ \t]*:([ \t]+(#.*)?)?$`. A key line matches
  `^(reasoning_effort|"reasoning_effort"|'reasoning_effort'|service_tier|"service_tier"|'service_tier')[ \t]*:(|[ \t].*)$`;
  its value is the plain scalar when the text after the colon matches
  `^[ \t]+("[ \t]*([A-Za-z0-9._:-]+)[ \t]*"|'[ \t]*([A-Za-z0-9._:-]+)[ \t]*'|([A-Za-z0-9._:-]+))([ \t]+#.*)?[ \t]*$`,
  else none. The last key line of each key decides. This is no YAML parser: flow mappings, block scalars, deeper keys
  (`agent.reasoning_overrides`) and other blocks (`delegation`) are not recognized.

#### Codex runtime

Hermes can hand whole turns to Codex (`codex app-server`, Codex's own agent loop, started by Hermes with Hermes's
environment, so its rollouts land in the Codex home `$CODEX_HOME`, else `~/.codex`, and count under `codex`, 4.2). Such
a turn writes its turn-start line but no API-call line and no end line, so without this rule its agent would stay
`generating`, with an in-flight estimate (6.3) overlapping the Codex agent's, until the 300-second staleness rule.
Hermes selects this runtime with the key `model.openai_runtime` of the profile's `config.yaml`: `codex_app_server`
selects it; `auto` (the default), an empty or missing value and any other value keep Hermes's own runtime (Hermes
trims and lowercases the value; the `/codex-runtime` command writes `codex_app_server` or `auto`). Each log set has a
*Codex runtime switch*, read from that one key and nothing else of the file:

- **File**: `config.yaml` in the parent folder of the log folder, when the log folder is named `logs` (compared
  case-insensitively on Windows): `<home>/config.yaml` for `<home>/logs`, `<home>/profiles/<name>/config.yaml` for that
  profile's logs (macOS `~/.hermes/config.yaml`, Windows `%LOCALAPPDATA%\hermes\config.yaml`). Every profile has its
  own file and does not inherit the default profile's. A log folder with another name (a user location) has no file
  and its switch is off. The administrator overlay `/etc/hermes/config.yaml` (`$HERMES_MANAGED_DIR`) is not read.
- **When**: before a log set's startup backlog is read, and at every rediscovery (section 5, every 10 seconds) before
  that set's new lines are read, the file's status is checked (a symbolic link is followed, as Hermes follows it). The
  file is read only when it is a regular file whose modification time or size differs from those of the last
  successful read (startup always reads it).
  - Missing, or not a regular file: the switch is off.
  - Larger than 1 MiB (1 048 576 bytes, at the check or while reading): the switch is off.
  - Any other failure (no permission, a sharing violation, an I/O error): the switch keeps its value and the next
    check reads the file again.
  - Windows: the file is opened with read, write and delete sharing and closed right after reading, so Hermes can
    replace it (it writes `config.yaml` by atomic replacement).
- **Reading**: the bytes are decoded as UTF-8 (an invalid sequence reads as U+FFFD; one leading U+FEFF is removed, as
  Hermes reads `utf-8-sig`) and split at `\n` with one trailing `\r` removed. This is a tolerant line reader for the
  block layout Hermes writes and hand edits of it, not a YAML parser:
  1. A line that is empty or starts with `#` after its leading spaces and tabs is blank or a comment and is skipped
     everywhere.
  2. The *indentation* of every other line is its number of leading U+0020 spaces (a line that starts with a tab
     has indentation 0). A line with indentation 0 ends the current `model` block, and opens a new one when it
     matches `^(model|"model"|'model')[ \t]*:([ \t]+(#.*)?)?$` (the key alone, optionally followed by a comment).
  3. In a `model` block, its first line sets the block's indentation `n` (> 0); only its lines with indentation
     exactly `n` are keys of `model` (deeper lines are not). A key line whose text after the `n` spaces matches
     `^(openai_runtime|"openai_runtime"|'openai_runtime')[ \t]*:(|[ \t].*)$` sets the switch: on when the group after
     the colon matches
     `^[ \t]+("[ \t]*codex_app_server[ \t]*"|'[ \t]*codex_app_server[ \t]*'|codex_app_server)([ \t]+#.*)?[ \t]*$`,
     with `codex_app_server` compared ASCII case-insensitively; off for every other value (empty, `auto`, `on`,
     `${VAR}`, a block scalar, a comment).
  4. The last such key line of the file decides; with none the switch is off. No other line changes it: keys of other
     sections, the root-level `openai_runtime`, flow mappings (`model: {openai_runtime: …}`) and list items are not
     recognized.
- **Effect** (per log set, while its switch is on): a turn-start line updates `lastLineMs`, `model` and `isSubagent`
  as usual but sets phase `idle` and `inFlightStartMs = null` instead of `generating`. When a check turns the switch
  on, every agent of the log set in phase `generating` becomes `idle` with `inFlightStartMs = null`; turning it off
  changes no phase (the next turn start does). API-call, turn-end and turn-failed lines are handled as before, so a
  turn Hermes still runs itself (a fallback provider after a Codex failure, or a provider the Codex runtime does not
  apply to) counts its responses but shows no `generating` phase and no in-flight estimate. Responses, totals and daily
  history do not depend on the switch.

#### Reading and rotation

- Startup reading order and the startup rule of section 5 apply per file; all files of a log set feed its one parser
  state, so a turn that started in `agent.log.1` continues in `agent.log`.
- Rotation renames files (`agent.log.2` → `agent.log.3`, `agent.log.1` → `agent.log.2`, `agent.log` →
  `agent.log.1`, deleting the oldest) and starts a new `agent.log`. Files are therefore followed by identity (macOS:
  device and inode; Windows: volume serial number and file index): a file whose identity was being read under
  another path of the log set continues under its new path from the same offset — no reset, nothing read again — and
  lines appended to it after the rename (another process that had not reopened yet) are read normally. The new
  `agent.log` is a new identity and is read from offset 0. A file that shrinks keeps the rule of section 5 (read again
  from offset 0); the dedupe set discards the responses already counted and the replayed lines end in the same phase.
- Windows: Hermes renames the live log while other processes write to it, so a reader opens it with read, write and
  delete sharing and does not keep it open between reads.
- Settings (DESIGN 5) count today's main sessions: distinct session ids with a turn-start line today whose platform
  is not `subagent`.

#### Known approximations

- No reasoning split: `reasoning` is 0, and `output` includes reasoning only where the provider counts it there (the
  line carries Hermes's normalized output, as Hermes bills it).
- Tool runs show as `generating`, and the in-flight estimate (6.3) runs during them; the first request of a turn is in
  flight from the turn start.
- Turns that end without an end line stay `generating` until the staleness rule (300 s): preflight-compression
  timeouts, killed processes, and Codex-runtime turns that the switch does not see (below).
- The Codex runtime switch follows the file, not each turn. Hermes applies a changed value from the next session ("the
  current cached agent keeps the prior runtime"), Agent Speed at its next check for every session of the profile.
  Hermes applies the runtime only to the providers `openai` and `openai-codex` and to named custom providers that
  Codex knows; with the switch on, turns of other providers count their responses but show no `generating` phase.
  The switch does not see the `/etc/hermes` overlay, `$HERMES_IGNORE_USER_CONFIG`, a hand-written
  `model.api_mode: codex_app_server`, flow-style or `${VAR}` values, or the last good configuration Hermes keeps
  using while its file does not parse (duplicate keys, tab indentation). Codex-runtime turns count under `codex` only
  when Hermes's `CODEX_HOME` is a Codex root Agent Speed reads (section 2).
- A side question counts for the session of the thread that ran it (another session, or the empty id).
- Context compression gives a session a new id inside a turn; Hermes keeps logging the rest of the turn under the old
  id, and the next turn appears as a new agent.
- Calls Hermes does not log are not counted: auxiliary calls (titles, compression summaries, vision, web extraction,
  memory), responses refused by a content filter, and truncated or invalid responses that Hermes retries. Hermes's own
  totals miss the auxiliary calls too.
- Mixture-of-agents presets fold their advisors' tokens into the aggregator's line; the model is the preset's name and
  the provider `moa`, so these responses are unpriced (9.2).
- Rotation deletes old lines (default 5 MB × 3 backups): daily history keeps what was read before (section 8), and
  lines rotated away before the first read are lost. With `logging.level` above `INFO` nothing is logged.
- `reasoning_config` is a session's starting value for the CLI (written with the row) and its latest for the TUI;
  gateway overrides (`/reasoning --session`) stay in memory. `service_tier` in the same cell is not read: its effect is
  bounded windows and per-provider rules that a stored word cannot show. Log lines that name a `reasoning_config` carry
  no session and are not used; neither are request dumps, which hold conversations.
- A log written in another time zone (a container with `TZ=UTC` writing into this computer's Hermes home) is
  misplaced by the difference.
- Derived from the Hermes source (main `9b904dcc22c2`, after v0.22.5; `model_config` from `2d2808ee`; evidence in
  `spec/research/hermes.md`); not yet verified against real logs. Verification target (checked by hand, outside the app): per session, the sums of
  `input` and `output` equal `state.db`'s `sessions` counters (`input_tokens + cache_read_tokens +
  cache_write_tokens`, `output_tokens`) for sessions without Codex-runtime turns, and each response's
  `endMs − startMs` equals Hermes's own `latency`.

### 4.16 Factory Droid

Factory Droid is the coding agent of Factory AI (closed source): the CLI `droid`, interactive and `droid exec`, and the
Factory Desktop app, which runs the same agent and writes the same files. Each session has a transcript, which times
every model call but records no usage, and next to it a settings file (*sidecar*) whose cumulative counters droid
rewrites as the session runs. So the calls, their timing, model and effort come from the transcript, and their tokens
from the growth of the counters, *allocated* to the calls written since (below). Evidence: `spec/research/droid.md`
(issue #33, checked on droid 0.250.0; public recordings of droid on Linux and Windows and of Factory Desktop in
third-party test data); fixtures: `spec/tools/droid_fixtures.py` (`spec/fixtures/droid`). Out of scope: sessions of
droid before 0.123, which kept no counters (they count nothing), cloud sessions without local files, droid inside WSL.

#### Roots and discovery

- **Root** (section 2): `~/.factory/sessions`. Factory documents no environment variable for this folder.
  `FACTORY_HOME_OVERRIDE`, which third parties found in the binary and read in two different ways, is not used; a moved
  folder is added as a user location (2.1).
- **User location**: one folder. When it contains a folder named `sessions` (compared case-insensitively on Windows)
  it is the Factory folder and that `sessions` folder is the root; otherwise the folder itself is the root.
- **Sessions**: regular files (never symlinks) whose name ends in `.jsonl` and does not start with `.`, directly in the
  root (older droid versions) or in a folder directly in it (the working directory with its separators replaced by `-`,
  such as `-Users-dev-projects-forge` or `-C-Users-dev-halo`; not a symlink, name not starting with `.`); nothing
  deeper. The *session id* is the file name without `.jsonl` (droid names the file after `session_start.id`). The
  sidecar is the regular file `<session id>.settings.json` in the same folder. Nothing else is opened: not
  `<session id>.settings.json.bak` (the previous copy droid keeps), index and cache files, or anything outside the
  root — `~/.factory/settings.json` holds the user's API keys in plain text.

#### Transcript lines

Lines follow section 4 (malformed and long lines). A line's time `ts` is its `timestamp` (3.1); the phase starts
`idle`.

| Line | Action |
| --- | --- |
| first `type == "session_start"` | `project` = basename of `cwd` (split on `/` and `\`), `cwdPath` = `cwd`. `parent` and `callingSessionId` are kept when they are *session ids* (strings matching `^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$`, so no other file name can be formed from them); any other value counts as absent. `isSubagent` = `callingSessionId` is present. Later `session_start` lines are ignored. |
| `type == "message"` with a `ts`, `message.role == "user"` | `message.visibility == "user_only"` (notices and hook records, shown to the user and never sent to the model): only `lastLineMs`. Otherwise (no `visibility`: the user's text or tool results; `llm_only`: the context droid adds to each turn): `pendingStartMs = ts`, phase `generating` (`inFlightStartMs = ts`). |
| `type == "message"` with a `ts`, `message.role == "assistant"` | a call (below) |
| `type == "compaction_state"` with a `ts` (a summary of the conversation so far) | the input weight starts over here (Allocation); when the phase is `generating`: `pendingStartMs = ts` and `inFlightStartMs = ts` (the summary call ended, the next request follows) |
| `type == "agent_turn_outcome"` (written without a timestamp) | phase `idle`, `pendingStartMs = null` |
| anything else (`todo_state`, other types and roles) | only `lastLineMs` |

`lastLineMs` = the latest `ts` of any line, including assistant messages ignored by deduplication.

**Calls.** An assistant message with a `ts` whose `id` is a non-empty string is a call with the key
`"droid:" + id`, unless that key is owned by another file (3.4: forks copy their parent's messages with their ids and
timestamps) or was already seen in this file (a repeated line changes nothing). The file claims the key and the call
becomes an *open* response:

- `startMs = pendingStartMs` (may be null), `endMs = ts`, `final = true`, one request. In the recordings each
  assistant message is one model call, written when it ends, and the user line before it (a prompt, the turn's context
  or tool results) is written just before the request is sent, so the interval is the call's end-to-end time (3.3).
- `model` = `message.modelId` when it is a string that is not blank (trimmed), else the session model (Sidecar) as it is
  when the call's tokens are allocated. Custom ids (`custom:<name>-<n>`, the user's own models) stay as written; 9.2
  prices them by `<name>`.
- `provider` = `custom` when the model starts with `custom:` (ASCII case-insensitive), else null. The sidecar's
  `providerLock` names an API dialect (`anthropic`, `openai`, `generic-chat-completion-api`), not a provider, and is
  not used.
- Its two weights (Allocation) and its effort fact (EXECUTION-MODES).

Then `pendingStartMs = null`; phase `tools` when `message.content` is an array with a block whose `type` is
`tool_use`, else `idle`. The agent's `model` is the latest call's `modelId`, else (no call yet, or the latest call has
none) the session model. An open response is emitted (4.4) when tokens are allocated to it.

#### Sidecar

- **Reading**: the whole file, which must be a regular file (a symlink is not followed) of at most 1 MiB, valid UTF-8
  (one leading U+FEFF is removed) and a JSON object (3.6); otherwise it is *unreadable* and changes nothing (droid may
  be replacing it; the next read cycle tries again). A readable sidecar sets the session model, and it has *counters*
  when its `tokenUsage` is an object. On Windows it is opened with read, write and delete sharing and closed right
  after reading (droid replaces it and keeps a `.bak`).
- **Counters**: `inputTokens`, `cacheCreationTokens`, `cacheReadTokens`, `outputTokens` and `thinkingTokens` of
  `tokenUsage`, each a token value of 3.2 (missing → 0). Not used: `factoryCredits` (Factory's billing unit, not
  tokens), `inclusiveTokenUsage` and `childInclusiveTokenUsageBySessionId` (they add the session's sub-agents, which
  count in their own files), `lastCallTokenUsage`, and `assistantActiveTimeMs` (the summed wall time of whole turns,
  tool runs included — 75.4 s for a recorded 75.2 s turn — so it cannot time calls).
- **Session model**: `effectiveFactoryRouterModel.modelId` when it is a string that is not blank (the model Factory's
  router chose when `model` is `auto`), else `model` when it is a string that is not blank and not `auto` (ASCII
  case-insensitive); trimmed; else null.
- **Own counters**: a session with a `parent` (a fork, or a successor started by droid 0.226's `/compress` or by
  `/handoff`) starts from its parent's counters: a recorded `/compress` successor began at its parent's 60/37
  input/output tokens, while its `assistantActiveTimeMs` started over; forks are assumed alike. Its own counters are,
  field by field, `max(0, counter − parent counter)`. The parent's counters come from the sidecar
  `<parent>.settings.json` in the same folder, read by the rules above whether or not the parent's transcript exists:
  no such file, or a readable one without counters, gives 0. One that exists but is unreadable (droid may be replacing
  it) leaves the own counters *unknown*: the session's sidecar read changes nothing in that read cycle, exactly as when
  the session's own sidecar is unreadable, and the next read cycle tries again. The session remembers the signature of
  that parent sidecar (size, modification time and identity: macOS device and inode, Windows volume serial number and
  file index); when a later attempt finds it unreadable with the same signature, the file is not being rewritten and
  will not mend, so it gives 0 from then on (a readable parent sidecar clears the memory). Every other session's own
  counters are its counters. Then own `thinkingTokens` = `min(thinkingTokens, outputTokens)` of the own counters.
- **Tokens** of a call, from its shares of the own counters:

  | Field | Value |
  | --- | --- |
  | `input` | `inputTokens + cacheCreationTokens + cacheReadTokens` (droid's `inputTokens` excludes the cache: in the issue's sample cache reads exceed it fivefold) |
  | `cachedInput` | `cacheReadTokens` |
  | `cacheWriteInput` | `cacheCreationTokens` |
  | `output` | `outputTokens` (includes reasoning) |
  | `reasoning` | `thinkingTokens` (a breakdown of `outputTokens`, often estimated by droid) |
  | `cacheWrite1hInput` | 0 |

  So `total = input + output` counts cache reads and writes as input and reasoning inside output, like every source.

#### Allocation

Each call has two weights, taken from the bytes of the transcript:

- `wOut` = the length in bytes of its line (without the `\n`; a `\r` before it counts), at most 8 388 608: it follows
  what the call wrote (text, thinking, tool input).
- `wIn` = 65 536 + the number of bytes from the start of the latest `compaction_state` line before it (none: from the
  offset where reading started, 0 for a file read from the start) to the start of its own line, at most 8 388 608: it
  follows the context the call was sent — the conversation since the last summary, plus 64 KiB standing in for
  droid's system prompt and tool schemas, which the transcript does not hold.

*Allocating* a vector `D` of the five counters to calls `c_1 … c_n` (in file order): for each field — `inputTokens`,
`cacheCreationTokens` and `cacheReadTokens` by `wIn`, `outputTokens` and `thinkingTokens` by `wOut` — with
`W = Σ w_i`, call `i` gets `⌊D_f · w_i / W⌋`, and the units left over go one each to the calls with the largest
remainders `D_f · w_i mod W`, ties to the earlier call (largest-remainder rounding in exact integers: `D_f ≤ 10^12`
and `w_i ≤ 2^23`, so every product fits in 64 bits).

**State** per session: `H`, the own counters already accounted (a high-water mark, all 0 at first), `P`, growth not
yet allocated (0), and the open calls.

**Read cycle.** Whenever a session is read — its startup read, appended transcript lines, a changed sidecar — the parser
(1) feeds the new transcript lines; (2) reads the sidecar when it is new, its size, modification time or identity
changed, or its last read found it unreadable or the own counters unknown, and when it has counters and the own counters
are known adds `max(0, own_f − H_f)` to `P_f` and sets `H_f = max(H_f, own_f)`, for each field; (3) when `P` is not zero
and calls are open, allocates `P` to the open calls, emits them, and sets `P = 0` (no call is open any more).

- One call per rewrite: the call gets exactly its own tokens, whichever of the two files droid writes first (a rewrite
  read before its call's line waits in `P`). Calls that share a rewrite (a late read, a sidecar written once per turn)
  split it by their weights.
- Growth while no call is open (a session title, a compaction summary, a retry) waits in `P` for the next call.
- Lower counters (a restored `.bak`, a recount) add nothing: `H` keeps the highest value, so growth counts again only
  above it. A sidecar without counters (missing, unreadable, droid before 0.123) or with unknown own counters adds
  nothing. A new session is a new file with its own state.
- A transcript that shrinks or changes identity resets the session (section 5): `H`, `P` and the open calls start
  over, and its lines are read again (the same keys update their responses, 4.4).

**Startup and history.** A session read from the start (at startup within the window of section 5, when discovered while
running, and in the history analysis) feeds its whole transcript before its first sidecar read, so its own counters are
allocated over all its calls at once — the *history rule*. A session whose transcript starts at its end (older than the
startup window) has no open calls and takes `H` from its sidecar at that moment, without adding to `P` (no sidecar or no
counters: `H` stays 0): only later growth counts. When the sidecar is unreadable or its own counters are unknown at that
moment, `H` is taken the same way at the first later read cycle that reads it with known own counters (or finds no
sidecar, or one without counters). In the history analysis a session whose own counters are unknown contributes nothing
to that analysis and its result is not stored (its stored contributions and identity stay, section 8), so the next
analysis tries again; the remembered parent signature carries over to that analysis (in memory: a relaunch starts
without it). After the history rule the history analysis (8) emits what is left in `P` (own counters but no call, for
example every call failed before writing a message) as one response with the key `"droid:" + session id + ":session"`,
`startMs = null`, `endMs = lastLineMs` (nothing when `lastLineMs` is null), the session model and `P`'s tokens; the live
parser keeps such growth in `P`.

**Live and history.** Both count the same calls (keys, times, models, effort) and, once `P` is empty and the counters
never went down, the same total per session. They can differ in how a session's tokens are split between its calls:
live gives each rewrite's growth to the calls it covers, history spreads the final counters by weight. So per-model
rows (a session that switched models), price tiers (chosen by each response's input), a day's measured speed, and the
day split of a session that Agent Speed watched across midnight can differ between the dashboard and the history row of
the same day (9.6) until the next launch seeds the session by the history rule.

#### Agents and phase

- One agent per transcript; agent id = its absolute path.
- Sub-agents: droid runs Task-tool workers as sessions of their own in the same folder, with `callingSessionId` (and
  `callingToolUseId`) in their `session_start`; their usage is in their own sidecar and in the parent's
  `inclusiveTokenUsage`, which is not read. Parent: 6.7. Forks and successors (`parent`) are independent root agents
  whose inherited counters are removed above.
- The phase follows the table: a call is in flight from the user line or summary that preceded it, `tools` lasts from
  a call that asked for tools until their results are written, and `idle` follows a call without tools and a turn
  outcome. The sidecar never changes the phase.
- Effort and speed (EXECUTION-MODES): each call's `reasoningEffort`, and a tier from exact `modelId`s of Factory's
  catalog. The session's `settings.json` keeps its `reasoningEffort` unread, like `~/.factory/settings.json`.
- Actions (6.10: work signals, the performance score) come from its tool calls, which the transcript records in Anthropic's shape
  (`tool_use` blocks in assistant messages, `tool_result` blocks in the next user message); a Task worker's
  `callingToolUseId` is the parent's `Task` call.
- Settings (DESIGN 5) count today's main sessions: session files whose `lastLineMs` is today and whose session is not a
  sub-agent.

#### Reading

- Startup order and window (section 5) use the newer of the transcript's and the sidecar's modification times, as 5.4
  does for a database and its WAL.
- Change detection: the file watcher, the 1-second fallback and rediscovery also check each tracked session's sidecar;
  a sidecar change starts a read cycle. The sidecar is never tailed: each read takes the whole file.

#### Known approximations

- Per-call tokens are exact only when a sidecar rewrite covers one call; otherwise, and always in history, they are
  estimated by weights (bytes, not tokens). Session totals, request counts, call times, models and efforts are not
  affected.
- When droid rewrites the sidecar is not documented. If it does so only when a turn ends, the turn's calls get their
  tokens together at its end: their measured speeds are weighted estimates, and those that ended more than 120 s
  earlier are not reported (11.4) and raise no `responseCompleted` (6.4); in-flight estimates (6.3) cover the turn
  meanwhile.
- Usage without a call message (session titles, compaction summaries, retries, which droid counts since 0.247) is added
  to the next call; after a session's last call it counts in history only.
- Inherited counters were recorded once (a droid 0.226 `/compress` successor); that forks and `/handoff` successors
  inherit the same way is assumed. Since droid 0.196 the user stays in the original session after a fork, so a parent
  that keeps working lowers its fork's own counters by its later usage (at least to 0); a parent whose files were
  deleted is not subtracted, so its inherited part counts twice.
- `inputTokens` without cache reads is verified on recordings with the user's own OpenAI-compatible key and on the
  issue's sample, not on Factory-routed models; that `outputTokens` includes reasoning follows one reader's analysis of
  droid's provider adapters. Factory changed what the counters count (0.168: successful turns only; 0.247: every
  billed attempt); they are used as written.
- Factory credits are not used; cost is API-equivalent (9) by the model each call names.
- A fork's copies of its parent's messages are removed by deduplication only when the parent is read first (startup
  order); otherwise the fork owns them at the parent's times and the parent loses them: totals stay right, the day
  split moves.
- Derived from the issue, Factory's documentation and changelog, and public recordings and code of third-party readers
  (evidence in `spec/research/droid.md`); not yet verified against a running droid. Verification target (by hand): for
  a session watched live, the sums of its responses' fields equal its sidecar's own counters, and each response's
  `endMs − startMs` equals the gap between its assistant message and the user line before it.

### 4.17 Devin

Devin is Cognition's coding agent (closed source). Its CLI `devin` — interactive, `devin -p`, and `devin acp`, the ACP
server that Devin Desktop and other clients start for a local agent — keeps every session in one SQLite database,
whose rows record each model call with its usage, total time and time to first token. The source `devin` reads that
database: measured speed per call. Only usage metadata is read, never message content, titles, credentials or logs.
Evidence: `spec/research/devin.md` (public readers and Devin's documentation; no real data on the project's machines);
fixtures: `spec/tools/devin_fixtures.py` (`spec/fixtures/devin`, `spec/fixtures/devin-expected.json`, checked by
`spec/tools/devin_reference.py`). Not read: Devin Desktop's own files (its `acp-events` logs have no times and no model,
whether their counts are per call or cumulative is unsettled, and only titles could tie them to CLI sessions;
`spec/research/devin.md`) — a Desktop session run with the local agent is a CLI session and counts here, Desktop's
default cloud agent writes nothing locally; cloud Devin sessions; the air-gapped build (`cli-federal`);
`transcripts/<id>.json` (the same calls again); credits and ACUs.

#### Roots and discovery

- **Automatic entry** (section 2): one root, the CLI database: `$CHISEL_SESSION_DB` when it is not empty (the CLI's own
  override, a file; reported by a third-party reader, not by Devin's documentation); else on macOS and Linux
  `$XDG_DATA_HOME/devin/cli/sessions.db` when `XDG_DATA_HOME` is not empty, else `~/.local/share/devin/cli/sessions.db`
  (the CLI keeps the XDG layout on macOS too); on Windows `%APPDATA%\devin\cli\sessions.db` (the CLI reads no `XDG_*`
  variable there).
- **User location**: a folder. Its database is `<folder>/sessions.db`, else `<folder>/cli/sessions.db` (a CLI folder or
  a `devin` data folder), the first that exists, looked up again at every rediscovery.
- **Database**: a regular file, never a symbolic link. Two roots naming the same file (resolved) are one database; a
  session id that an earlier database of the list has is skipped in a later one (2.1 *Databases*).
- **Detected**: a database exists.

#### Opening and rows

- **Opening**: read-only with the WAL and immutable safeguards of 4.5, every read one short transaction; it never
  creates `-wal` or `-shm` and never writes. Required: `sessions(id, working_directory, model)` and
  `message_nodes(row_id, session_id, chat_message, created_at)`. A database without them is unsupported (warning
  `unsupportedFormat`) and contributes nothing.
- **Rows** of `message_nodes`, in `row_id` order; rows of a session the `sessions` table does not list are not read. A
  row's time is `created_at` (Unix seconds; an integer or a finite real) × 1000, truncated (3.6). `chat_message` is
  text of at most 32 MiB that is a JSON object (3.6); a row that breaks either, or has no such time, is malformed (it
  still counts toward `lastLineMs` when it has a time). Of the object only `role`, `tool_calls` and `metadata` with
  `metrics`, `request_id`, `generation_model` and `finish_reason` are read.

#### Calls

An assistant row (`role == "assistant"`) whose `metadata.metrics` is an object is one model call. Devin stores most
calls twice (two rows with the same `request_id` and identical usage), so the key is
`"devin:" + session id + ":request:" + request id` when `metadata.request_id` is a string that is not blank (trimmed),
else `"devin:" + session id + ":row:" + row_id`. The same key again in the same database updates the response (4.4)
and counts no request; a key another database owns is ignored (3.4).

- Tokens (token values of 3.2): `input = input_tokens + cache_read_tokens + cache_creation_tokens` (Devin's
  `input_tokens` excludes the cache), `cachedInput = cache_read_tokens`, `cacheWriteInput = cache_creation_tokens`,
  `output = output_tokens`, `reasoning = 0`, `cacheWrite1hInput = 0`. A call whose `input` and `output` are both 0
  emits nothing.
- `endMs` = the row's time (written when the call ends; one-second resolution). `startMs = endMs − total_time_ms`
  (saturating) when `metrics.total_time_ms` is a finite number whose truncated value (3.6) is above 0, else null: the
  call's whole request time, time to first token included (3.3). `firstMs = startMs + ttft_ms` when `startMs` is set
  and the truncated `metrics.ttft_ms` is above 0 and at most the truncated `total_time_ms`, else null.
- `model` = `metadata.generation_model` when it is a string that is not blank (trimmed), else the session model:
  `sessions.model` trimmed, unless it is blank or `adaptive` (ASCII case-insensitive; a routing mode, not a model).
  `provider` null, `final` true, one request.

#### Agents and phase

- One agent per session with a row read; agent id `<database path>#<session id>`. `project` = the last path component
  of `sessions.working_directory` (split on `/` and `\`), else the session id (never the database's folder);
  `cwdPath` = `working_directory`; `model` = the latest call's model, else the session model; `lastLineMs` = the
  latest row time; no sub-agents (the database names no parent). Hidden (deleted) sessions are read like the others:
  their calls happened.
- **Phase**, from the row's time: a row with `role` `user` or `tool` (the prompt or tool results: the next request
  follows) → `generating` (`inFlightStartMs` = its time); an assistant row → `tools` when its `tool_calls` is a
  non-empty array or `metadata.finish_reason == "tool_calls"`, else `idle`. A row whose time is earlier than the time
  of the row that last set the phase changes nothing (a stored copy never moves it back); other roles only
  `lastLineMs`.
- Settings (DESIGN 5) count today's sessions: sessions with a row today.

#### Reading

Startup reads, per database, the rows of the startup window (5): from the highest `row_id` down while the rows' times
are not earlier than `todayStartMs − 15 min` (a row without a time neither ends the read nor is left out: it is read
and counts as malformed, as in the history; the first older row ends the read;
rows are written in time order), then processes them in `row_id` order. While running, a change of the database or its
`-wal` (watcher, the 1-second fallback, rediscovery) reads the rows above the highest `row_id` seen and the `sessions`
table. A database that is replaced (another identity) or shrinks is read again like at startup; its keys update their
responses. A row changed in place or deleted is not noticed until then.

#### History

The analysis (8) reads every row of every database with the same rules, databases in list order. Each database owns
its calls' keys. Contributions are kept per session (key `<database path>#<session id>`; identity: its row count, its
highest `row_id` and its session model); a session whose identity changed is read again, an unchanged one is not read.
Adding the source needs no analysis version (section 8).

#### Effort, actions, traffic

- Effort and speed: none (EXECUTION-MODES). Thinking levels are not stored with the calls; `swe-1-6-fast` and
  `…-max` are model names; `agent_mode` is a permission mode.
- Actions (6.10): none. Rows hold tool calls, but their results' rows are not identified with confidence.
- Traffic (10.5): the `devin` executable.

#### Known approximations

- Call times have one-second resolution: a call's position is uncertain by up to a second, its duration is exact.
- The startup window assumes `created_at` grows with `row_id`; rows written out of time order near the window's start
  can be missed at startup (history reads every row).
- Sub-agent sessions, if Devin stores them as sessions of their own, are root agents.
- Usage that only Devin Desktop records (another agent than the local CLI) is not counted.
- Derived from Devin's documentation and public third-party readers, some of them checked against their authors' real
  databases (`spec/research/devin.md`); not verified against a running Devin. Verification target (by hand): for one
  session, the sums of its responses equal the request-deduplicated sums of its rows' `metrics`.

### 4.18 Qoder IDE

Qoder IDE is Alibaba's agentic editor (a VS Code fork, closed source). Its agent runs in a bundled core executable that
keeps every chat in one SQLite database; the assistant row of each model call holds the usage Qoder's server
reported. The source `qoder` reads that database. Only usage metadata is read, never message content (Qoder stores it
encrypted), titles, credentials or logs. Evidence: `spec/research/qoder.md` (static analysis of Qoder IDE 1.39.2 and a
signed-in run); fixtures: `spec/tools/qoder_fixtures.py` (`spec/fixtures/qoder`, `spec/fixtures/qoder-expected.json`,
checked by `spec/tools/qoder_reference.py`). Not read: `state.vscdb`, the hook transcripts, the core's log, the
per-turn records' content, credits (Qoder's server keeps them).

#### Roots and discovery

- **Automatic entry** (section 2): one database per edition folder that exists, in this order: `<data>/Qoder` (the
  international edition, `nameShort` `Qoder`), then `<data>/QoderCN` (the China edition `Qoder CN IDE`, `nameShort`
  `QoderCN`), each
  `<folder>/SharedClientCache/cache/db/local.db`, with `<data>` = macOS `~/Library/Application Support`, Windows
  `%APPDATA%`, Linux `$XDG_CONFIG_HOME` when not empty, else `~/.config`. The IDE's own `VSCODE_PORTABLE` and
  `VSCODE_APPDATA` overrides are not seen by Agent Speed; such a folder is added as a user location.
- **User location**: a folder. Its database is the first that exists of `<folder>/local.db`,
  `<folder>/cache/db/local.db` (the `SharedClientCache` folder), `<folder>/SharedClientCache/cache/db/local.db` (the
  IDE's data folder), looked up again at every rediscovery.
- **Database**: a regular file, never a symbolic link. Two roots naming the same file (resolved) are one database; a
  session id that an earlier database of the list has is skipped in a later one (2.1 *Databases*).
- **Detected**: a database exists.

#### Opening and rows

- **Opening**: read-only with the WAL and immutable safeguards of 4.5 (the core keeps the database in WAL mode), every
  read one short transaction; it never creates `-wal` or `-shm` and never writes. Required:
  `chat_message(rowid, id, session_id, role, token_info, model_info, gmt_create)` and `chat_session(session_id,
  project_uri)`; `chat_message.request_id`, `chat_session.parent_session_id` and `chat_record(request_id, extra)` are
  read when present (older databases lack some of them). A database without the required columns is unsupported (warning `unsupportedFormat`) and
  contributes nothing.
- **Rows** of `chat_message`, in `rowid` order; rows of a session `chat_session` does not list are not read. A row's
  time is `gmt_create` (Unix milliseconds; an integer or a finite real, truncated, 3.6). `token_info`, `model_info`
  and `chat_record.extra` are text of at most 1 MiB that is a JSON object (3.6); a value that is not is treated as
  absent. A row without a time, or whose `role` is not a string, is malformed (it still counts toward `lastLineMs`
  when it has a time). Of the row nothing else is read.

#### Calls

An assistant row (`role == "assistant"`) whose `token_info` is a JSON object is one model call; one whose
`token_info` is absent or not such an object is no call (and not malformed). Key:
`"qoder:" + chat_message.id` (a UUID; trimmed, not blank, else `"qoder:" + session id + ":row:" + rowid`). The same key
again in the same database updates the response (4.4) and counts no request; a key another database owns is ignored
(3.4).

- Tokens (token values of 3.2): `input = prompt_tokens` (it already includes the cache read, OpenAI's way),
  `cachedInput = min(cached_tokens, input)`, `cacheWriteInput = 0`, `cacheWrite1hInput = 0`,
  `output = completion_tokens`, `reasoning = 0` (Qoder does not store it). A call whose `input` and `output` are both 0
  emits nothing.
- `endMs` = the row's time (written when the call's stream ended). `startMs` = the time of the session's previous row
  in `rowid` order (the prompt, a tool result or the previous call; it ended before this request was sent), read even
  when it lies before the startup window; null for a session's first row and when that previous row has no time. The interval therefore includes the time to
  first token and Qoder's own queueing and prompt building (3.3; Known approximations). `firstMs` null.
- `model` = `model_info.model_key` when it is a string that is not blank (trimmed): the model tier the user selected
  (`auto`, `lite`, `efficient`, `performance`, `ultimate`, …) or the key of a custom model. Tiers name no model; they
  are `unknown` entries of the price table (9.2), so their cost is unknown. `provider` null, `fast` false, `final`
  true, one request.

#### Agents and phase

- One agent per session with a row read; agent id `<database path>#<session id>`. `project` = the last path component
  of `chat_session.project_uri` (a path as it is, or a `file://` URI's path, percent-decoded, without the `/` before a
  drive letter: `file:///c%3A/work/app` → `c:/work/app`; split on `/` and `\`), else the session id; `cwdPath` = that
  path; `model` = the model of the latest call that has one; `lastLineMs` = the latest row time. A session whose
  `parent_session_id` is not blank is a sub-agent; its parent is `<database path>#<parent_session_id>` when that
  session is tracked.
- **Phase**, from the row's time: a `user` or `tool` row (the next request follows) → `generating`
  (`inFlightStartMs` = its time); an assistant row → `tools`, or `idle` when the row's request has finished: the
  `chat_record` row with the same `request_id` has `extra["ai-coding/turn-info"].finishedAt` (Unix ms, finite) not
  earlier than the row's time (the latest `finishedAt` when several records share the id). That record is read with the rows and again when it changes (5); its finish moves an
  agent whose latest row is that assistant row to `idle` at `finishedAt`. A row whose time is earlier than the time of
  the row that last set the phase changes nothing; other roles only `lastLineMs`.
- Settings (DESIGN 5) count today's sessions: sessions with a row today, sub-agent sessions included as children.

#### Reading

Startup reads, per database, the rows of the startup window (5): from the highest `rowid` down while the rows' times
are not earlier than `todayStartMs − 15 min` (a row without a time neither ends the read nor is left out: it is read
and counts as malformed, as for Devin; rows are written in time order), plus, for each session read, the time of its
row just below the window, the start of its first call there (that row is not processed otherwise), then processes
them in `rowid` order. While running, a change of
the database or its `-wal` (watcher, the 1-second fallback, rediscovery) reads the rows above the highest `rowid`
seen, the `chat_session` rows of sessions not yet known and the `chat_record` rows of the requests whose agents are
not `idle`. A database that is replaced (another identity) or shrinks is read again like at startup; its keys update
their responses. A row changed in place is not noticed until then: Qoder overwrites the latest call's `token_info`
with an estimate after a context compaction and in Quest mode, so the first value read is the one kept.

#### History

The analysis (8) reads every row of every database with the same rules, databases in list order. Each database owns
its calls' keys. Contributions are kept per session (key `<database path>#<session id>`; identity: its row count and
its highest `rowid`); a session whose identity changed is read again, an unchanged one is not read. A call whose
`token_info` Qoder later replaced with an estimate is counted with the estimate. Adding the source needs no analysis
version (section 8).

#### Effort, actions, traffic

- Effort and speed: none (EXECUTION-MODES). Rows name a model tier, no reasoning effort.
- Actions (6.10): none (the content that names tools is encrypted).
- Traffic (10.5): the IDE's agent core, the executable `Qoder` in the IDE's `resources/bin/<platform>` folder.

#### Known approximations

- A call's interval starts when the previous row was written, so it includes the time to first token, Qoder's
  queueing and prompt building; speeds read lower than the model's generation speed. The first call of a turn starts
  at the user's message, written before Qoder builds the prompt.
- Reasoning tokens are not stored. `completion_tokens` very likely includes them (481 for a 200-word answer in the
  research run), which this source cannot tell.
- Tiers name no model, so no cost; a custom model's key prices only when it is a model id the price table knows.
- A call Qoder later replaced with an estimate (compaction, Quest mode) keeps its first value while running and the
  estimate in the history.
- Verified with a signed-in run of Qoder IDE 1.39.2 on macOS (`spec/research/qoder.md`); the Windows and Linux paths
  follow VS Code's convention and were not run. Verification target (by hand): the completion tokens of a session's
  calls against Qoder's own usage display.

### 4.19 Qoder CLI

Qoder CLI (`qodercli`; the China edition's `qoderclicn`) writes Claude Code's transcript format (4.1) to its own
folder. Before it writes an assistant line, it removes the line's usage when the model is Qoder's own (billed in
credits): only calls of a custom model (bring-your-own-key) and calls made with `QODER_EXPOSE_TOKEN_USAGE=1` keep
their usage. Without usage a call adds activity and phase, but no tokens. Evidence: `spec/research/qoder.md` (static
analysis of Qoder CLI 1.1.86 and two signed-in runs); fixtures: `spec/tools/qoder_fixtures.py`
(`spec/fixtures/qoder-cli`). Every rule of 4.1 applies, with these differences:

- **Roots** (section 2): `<config>/projects` of each edition's config folder: `$QODER_CONFIG_DIR` when not empty, else
  `~/.qoder` (international); `$QODERCN_CONFIG_DIR` when not empty, else `~/.qoder-cn` (the China edition, whose
  variables have the prefix `QODERCN_`). A user location is a config folder or its `projects` folder, read as that
  `projects` folder. Discovery as Claude's (`*.jsonl`, depth 6). Sub-agents write
  `<project folder>/<session id>/subagents/agent-<id>.jsonl`, as Claude Code does. The Qoder desktop app (`com.qoder.app`,
  `com.qodercn.app`) runs the same engine and writes its conversations here too, with the same usage rule; it has no
  Qoder IDE database (4.18). The desktop app 0.6.6 (runtime 1.1.102) writes, for Qoder's own models, `usage` objects
  whose token fields are all 0 (issue #111).
- **Source**: every file is `qoderCli`; `entrypoint` (`cli`, …) is not used.
- **Sub-agents**: as 4.1 (`subagents` path component, or `"isSidechain": true`).
- **Lines**: Qoder writes no `api-request` lines; one would be *anything else*, like Qoder's own lines
  (`runtime-config`, `active-leaf`, `workspace-directories`, `last-prompt`), whose numeric `timestamp` is not a
  timestamp (3.1).
- **Assistant line**: `key = message.id`, else `uuid`, prefixed `"qodercli:"`. An assistant line without usage —
  no `message.usage` object, or one whose `input` and `output` (below) are both 0 (Qoder writes zeros when the usage
  carries billing fields) — creates no response, but claims its key for the file (3.4), so a copy in another file is
  ignored; it applies steps 5 and 6 (final, phase), sets the agent's `model` to `message.model`, and consumes the
  pending start (`pendingStartMs = null`, `preciseStart = false`), so the next call starts at its own prompt or tool
  result. The start it consumes stays with its key: the Qoder desktop app (0.5.13, runtime 1.1.86-hotfix.5.2) writes
  one call as several lines of the same `message.id` (its thinking, text and tool_use blocks), only the last with
  usage (issue #73), and the line of that key that creates the response takes the start the key's first line
  consumed (null when it had none); while the key is still without usage, step 6's `generating` uses that start as
  `inFlightStartMs`. A key's kept start is dropped once it creates its response. With usage, tokens are Claude's
  (3.2) except `input`: Qoder's `input_tokens` already includes the cache read
  for its own models (research run: 20 341 input with 20 096 cached), so `input = input_tokens` when
  `input_tokens ≥ cache_read_input_tokens + cache_creation_input_tokens`, else Claude's sum (a custom Anthropic
  provider's own accounting). `firstMs` null (each call is one line, written when it ends); `fast` false.
- **Replays**: step 6 always applies. The replay rule of 4.1 step 6 is Claude Code's: no Qoder CLI line was seen
  appended again, and a line without usage leaves no response to compare with.
- **Model**: `message.model`: the tier (`auto`, …), Qoder's own model key (`qmodel_latest`, the desktop app's; price
  table `unknown` by the prefixes `qmodel_` and `qfmodel_`), or the custom model id. Tiers and Qoder's keys are
  `unknown` entries (9.2).
- **Effort**: none (EXECUTION-MODES); `runtime-config.reasoningEffort` was null in every run and is not read.
- **Actions** (6.10): none. The lines carry `tool_use` and `tool_result` blocks, but Qoder's tool names were not
  observed beyond `Read` and `Bash`.
- **Traffic** (10.5): `name` in `qodercli`, `qoderclicn` (the native installers), or a script host whose arguments
  contain `/@qoder-ai/qodercli/` or `/@qodercn-ai/qoderclicn/` (npm).
- **Known approximations**: with Qoder's own models (the default) the source shows sessions, agents and phases but no
  tokens or speed unless the user runs the CLI with `QODER_EXPOSE_TOKEN_USAGE=1` (China edition:
  `QODERCN_EXPOSE_TOKEN_USAGE=1`); Settings says so (`settings.sources.qoderCliHint`). The desktop app's engine reads
  the variable from the app's own environment, which an app opened from the Dock or Finder takes from the system, not
  from a shell profile: macOS `launchctl setenv QODER_EXPOSE_TOKEN_USAGE 1` (until logout) before Qoder is opened,
  Windows a user environment variable; Settings says this too. Nothing else in Qoder's files times a call with its
  output: compaction lines carry only the compaction call's usage, and the app's own database keeps per-turn totals
  and credits. Reasoning tokens are not stored separately. Verified with the international CLI on macOS; the China
  edition's folder and variables are read from its bundle, whose usage rule is the same code; the desktop app 0.6.6
  from its code only (`spec/research/qoder.md`).

### 4.20 CodeBuddy Code

CodeBuddy Code is Tencent's terminal coding agent (npm `@tencent-ai/codebuddy-code`; commands `codebuddy`,
`codebuddy-code`, `cbc`; interactive, `-p`, ACP, its Web UI and SDK). It is the CLI that WorkBuddy embeds, run on its
own, and it writes WorkBuddy's transcript format (4.9) to its own config folder. Evidence: `spec/research/codebuddy.md`
(static analysis of CodeBuddy Code 2.184.0; **not yet verified with real signed-in sessions**); fixtures:
`spec/tools/workbuddy_fixtures.py` (`spec/fixtures/codebuddy`). Every rule of 4.9 applies, with these differences:

- **Root** (section 2): `<config>/projects`, with `<config>` = `$CODEBUDDY_CONFIG_DIR` when that variable is not blank
  (4.9 *Blank*; the value is used as it is, as the CLI does), else `~/.codebuddy`. A user location is a config folder or
  its `projects` folder, read as that `projects` folder. Discovery, layout and sub-agents are 4.9's (the CLI never
  writes `cloud/`; its stream-json logs `<slug>/<x>/stdio/*.jsonl`, written only with `CODEBUDDY_CODE_PERSIST_STDIO`,
  match neither shape). A customized (white-label) build that names another folder is not looked for.
- **Detected** when the root exists (the general rule of section 2, not WorkBuddy's data-folder rule): the CodeBuddy
  IDE and its plugins keep settings in `~/.codebuddy` without writing transcripts there. The session count is
  WorkBuddy's: the main session files (DESIGN 5).
- **Source**: every file is `codebuddyCode`.
- **Lines**: 4.9's. Interactive sessions also write `turn-metrics` (one per finished turn or background task:
  *anything else*). From CLI 2.184.0 every call's usage line carries its measured attempts (4.9 *Timing model*); older
  CLIs are timed by inference.
- **Effort** (EXECUTION-MODES): no session-current value (the CLI keeps a session's choice in memory and has no
  `workbuddy.db`); the configured value is `reasoningEffort` of `<config>/settings.json`, as WorkBuddy's. The routing
  facts of `fast-model` and its siblings are WorkBuddy's.
- **Models and cost**: 4.9's. The npm build's catalog is WorkBuddy AI's (`auto` by default, routing slots, DeepSeek,
  GPT, Gemini, GLM, Kimi, Hunyuan ids); the service replaces it at run time.
- **Actions** (6.10): none, as WorkBuddy.
- **Parents** (6.7): WorkBuddy's.
- **Traffic** (10.5): a script host whose arguments contain `/@tencent-ai/codebuddy-code/` (npm).
- **History** (8): per file, like WorkBuddy. Adding the source needs no analysis version of its own.
- **Known approximations**: derived from the code only; verify with `python3 spec/tools/reference.py --dump-today
  --codebuddy-code ~/.codebuddy` and the list in `spec/research/codebuddy.md`. Interactive sessions are deleted by the
  CLI after `cleanupPeriodDays` (default 30) without activity; the daily history keeps their aggregates (8). Agent
  Speed sees `CODEBUDDY_CONFIG_DIR` only when its own environment has it (an app started from the macOS Finder does
  not see shell variables); such a folder is added as a user location. When the variable names a WorkBuddy data
  folder, the same files are read by two sources: their calls count once, under the source that reads them first
  (3.4), their sessions twice. The CodeBuddy IDE and the IDE plugins are not read.

### 4.21 OpenBitFun

OpenBitFun is an open-source agent workspace: a desktop app (Tauri) and, on Linux, a command-line edition
(`openbitfun`, `openbitfun exec`), both running the same Rust runtime with the same folders. The runtime writes one
usage record per model request attempt to a daily ledger, and each session's turns with the timing of their model
rounds. The source `openbitfun` reads the ledger for tokens, and the session folders for timing, phase, project and
sub-agent links. Of the session documents only the fields named below are read; they also hold conversation text,
which is parsed with them and discarded at once. Never read: `config/app.json` (it holds API keys), `model_stats.json`,
the logs, snapshots and request traces. Evidence: `spec/research/openbitfun.md` (the source of v1.0.12, and the
command-line edition 1.0.12 run against a local mock server); fixtures: `spec/tools/openbitfun_fixtures.py`
(`spec/fixtures/openbitfun`, `spec/fixtures/openbitfun-expected.json`, checked by `spec/tools/openbitfun_reference.py`).

#### Roots

- **User data folder** `<U>`: `$OPENBITFUN_USER_ROOT` when not blank (4.9 *Blank*; used as it is), else
  `<config>/openbitfun` with `<config>` = macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux
  `$XDG_CONFIG_HOME` when it is an absolute path, else `~/.config`. Its **ledger** is the folder
  `<U>/data/token_usage/records`.
- **Home** `<H>`: `$OPENBITFUN_HOME` when not blank, else `~/.openbitfun`. Its **sessions** are the folders
  `<H>/projects/<key>/sessions/<session id>/` (exactly this depth; `<key>` is any folder name) that hold a regular
  `metadata.json`.
- **Automatic entry** (2.1): the ledger of `<U>` and the home `<H>`.
- **User location**: a folder, looked up again at every rediscovery. It is a ledger when `<folder>/data/token_usage/records`
  (the user data folder) or `<folder>/records` (its `token_usage` folder) is a folder, the first of the two that is; it
  is a home when `<folder>/projects` is a folder. One folder can be both, and one that is neither reads nothing.
- The source reads every ledger of its list, each once (resolved), in list order, and looks every session up in its
  homes in list order: the first home that has a session's folder has it.
- **Detected**: a ledger or a home exists. The session count (DESIGN 5) is the number of sessions, sub-agents not
  counted, with a response today.
- Agent Speed sees the two variables only when its own environment has them (an app started from the macOS Finder
  does not); such folders are added as user locations.

#### Ledger files

For a date key `D` (`YYYY-MM-DD`) a ledger has the *record file* `<ledger>/model-attempts/D.json` (OpenBitFun 1.0.7
and later) and the *projection* `<ledger>/D.json` (every version; OpenBitFun keeps it for older readers, with the same
records plus those that have no request context). `D` is the UTC date of the records' attempt start. Only names of
exactly this form are read (not the temporary `.<name>.….tmp` files, the `*.lock` files or `model_stats.json`); a file
must be regular and at most 64 MiB. A file is a JSON object whose `records` is an array; a file that is not, or that
does not parse (a write in progress on Windows), contributes nothing until it changes again. The elements of `records`
that are objects are the records, in array order; any other element is malformed. Malformed elements count per file
as last read (a file read again replaces its count).

A record's *context* is `token_details.openbitfunModelRequest` when it is an object with `version == 1` and a string
`attemptId` that is not blank. Fields read (nothing else):

| Field | Use |
| --- | --- |
| `session_id` (string, not blank, else the record is malformed) | the agent (below) |
| `turn_id`, context `roundId`, `attemptIndex` (integer ≥ 1) | the round's timing (below) |
| `input_tokens`, `cached_tokens`, `cache_write_tokens`, `output_tokens`, `token_details.reasoningTokenCount` | tokens |
| context `responseModel`, `requestedModel`, record `effective_model_name` | model |
| context `startedAt`, record `timestamp` | times (RFC 3339 text: 3.1) |
| context `outcome`, `usageKnown` | below |
| `is_subagent` | not read: the session's `metadata.json` decides (below) |

- **Key**: `"openbitfun:" + attemptId` with a context; without one (OpenBitFun 1.0.6 and earlier, and the image-analysis
  tool) `"openbitfun:" + session_id + "@" + timestamp`, the timestamp text as written (nanoseconds make it unique).
  A record without a context and without a string `timestamp`, or with a context whose `startedAt` and `timestamp`
  are both missing or not valid times, is malformed.
- **Order**: a ledger's files are read by date, the record file of a date before its projection. The same key again
  (the projection repeats the record file) is the same record: the first copy read is kept and later copies are skipped
  (3.4; within the source they never update a response). Records never change once written.
- **Tokens** (3.2): `input = input_tokens` (OpenBitFun's count includes cache reads and writes for every wire format),
  `cachedInput = min(cached_tokens, input)`, `cacheWriteInput = min(cache_write_tokens, input − cachedInput)`,
  `cacheWrite1hInput = 0`, `output = output_tokens`, `reasoning = min(token_details.reasoningTokenCount, output)`
  (OpenBitFun stores reasoning apart only for Gemini, already inside `output_tokens`). A record whose context has
  `usageKnown == false` (a failed or cancelled attempt that received no usage), or whose `input` and `output` are both
  0, emits nothing and is not malformed.
- **Model**: the first non-blank string (trimmed) of context `responseModel` (the provider's echo), context
  `requestedModel`, record `effective_model_name`; else null. `provider` null: the record names only the wire format
  and the user's own label for the model. `fast` false, `final` true, one request.

#### Timing

A record with a context has `startMs` = its context `startedAt` (OpenBitFun takes it right before it sends the
request; else `timestamp`, which has the same value), and these times:

- **Round**: the element of `modelRounds` whose `id` equals the context `roundId`, in the turn file (below) of the
  record's session whose `turnId` equals `turn_id`. The record is the round's *accepted attempt* when its
  `attemptIndex` equals the round's `attemptCount` (an integer): OpenBitFun times only that attempt. The round has
  *timing* when `ttftMs`, `firstVisibleOutputMs` and `streamDurationMs` are finite numbers (3.6), truncated, with
  `0 ≤ firstVisibleOutputMs ≤ ttftMs` and `streamDurationMs ≥ firstVisibleOutputMs`.
- **Exact**: the accepted attempt of a round with timing has `firstMs = startMs + ttftMs` (the first visible output)
  and `endMs = startMs + ttftMs − firstVisibleOutputMs + streamDurationMs` (the end of the stream: `ttftMs` runs from
  the request, the other two from the opening of the stream).
- **Usage time**: otherwise a record whose context `outcome` is `completed` and that the session's
  `metadata.json` `currentContextUsage` describes — `source == "model_request"`, `turnId == turn_id`,
  `inputTokens == input_tokens`, `outputTokens == output_tokens` (integers), and a finite `timestamp` (Unix ms,
  truncated) not earlier than `startMs` — has `endMs` = that `timestamp` (when OpenBitFun stored the attempt's usage, a
  few milliseconds after the stream ended) and `firstMs` null. The command-line edition writes a turn's rounds only when
  the turn ends; this is how its responses are timed while the turn runs.
- **Waiting**: otherwise a record whose `outcome` is `completed`, whose session's `lastTurn` (below) is the turn
  `turn_id` in status `inprogress`, and whose `startMs ≥ nowMs − 15 min` emits nothing yet; it is tried again whenever
  its session's files or its ledger change and at every rediscovery, until one of the rules above or the next applies.
  The analysis (8) has no waiting: it applies the next rule at once.
- **Untimed**: every other record — a failed or cancelled attempt that received usage and is not timed exactly (an
  accepted attempt that OpenBitFun recovered from a broken stream is), an attempt that is not its
  round's accepted one, a record whose session or round is not found (a session without a folder, a turn written by an
  older OpenBitFun without timing) — has `startMs` null and `endMs` = its context `startedAt` (the attempt's start;
  for a record without a context, `timestamp`, written when that response ended). It counts in totals, never in speed.
- **Updates** (4.4): when a record that was emitted untimed or with its usage time gets exact timing later (the
  command-line edition at the end of the turn; the desktop app about half a second after the record), its response is
  emitted again with the same key and replaces the stored one. A record emitted with exact timing is final.
- **Settled**: a record is never tried again, and a reader may keep only its key, once it is emitted with exact timing,
  or emitted untimed or with its usage time while it has no context, its session has no folder or its turn (the
  session's `lastTurn`) is no longer `inprogress` (OpenBitFun writes a finished turn's rounds once), or once its `endMs`
  is before `todayStartMs − 15 min` of the current day.
- The interval rules of 3.3 then apply (15 minutes at most; 500 ms minimum). The speed therefore covers the accepted
  attempt from its request to the end of its stream, first-token latency included; failed attempts and back-off before
  it are not part of it.

#### Sessions

- **Folders**: below a ledger or home, no symbolic link is followed: `model-attempts`, `projects`, `<key>`,
  `sessions`, the session folder and `turns` must be folders, not links (METRICS 2); the ledger or home itself may be
  one (2.1).
- **Session folder** (*Roots*): its `metadata.json` (regular, at most 16 MiB) is read for `sessionId` (it must equal the
  folder name, else the folder is no session), `sessionKind`, `relationship.kind`, `relationship.parentSessionId`,
  `workspacePath`, `lastActiveAt`, `lastFinishedAt`, `lastTurn` (`turnId`, `turnIndex`, `status`, `endTime`) and
  `currentContextUsage` (above); times are Unix ms (finite, truncated). Its turns are the regular files
  `turns/turn-<n>.json`, `<n>` decimal digits (at least four, zero-padded), at most 64 MiB each, read for `turnId`,
  `status`, `startTime`, `endTime` and, of each `modelRounds` element, `id`, `status`, `startTime`, `endTime`,
  `attemptCount` and the three timing fields. A document that does not parse is treated as absent until it changes
  (Windows can show a file OpenBitFun is overwriting in place); a folder whose `metadata.json` does not parse stays a
  session, without metadata fields, so its agent id does not change: only a parsed document whose `sessionId` is
  missing or other than the folder name makes a folder no session. Two folders of one home with the same session id (under two `<key>` folders): the
  first `<key>` in ordinal order has it.
- **Finding a turn**: the turn file with `turnId` equal to the one looked for, searched from the highest `<n>` down;
  the `<n>` of a turn id found is remembered while the file keeps its size and modification time.
- **Tracked**: a session folder is tracked when one of its records is read, or when its `metadata.json` is modified at
  `todayStartMs − 15 min` or later (startup) or changes while running (watcher, the 1-second fallback, rediscovery);
  a change of its turn files alone does not track a session.
- **Agent**: one per tracked session folder, with the folder's path as agent id; the records of a session id no home
  has a folder for (sessions OpenBitFun keeps no folder for: temporary conversations, short-lived children, deleted
  sessions) make one agent per ledger and session id, agent id `<ledger path>#<session id>`. `project` = the last
  path component of `workspacePath` (split on `/` and `\`), `cwdPath` = `workspacePath`; else the session id.
  `model` = the model of the latest response emitted that names one (emission order).
  A session whose `sessionKind` or `relationship.kind` is `subagent` is a sub-agent; its parent is the agent of
  `relationship.parentSessionId` when that session is tracked (6.7).
- **Phase**, from `lastTurn` (the turn file of `lastTurn.turnId` for its rounds):
  - status `inprogress` and the turn's last round has status `streaming` or `pending` → `generating` from that round's
    `startTime` (the desktop app writes a round when it starts);
  - status `inprogress` and a last round with another status → `tools` from that round's `endTime`;
  - status `inprogress` without rounds (the command-line edition writes them at the turn's end), or without a readable
    turn file → `generating` from the later of the turn's `startTime` and the `timestamp` of a `currentContextUsage`
    whose `turnId` is this turn's (the last request ended then; tools and the next request are not told apart);
  - any other status → `idle` from `lastTurn.endTime`, else `lastFinishedAt`.
  A phase without a time takes `lastActiveAt`. `lastLineMs` = the latest of the phase's time, `lastActiveAt` and the
  agent's response `endMs`; so a turn the process left behind (killed: it stays `inprogress` for good) becomes `idle`
  by the 300-second staleness rule (6.7).

#### Reading

Startup reads every ledger file modified at `todayStartMs − 15 min` or later (5), whole, ledgers in list order, then
the session folders tracked by then; it processes the records as above, emitting those whose `endMs` is
`todayStartMs − 15 min` or later. A ledger file modified earlier is not read then; when it changes later, it is read
with the window of the day it is read then (`todayStartMs − 15 min`). A ledger or home that appears while running (a
folder created, a location added) is read as at startup with the current day's window: its ledger files modified in
the window are read, older ones only when they change, and its session folders are tracked by the startup rule. While running, a change of a ledger file (it is always rewritten whole) reads it again
and processes the records not seen before; every rediscovery tries the waiting records again; a change of a tracked session's `metadata.json` or `turns` folder reads its
metadata again and the turn files its phase and its untimed, usage-timed and waiting records need, which may time them
(*Updates*). Files are opened read-only, sharing read, write and delete (on Windows: OpenBitFun replaces files by
rename and loses a record when a reader blocks it), read whole and closed at once; `*.lock` files are never opened.

#### History

The analysis (8) reads every ledger file of every ledger with the same rules (no waiting). Contributions are kept per
ledger and date `D` (key `<ledger path>#<D>`), the record file and projection together; identity: the size and
modification time of both files and of the `metadata.json` of every session folder the date's records name (that file
changes whenever a turn file does). A date whose identity changed is read again with every turn file it needs; the
keys of a ledger date own their responses like a file's (3.4). A local day overlaps two UTC dates (east of UTC the
second begins during the day), so the contributions keep each day's agent ids: a day's `agents` counts every agent
once across a ledger's dates (distinct agent ids, as section 8 defines them), never once per date. Adding the source
needs no analysis version.

#### Effort, actions, traffic

- Effort and speed (EXECUTION-MODES): none. Records name no reasoning effort; the model settings live in
  `config/app.json`, which is never read.
- Actions (6.10): none (tool calls exist only inside conversation content).
- Traffic (10.5): the command-line edition `openbitfun` and the desktop app's own executable `openbitfun-desktop`
  (macOS `OpenBitFun.app/Contents/MacOS/openbitfun-desktop`, bundle id `com.openbitfun.desktop`), whose process runs
  the agent runtime and makes the model calls.

#### Known approximations

- A response is one attempt. The accepted attempt is timed exactly; a retried round's failed attempts count their
  usage (rarely any) in totals only.
- The command-line edition shows `generating` for a whole turn (tool runs included) and times a response by its
  usage time, a few milliseconds late, until the turn ends; one whose `currentContextUsage` was overwritten by the next
  request before Agent Speed read it waits until then.
- OpenBitFun stores no reasoning count for OpenAI-format and Responses providers (their output counts include it).
- The session-title request and OpenBitFun's other helper calls are not in the ledger and are not counted.
- Ledger dates are UTC; an attempt that starts before midnight UTC is in the earlier file, and the startup window may
  read one file more than the local day needs.
- The desktop app and the macOS and Windows folders are read from the source; only the command-line edition on Linux
  was run (`spec/research/openbitfun.md`). The Windows desktop executable is assumed to keep the macOS name.
  Verification target (by hand): the output tokens of a session's records against OpenBitFun's own usage view.

### 4.22 Command Code

Command Code (commandcode.ai) is a terminal coding agent: npm `command-code`, commands `cmd`, `cmdc` (its Windows
name), `command-code` and `commandcode`; interactive, `-p`, `cmd acp` for editors, and a VS Code extension that runs
the same agent inside the editor. Since 1.0.0 every session is one JSONL file, a tree of typed entries (format version
3) whose assistant entries carry the usage of their model call. Evidence: `spec/research/commandcode.md` (static
analysis of 1.96.1, with 1.0.0 and 0.52.5 for the eras; **not yet verified with real sessions**); fixtures:
`spec/tools/commandcode_fixtures.py` (`spec/fixtures/commandcode`).

#### Format eras

| Versions | Transcript | Effect on these rules |
| --- | --- | --- |
| ≤ 0.52.5 (before 2026-07-22) | format 1/2: flat lines `{id, timestamp, sessionId, parentId, role, content, gitBranch, metadata}`, no header, no usage | contributes nothing; Command Code migrates such a file to format 3 when it opens it (*Deduplication and copied history*) |
| 1.0.0+ | format 3: a `session` header and entries with `usage`, `model`, `effort` on assistant entries | these rules |
| later 1.x (not pinned) | `usage.cacheWriteTokens1h` | `cacheWrite1hInput` |

#### Roots and discovery

- Root (section 2): `<home>/.commandcode/projects`, `<home>` = `$HOME` when it is not blank (4.9 *Blank*), on every
  platform, else `~` (Command Code takes `HOME ?? USERPROFILE`; nothing else moves the folder). A user location is a
  config folder (`.commandcode`) or its `projects` folder, read as that `projects` folder.
- Layout: `<root>/<folder>/<session id>.jsonl`, one folder per working directory (`<folder>` is a lossy slug of it:
  lower case, other characters `-`; the working directory comes from the header instead) and one file per session
  (the id is a UUID).
- Discovery: regular files (never symlinks) exactly one level below the root, `<root>/<folder>/<name>`, where
  `<folder>` does not start with `.` and `<name>` ends in `.jsonl` with no other `.` in it. Nothing else is a
  transcript: the sidecars `<id>.checkpoints.jsonl`, `<id>.prompts.jsonl`, `<id>.meta.json`, `<id>.share.json`,
  `<id>.scheduled-tasks.json`, `<id>.v2.bak`, the rewrite temps `<id>.jsonl.<pid>.tmp`, `<folder>/mcp.json`, and
  everything outside `projects` (`history.jsonl`, `sessions/hooks-audit*.jsonl`, `auth.json`, `config.json`,
  `providers.json`, `settings.json`, `file-history/`), which is never opened.
- Detected when the root exists. The session count (DESIGN 5) is the number of session files: every file is a main
  session (forks and clones are sessions of their own).
- Writes: nothing is written before a session's first response; then the header and every entry so far are written
  at once, and every later entry is one appended line. Forks and clones write a new file. A pre-1.0 file is replaced
  through a temp file renamed over it when Command Code opens it (section 5 resets the file).
- Agent Speed sees `HOME` only as its own environment has it. On Windows, a shell that sets another `HOME` (MSYS2,
  Cygwin) makes Command Code write under that folder; it is added as a user location.

#### Record classification

Every line is one JSON object, classified by `type`:

1. `session` — the header. Only the first one counts; later headers are ignored entirely. When its `version` is not
   the number 3, the file contributes nothing (no project, response, phase or `lastLineMs`): Command Code refuses a
   newer format, and its layout is not guessed. A file without a header (format 1/2) therefore contributes nothing.
2. `message` — by `message.role`: `user` or `assistant`; any other role only updates `lastLineMs`.
3. `effort_change`, `model_change` — the effort context (EXECUTION-MODES) and `lastLineMs`.
4. anything else (`compaction`, `branch_summary`, `custom`, `custom_message`, `label`, `session_info`, …) — only
   `lastLineMs`.

Lines before the header are ignored. Entries without a string `id` or without a parseable `timestamp` (3.1) are
ignored entirely. When reading a file starts at an offset greater than 0 (section 5), its header is read first: the
file's first line, when it is of type `session`.

#### Timing model

- Command Code appends a round's entries together **after the round's tools ran**: the prompt (in a run's first
  round), the response, one entry with all the round's tool results, and steering messages typed meanwhile. Each entry's
  `timestamp` is the moment it was appended. Nothing is written while a request is in flight.
- An assistant message's `meta.createdAt` (Unix ms) is taken right after its stream ended, before its tools run: it is
  the response's end.
- A request starts right after its input: a prompt's or steering message's `meta.createdAt` (taken when the run
  starts, or when the message is drained into it), or, in the rounds after tools, the moment the previous round was
  appended, which is the `timestamp` of its tool-result entry; the next request is sent a few milliseconds later.
  Tool-result entries have no `createdAt`.
- The interval therefore includes preparing the request (settings reload, system prompt), time to first token and the
  retries inside one request with their back-off; it excludes the tools.

State: `headerMs` (nullable), `pendingStartMs` (nullable), `phase` (starts `idle`), the effort context.

| Record | Action |
| --- | --- |
| header | `headerMs` = its `timestamp`; `project` and `cwdPath` from `cwd`; the header `timestamp` counts for `lastLineMs` |
| any entry whose `timestamp` is earlier than `headerMs - 2000` | copied history (forks, clones): ignore completely |
| `message` / `user` whose `message.content` has a block of type `tool_result` | `pendingStartMs = ts`; phase `generating`, `inFlightStartMs = ts` |
| other `message` / `user` | `pendingStartMs` = `message.meta.createdAt` truncated when it is a finite number > 0, else null. Without such a `createdAt` (the `Error: …` note Command Code appends when a run fails) the phase becomes `idle`; otherwise it does not change: a prompt is written only together with its response, and a steering message follows the tool results while the next request runs |
| `message` / `assistant` | response (below) |
| `effort_change`, `model_change` | the effort context (EXECUTION-MODES) |
| anything else | only `lastLineMs` |

`message` / `assistant` (`m` = `message`):

1. `key = "commandcode:" + id + ":" + <entry timestamp ms>` (decimal). If the key was first seen in another file,
   ignore the entry: no response, no phase change, `pendingStartMs` unchanged (it still counts for `lastLineMs`). A
   repeat in the same file is an update (4.4).
2. `startMs = pendingStartMs`, then `pendingStartMs = null`.
3. When the entry's `usage` is an object and one of `inputTokens`, `outputTokens`, `cacheReadTokens`,
   `cacheWriteTokens` is > 0, emit a response: `startMs`, `endMs` = `m.meta.createdAt` truncated when it is a finite
   number > 0, else the entry `timestamp`; `final = true`; `model` = the entry's `model` when it is a non-empty
   string, else null; tokens below. An entry without `usage`, or with all four at 0 (the provider reported nothing),
   produces no response.
4. Phase, also when step 3 emitted nothing: `tools` when `m.content` has a block of type `tool_use`, else `idle`;
   `inFlightStartMs = null`.

Command Code writes no stop reason: an interrupted or failed request writes no assistant entry at all (*Known
approximations*), and `tool_use` blocks in a written message are always run.

#### Tokens

| Field | Value |
| --- | --- |
| `input` | `max(usage.inputTokens, usage.cacheReadTokens + usage.cacheWriteTokens)` |
| `cachedInput` | `usage.cacheReadTokens` |
| `cacheWriteInput` | `usage.cacheWriteTokens` |
| `cacheWrite1hInput` | `min(usage.cacheWriteTokens1h, usage.cacheWriteTokens)` (absent → 0) |
| `output` | `usage.outputTokens` |
| `reasoning` | 0 |

`inputTokens` is the request's whole input, cache reads and writes included: it is the AI SDK's
`totalUsage.inputTokens`, and Command Code's own cost estimate charges `inputTokens − cacheReadTokens −
cacheWriteTokens` at the input price (1.96.1; 1.0.0 charged all of `inputTokens` plus the cache parts, counting cached
tokens twice, which made a third-party reader conclude the opposite). The `max` keeps a provider that reports less
from leaving `input` below its cache parts, as Command Code's own estimate clamps the uncached part at 0.
`outputTokens` includes reasoning, which Command Code never records apart. `usage.costUsd` (the CLI's estimate) is not
used: cost follows section 9.

#### Metadata

- `project` = basename of the header `cwd` (split on `/` and `\`); `cwdPath` = the header `cwd`; both null before the
  header is read.
- `model` = the `model` of the latest response in this file that has one.
- `isSubagent` = false: Command Code writes no sub-agent transcripts (*Known approximations*).
- `lastLineMs` = the latest parseable `timestamp` of the header and of every entry that is not copied history,
  including entries ignored by deduplication and entries without usage.
- `provider` (3.2) is null. Model ids are Command Code's catalog ids (`claude-sonnet-4-6`, `gpt-5.5`,
  `deepseek/deepseek-v4-flash`, `MiniMaxAI/MiniMax-M3-Free`) or `<provider id>/<model>` for the user's own providers;
  9.2's route step takes the part after the last `/`.

#### Deduplication and copied history

- The key combines the entry `id` with the entry `timestamp`; copies keep both (only `parentId` is relinked).
- `/fork`, `/clone` and `--fork-session` write a new file with a fresh header (the current time, `parentSession` = the
  source's path) and the copied entries with their original timestamps, so the copied-history rule removes them even
  when the source file is gone. A copy made within 2 seconds of its last turn keeps those entries: their responses are
  removed by the dedupe set only (3.4), and their other entries still set `pendingStartMs` and `lastLineMs`.
- `/rewind` and `/tree` move the session's leaf in memory: the abandoned branch stays in the file and keeps its usage.
  Its requests ran, so they count once; the tree (`parentId`) is not followed.
- Resume appends to the same file. Migrating a pre-1.0 file rewrites it (section 5 resets the file); the migrated
  entries have no usage.

#### Agents, actions, history

- Each file is one agent and a main session; parents (6.7): none.
- Actions (6.10): `tool_use` blocks of assistant entries and `tool_result` blocks of user entries. A call's time is its
  response's end (`m.meta.createdAt`, else the entry `timestamp`), since the entry is written after its tools ran;
  `failed` is unknown.
- Effort and speed (EXECUTION-MODES): the effort of each call; no speed.
- Traffic (10.5): a script host running the npm package's `dist/` (`/node_modules/command-code/dist/`).
- History (8): per file, like Pi. Adding the source needs no analysis version.

#### Known approximations

- A round is written only after its tools ran. Its response therefore reaches the engine late, with its true interval:
  it counts in totals, history and the agent's recent speed, while the live rate may have passed it. After a
  tool-result entry the phase stays `generating` until the next round is written, through that round's request and its
  tools; `tools` shows only between the two lines of one write.
- The first request of every run is invisible while in flight (its prompt is written with its response), as is a new
  session, whose file appears with its first round, and a round that follows a response without tools (a message
  queued meanwhile, a stop hook asking to go on): the phase shows `idle` until that round is written.
- `startMs` is the input's time, before the request is prepared: the interval includes the settings reload and the
  system prompt (milliseconds, more when hooks run), so measured speed is slightly low.
- Interrupting while the model streams writes nothing: that request's tokens are not counted. Interrupting while tools
  run writes the round and then nothing, so the phase shows `generating` until the 300-second staleness rule (6.7). A
  failed request writes the `Error: …` note, which ends the phase; its partial output is not counted.
- Not counted: sub-agents (they run in memory; the parent's tool result holds only their total, as text), compaction
  and branch summaries, titles, taste learning and other background calls. No time to first token is written.
- Tool results carry no error flag and no time of their own: `failed` is unknown, and every tool of a parallel batch
  ends when the batch is written.
- `--no-session` writes nothing; transcripts resumed at another path (`--session <path>`) and `--cloud` sessions are
  not read. The VS Code extension's sessions are read like the CLI's.
- Usage is queued per call and taken by the next assistant message written; a call that fails between its usage and
  its message could pass its usage on (not observed).
- Derived from the code of 1.96.1 (`spec/research/commandcode.md`); not yet verified against real transcripts.
  Verification target: per session, the token sums against Command Code's `/usage`, and `inputTokens ≥
  cacheReadTokens + cacheWriteTokens` on every line.

### 4.23 Qianwen Go

Qianwen Go (千问 Go!) is the local agent of the Qianwen desktop app (Alibaba; Windows and macOS, a Chromium-based
browser with an embedded Node engine). It is separate from Qwen Code and from Qoder. Only its local task sessions are
read: cloud tasks and ordinary chats leave no local record, and nothing is fetched from the service. Evidence: a
running Windows app 5.4.2.326 (thread log schema 2; 5.4.5 logs read alike), and for macOS a static reading of the
Qianwen for Mac 5.4.5.332 bundle (`com.alibaba.tongyi`; its engine bundle writes the same events with the same schema,
**not yet verified with a real Mac account**). Fixtures: `spec/tools/qianwen_fixtures.py` (`spec/fixtures/qianwen`,
`qianwen-expected.json`, checked by `spec/tools/qianwen_reference.py`). The probes accept `--qianwen-go PATH`. Linux
has no Qianwen app and no such source.

#### Roots and discovery

- Root (section 2): the data root `qwen-agent` in the app's Chromium user data folder: Windows
  `%LOCALAPPDATA%\Qianwen\User Data\qwen-agent`; macOS `~/Library/Application Support/Qianwen/qwen-agent` (the Mac
  user data folder has no `User Data` level). The engine places it there itself: neither `QWEN_AGENT_HOME` nor the
  `workspaceDir` of `~/.qwen-agent/preferences.json` moves it.
- Layout: `<root>/<account>/projects/<project>/sessions/<session>/thread-events.jsonl`, one folder per signed-in
  account (`anonymous` before signing in), one log per task session.
- Discovery: regular files named exactly `thread-events.jsonl` (never symlinks) at exactly that depth, where
  `projects` and `sessions` are folders with exactly those names (names compare exactly, also on a file system that
  ignores case) and `<account>`, `<project>` and `<session>` are folders whose names do not start with `.`; no folder below the location may be a symbolic link (Windows: a reparse
  point). A location whose own name is `projects` (compared case-insensitively) is one account's `projects` folder and
  is read from `<project>` down; any other location is a data root. At most 20 000 files per root, newest first. The
  watcher accepts exactly these paths. Nothing else is opened: shell logs (`shell-runtime.jsonl`), snapshots, media,
  preferences, tool decisions, skills and bundled tools, and the app's rotating guest folders
  `.anonymous-guest-<uuid>` (dot folders).
- Each file is one agent (agent id = its path), a main session: never a sub-agent and without a parent (6.7).
  Detected when the root exists. The session count (DESIGN 5) is the number of thread logs.

#### Lines

Every line is one JSON object (3.6: other lines are malformed). A line counts only when `schemaVersion` is the integer
2, `timestamp` is a valid timestamp (3.1) and `payload` is an object; other lines are skipped without counting as
malformed. In these rules a string member counts only when it is a non-empty string, an integer member only when it
is an integer from 0 through 2^63 − 1, and a time member only when it is a valid timestamp; otherwise it is absent.
The line's turn is the top-level `turnId`, else (for `canonical_item`) `payload.item.turnId`. By `type`:

1. `session_meta` with an object `payload.session`: the project is the basename of its `cwd` (when it has one); the
   agent's model becomes its `model` unless that is `default`; its `effort` sets the effort context (EXECUTION-MODES).
2. `turn_started` at `payload.createdAt`, else `timestamp`: a prompt starts. Pending parts and pending tool calls are
   discarded, the line's turn becomes the open turn (absent included), the agent's model becomes `payload.model` unless
   that is absent or `default`, the line's time is the pending start, and the phase is `generating` from that time.
3. `turn_completed` at `payload.finishedAt`, else `timestamp`: when no turn is open or its turn equals the open one,
   the prompt ends, whatever its `status` (`completed`, an interruption `aborted_streaming`, `error`): pending parts
   and tool calls and the pending start are discarded, no turn is open, and the phase is `idle`. A different turn's
   completion changes nothing.
4. `canonical_item` with an object `payload.item`, by its `kind`; the item's time is its `finishedAt`, else the line's
   `timestamp`, and its *call id* is `llmId`, else `reqId` (`id` and `turnSeq` restart with every prompt and never
   identify a call):
   - `reasoning`, and `message` with `role` `assistant`: a part of the call (*Reasoning*).
   - `usage` with `usageSource` `provider` and an object `usage`: the usage of one model call (*Responses*).
     `compact-snapshot` usage rows restate the context after a compaction and are skipped, as are other sources.
   - `tool-call` with a `callId` whose `revision` is 0 or absent: an original tool call, at its `createdAt`, else the
     line's `timestamp`. Revisions 1 and up are the approval updates of the same call and are skipped.
   - `tool-output` with a `callId`: a tool result; `isError` true or false, else unknown.
   - any other kind (user messages, auxiliary execution events): skipped.
5. anything else is skipped, including `history_replacement`, whose `replacementItems` restate earlier items after a
   compaction, and progress events.

Every line of items 1–4 that is not skipped there is an *event*, even when it changes nothing else (a repeated
usage row, a part without a call id, another turn's completion): it raises `lastLineMs` to its time (the time named
above) when that is later. Skipped and malformed lines leave `lastLineMs` alone. The phase starts `idle`.

#### Responses

A `usage` item with a call id is one model call:

1. A usage item without a call id, or whose call id was already read in this file (the engine repeats rows), adds
   nothing more. Otherwise the call id is remembered, whatever steps 2 and 4 decide.
2. Key `qianwenGo:<call id>`. The first file to read a key owns it (section 5), even when its row adds no request; in
   any other file the row changes nothing further.
3. The start is the pending start when the item's turn equals the open turn and the pending start is before the
   item's time; otherwise the call has no start (its usage counts without a speed: a file read from the middle, a call
   whose prompt start was not read). The pending start is cleared, the item's turn becomes the open turn and the
   agent's model becomes the item's `model` when it has one.
4. Tokens (3.2): input = `input_tokens` + `cache_read_input_tokens` + `cache_creation_input_tokens`, the latter two
   also as cache reads and writes; output = `output_tokens`. A row whose input and output are both 0 adds no response.
5. Otherwise a final response: end = the item's time (`createdAt` and `finishedAt` of a usage item are both the
   completion time), model = the item's `model`, else the agent's; reasoning as below; `firstMs` = start +
   `first_content_ms` when there is a start and `first_content_ms` ≤ end − start, else null.
6. With or without a response, the phase becomes `tools` when `stopReason` is `tool_use` or a tool call is pending,
   else `idle`.

Tool calls are written before the usage of the call that made them. An original tool call whose `callId` is not
pending becomes pending; one that is pending changes nothing. When a result clears the last pending call, its turn
becomes the open turn, its time the pending start, and the phase `generating` from then: with parallel tools the next
call starts at the last result. A result for a call that is not pending (a second result, or a late one after an
interruption) starts nothing.

#### Reasoning

Reasoning is part of output (3.2). The provider's count is the first integer among `reasoning_tokens` and then
`thinking_tokens` of `usage`, then of `usage.output_tokens_details`, then of `usage.completion_tokens_details`;
reasoning = min(count, output). An explicit 0 is 0.

The thread logs observed from 5.4.2 and 5.4.5 have no such count; then the call's output is split by the weight of
its text, as the desktop app weighs text for its own token estimates:

- *Parts* are kept per (turn, call id) for calls whose usage was not read yet: `reasoning` items (R) and assistant
  `message` items (V) with the weight of their `text`, and each original tool call when it becomes pending (V) with
  the weight of its `toolName` plus the weight of its `input`'s JSON text exactly as the line stores it (spaces and
  escapes as written, a string with its quotes, `null` as 4). Each part counts once per kind and `id` (tool calls:
  `callId`); a part without an `id` always counts. A part without a call id, of weight 0, or whose call's usage was
  already read adds nothing. Signatures, user text, approval revisions and tool results never count.
- The weight of a text (the decoded string; tool input: its raw JSON text) is 6 per Han character (U+3400–4DBF,
  U+4E00–9FFF, U+F900–FAFF) and 1 per other UTF-16 code unit (a character above U+FFFF counts 2).
- The usage of a call takes its parts: reasoning = output × R / (R + V), rounded to the nearest integer with ties up
  (computed exactly); 0 when R is 0 or the call has no parts. `turn_started`, a `turn_completed` that ends the prompt
  and a file reset (section 5) discard every pending part. Only weights and ids are kept between lines.
- Such a response's reasoning is *estimated* when it is above 0: 6.9 and 6.11 use it like any count, and DESIGN 12
  marks the rates it feeds with `≈`.

#### Actions, modes, traffic and quota

- Actions (6.10): an original tool call when it becomes pending, with `toolName`, the 6.10 digest of `input` and its
  time, taking the agent's model at that line (the call's usage comes later); the first `tool-output` with its
  `callId` is its result, with that item's time and `isError`.
- Reasoning effort (EXECUTION-MODES, *Qianwen Go*): `session_meta`'s `effort`, selected for the session. No speed.
- Traffic (10.5): the dedicated agent host only, never the shared browser or its helpers.
- Points and the 5-hour and 7-day limits come from the app's own cache (QUOTAS 9.11), not from these logs.

Verification targets: on macOS, a real session log under `~/Library/Application Support/Qianwen/qwen-agent` and its
account folders; on both platforms, per call, the estimated reasoning against a provider count once a log has one,
and `first_content_ms` against the measured first token.

### 4.24 MiniMax Code

MiniMax Code is MiniMax's coding agent: the open-source CLI `mcode` (npm `@minimax-ai/code`; interactive, `mcode exec`,
`mcode acp` for editors, its SDKs) and the local mode of the MiniMax Code desktop app (formerly MiniMax Agent; closed
source, running the same runtime). The runtime keeps every session in one unencrypted SQLite database per data folder;
its message rows hold each model step's usage with the request and decode times the runtime measured. The source
`minimaxCode` reads that database: measured speed per call. Only usage numbers, times, model ids, tool names and
digests of tool inputs are read, never message content, titles, credentials or logs. Evidence:
`spec/research/minimax-code.md` (the source at commit `83d6ef82`, 2026-12-18, and `mcode exec` built from it and run
against a local mock server); fixtures: `spec/tools/minimax_fixtures.py` (`spec/fixtures/minimax`,
`spec/fixtures/minimax-expected.json`, checked by `spec/tools/minimax_reference.py`). Not read: the canonical histories
`v2/sessions/…/messages.jsonl` (the same calls without times), `llm-call.json`, `config.yaml` and the sign-in files,
`bunny/data/bunny.sqlite`, the database backups, the observability logs; the desktop app's cloud tasks and MiniMax Code
on the web, which keep nothing locally. Linux has the CLI only (no desktop app); the source reads the same files there.

#### Roots and discovery

- **Data folders** (the automatic entry, section 2), in this order: the runtime's data folder — `$MINIMAX_DATA_DIR`
  when it is not blank (trimmed, as the runtime does), else `$MAVIS_DATA_DIR` when not blank (the product's earlier
  name), else `~/.minimax` (Windows `%USERPROFILE%\.minimax`) — then every profile folder `~/.minimax-<profile>`
  (`mcode --profile <profile>`, `$MINIMAX_PROFILE`) whose `<profile>` matches `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`,
  contains no `..` and does not end with `.`, in ordinal order of names. `~` is the home folder even when a variable
  names the first folder. Each folder's database is `<folder>/v2/sqlite/runtime-state.sqlite`; a folder without one
  reads nothing (the installer's program folder `~/.minimax-code` is such a folder unless an early source build kept
  its data there). `~/.mavis` is not looked for: MiniMax Code moves it to `~/.minimax` and leaves a link.
- **User location**: a folder. Its database is the first that exists of `<folder>/v2/sqlite/runtime-state.sqlite` (a
  data folder), `<folder>/sqlite/runtime-state.sqlite` (its `v2` folder) and `<folder>/runtime-state.sqlite` (its
  `v2/sqlite` folder), looked up again at every rediscovery.
- **Database**: a regular file named exactly `runtime-state.sqlite`, never a symbolic link (a data folder may be one).
  Two roots naming the same file (resolved) are one database; a session id that an earlier database of the list has
  is skipped in a later one (2.1 *Databases*). Nothing else is opened: not `session-index.sqlite`,
  `usage-state.sqlite` or `legacy-import.sqlite` beside it, not the copies in `v2/sqlite/backups` and
  `v2/migration/backups`.
- **Detected**: a database exists. Agent Speed sees the variables only when its own environment has them (an app
  started from the macOS Finder does not); such a folder is added as a user location. The desktop app keeps its local
  sessions in the same `~/.minimax` (MiniMax's FAQ and Homebrew cask; **not verified with the app**); a Windows
  desktop app moved to another data folder by its settings is added as a user location.

#### Opening and rows

- **Opening**: read-only with the WAL and immutable safeguards of 4.5, every read one short transaction; it never
  creates `-wal` or `-shm` and never writes. The runtime keeps the database in WAL mode and checkpoints rarely (the
  research run ended with a 1.4 MB database and a 4.1 MB `-wal`), so recent rows exist only in the `-wal`: a reader
  that bypasses SQLite's WAL handling misses them. Required: `local_runtime_sessions(session_id, parent_session_id,
  workspace_dir, extra_data_json, updated_at_ms)`, `local_runtime_message_rows(id, session_id, msg_id, role, turn_id,
  created_at_ms, data_json)` and `local_runtime_token_usage(id, session_id, turn_id, model, ts, input_tokens,
  output_tokens, cache_read_tokens, cache_write_tokens)`; `local_runtime_turn_ingress(turn_id, session_id, status,
  completed_at_ms)` is read when present. A database without the required columns is unsupported (warning
  `unsupportedFormat`) and contributes nothing. Rows of a session `local_runtime_sessions` does not list are not read.
- **Message rows** (`local_runtime_message_rows`): a row's time is `created_at_ms` (Unix ms; an integer or a finite
  real, truncated, 3.6). `data_json` is text of at most 32 MiB that is a JSON object (3.6); a row that breaks either, or
  has no time, is malformed (it still counts toward `lastLineMs` when it has a time). Of the object only `kind`,
  `usage` (`input_tokens`, `output_tokens`, `cache_read`, `cache_write`, `request_duration_ms`,
  `decode_duration_ms`) and `tool_calls` (of each element `tool_call_id`, `tool_name`, `tool_call_status`,
  `tool_call_args`, `parent_tool_call_id`, and of an advisor's call only, `tool_call_result_data`: *Advisor calls*)
  are read; the rest (text, thinking, other tool results) is parsed with it and discarded at once. `role` is the
  column. A row is, with *no kind* meaning `kind` absent or not a string:
  - a **user row**: `role == "user"` and no kind (a queued message not yet delivered has kind `undelivered_user`);
  - a **step row**: `role == "assistant"`, no kind and `usage` an object — a finished model step. MiniMax Code writes
    `usage` on every finished assistant message (zero counts when the provider reported nothing), a step without tool
    calls when its stream ends (1–4 ms later in the research run), a step with tool calls only after its last tool
    ended (28 ms to 1.9 s after its stream in the run, the whole sub-agent for a `task` call);
  - a **pending row**: `role == "assistant"`, no kind, no `usage` object — the snapshot of a step whose `run_code`
    tool is running (programmatic tool calling, on by default). The finished step later replaces the row in place:
    same `id`, new time, `usage` added;
  - a **review row**: `role == "assistant"` and `kind == "advisor_review"` — a proactive advisor review the runtime
    ran between two steps, written once settled (its running state is never stored). It adds only its advisor call
    (*Advisor calls*) and `lastLineMs`;
  - anything else (event rows with `role` null, compaction frames, which have a kind, queued messages, other roles):
    only `lastLineMs`.

  A row whose `msg_id` is also held by a row of another session with a lower `id` is a fork's copy: a fork copies the
  rows it keeps, with their `msg_id`, times and usage, into a new session after the original. It changes only
  `lastLineMs`, whatever it is. Within one database the session of the lowest `id` of a `msg_id` therefore owns it.
- **Token rows** (`local_runtime_token_usage`): one per finished step whose usage is not all zero, written when the
  step is committed — at its end for a step with tool calls, a few milliseconds after its message row for one without.
  `ts` (Unix ms; integer or finite real, truncated) is the step's request start (the message timestamp the runtime
  takes just before it sends the request: 1–8 ms before the server received it in the run); `model` is
  `<provider id>/<model id>`. A token row without such a `ts` is ignored. Failed, cut and aborted requests write
  neither a step row nor a token row.
- **Ingress rows** (`local_runtime_turn_ingress`): one per turn; `status` `accepted` while the turn runs, then
  `completed`, `failed` or `aborted` with `completed_at_ms` (Unix ms, as above).

#### Calls

A step row whose `input` and `output` (below) are not both 0 is one model call. Key: `"minimaxCode:" + msg_id` (a
UUID). The same key again in the same session updates the response (4.4) and counts no request (only a database read
again, *Reading*, does that); a step row whose key another database owns (3.4) adds no response, no actions and no
phase change, only `lastLineMs`.

- **Tokens** (token values of 3.2): `input = input_tokens + cache_read + cache_write` (MiniMax Code's `input_tokens`
  excludes both caches: the prompt minus its cached and cache-written tokens), `cachedInput = cache_read`,
  `cacheWriteInput = cache_write` (each absent → 0: MiniMax Code writes them only when above 0),
  `cacheWrite1hInput = 0`, `output = output_tokens`, `reasoning = 0`: the runtime keeps no reasoning count, and its
  output counts include the thinking tokens.
- **Match**: a step's token row is the first token row, by `id`, of the same session and the same non-null `turn_id`
  whose `input_tokens`, `output_tokens`, `cache_read_tokens` and `cache_write_tokens` (token values) equal the step's
  `input_tokens`, `output_tokens`, `cache_read` and `cache_write` (absent → 0) and that no earlier step of the session
  matched. Only token rows read so far take part.
- **Timing**, with `T` = the row's time, `R` = `usage.request_duration_ms` when it is a finite number whose truncated
  value (3.6) is above 0, truncated (the request's whole time, time to first token included), else none, and `D` =
  `usage.decode_duration_ms` when it is a finite number whose truncated value is at least 0, truncated (from the first
  streamed text, thinking or tool-call token to the end), else none:
  - a step without tool calls (`tool_calls` absent or an empty array): `endMs = T`; `startMs = T − R` with `R`, else
    the matched row's `ts` when it is not later than `T`, else null;
  - a step with tool calls: with a match and `R`, `startMs = ts` and `endMs = ts + R` (saturating); with `R` and no
    match (the runtime writes token rows on a best-effort path), `endMs = T` and `startMs = T − R`: the duration is
    exact, the position late by the tools' time; without `R`, `startMs` null and `endMs = T`;
  - `firstMs = endMs − D` when `startMs` is set and `D ≤ endMs − startMs`, else null.

  In the research run these gave `startMs` 8 ms before to 1 ms after the server received the request, `endMs` 1–20 ms
  after the server ended the stream and `firstMs` 1–17 ms after its first chunk, for every call.
- **Model**: the matched token row's `model`, else the `model` of the first token row of the same session and turn
  (a turn runs one model), else the session's `extra_data_json.effectiveModel` when it is a string; trimmed, blank →
  none. A value with a `/` that is neither its first nor its last character is `<provider>/<model>`: `model` is the
  part after the first `/` and `provider` (3.2) the part before it (`minimax`, the managed models; `minimax_api`, the
  user's MiniMax key; `custom_provider:<name>`, the user's own providers). Any other value is the model, `provider`
  null. `fast` false, `final` true, one request. MiniMax's own model ids (`MiniMax-M3`, `MiniMax-M3.1-Flash`,
  `MiniMax-M4`, …) resolve by 9.2's exact step to the price table's `minimax` entries (an id the table does not list
  yet is unknown); a user's own provider's ids resolve like any other source's.

#### Advisor calls

The advisor (`advisor` in MiniMax Code's settings, issue #119) is a second model that the runtime asks for advice on
the conversation so far: when the main model calls the `advisor` tool, and in the proactive reviews the runtime runs
between two steps. Its request writes no token row and no step row of its own; the settled consultation's model,
tokens and time are kept in the result of the call that shows it. Each such result is one model call of the session.

- **Where**: an element of a step row's `tool_calls` whose `tool_name` is `advisor`, and an element of a review row's
  `tool_calls` whose `tool_name` is `advisor_review`; each with a string `tool_call_id` and a string
  `tool_call_result_data` of at most 1 MiB that is a JSON object (3.6) whose `details` is an object. Any
  `tool_call_status`: a failed consultation that still has a final answer kept its usage. Other elements, and these
  elements without such a result, add no advisor call. From `details` only `providerId`, `modelId`, `durationMs`,
  `inputTokens`, `cacheReadTokens`, `cacheWriteTokens` and `outputTokens` are read; the advice and its outcome are not.
- **Tokens** (each a token value of 3.2; absent → 0): `input = inputTokens` (MiniMax Code counts the prompt with its
  cached and cache-written tokens here: at commit `83d6ef82` `inputTokens = input + cacheRead + cacheWrite`),
  `cachedInput = min(cacheReadTokens, input)`, `cacheWriteInput = min(cacheWriteTokens, input − cachedInput)` (the
  desktop app of December 2026 adds `cacheReadTokens`; the open-source code writes neither cache field),
  `cacheWrite1hInput = 0`, `output = outputTokens`, `reasoning = 0`. An element whose `input` and `output` are both 0
  is no call (a consultation that timed out or was cancelled before its answer).
- **Key**: `"minimaxCode:" + msg_id + "#" + tool_call_id`. The rest is as for a step row's call (*Calls*): the same key
  again updates the response and counts no request; a key another database owns adds nothing; a row that is a fork's
  copy adds no advisor call.
- **Model**: `providerId` and `modelId` when both are non-blank strings (trimmed): `provider` = `providerId`, `model` =
  `modelId`; else `model` = `modelId` when it is a non-blank string, `provider` null; else none. They resolve like a
  step's model (*Calls*, *Model*); the advisor's model is often not the session's.
- **Timing**, with `T` = the row's time and `A` = `durationMs` when it is a finite number whose truncated value (3.6) is
  above 0, truncated, else none (the whole consultation, its time to first token included): `endMs = T`; `startMs =
  T − A` with `A`, else null (usage without a speed); `firstMs` null (no first-token time is kept). A review row is
  written when the review settles, so its interval is the review's. A step row is written when the step's last tool
  ended, so an `advisor` call that ended before another tool of the same step is placed late by that difference; its
  duration is exact.
- `fast` false, `final` true, one request. An advisor call adds no actions (the main model's `advisor` call is already
  an action of its step), changes no phase and does not set the agent's `model` (*Agents and phase*: the latest call of
  the main model; the advisor's model is that call's own, for its cost). The `advisor_review` element is not an action.

#### Agents and phase

- One agent per session with a row read; agent id `<database path>#<session id>`. `project` = the last path component
  of `workspace_dir` (split on `/` and `\`), else the session id; `cwdPath` = `workspace_dir`; `model` = the model of
  the latest step call (not an advisor call), else the session's model (above); `lastLineMs` = the latest of its row
  times and of the `ts` and `completed_at_ms` that changed its phase. A session whose `parent_session_id` is not blank
  is a sub-agent (a `task` sub-agent, a side chat); its parent is `<database path>#<parent_session_id>` when that
  session is tracked. Hidden sessions are read like the others: their calls happened.
- **Phase**. Within a read, rows are applied in time order — message rows by their time, token rows by `ts`, ingress
  rows by `completed_at_ms` — ties: message rows, then token rows, then ingress rows, each by `id` (ingress rows by
  `turn_id`, ordinal); a row without a time changes no phase. A change whose time is earlier than the time of the
  change that last set the phase changes nothing.
  - a user row → `generating` from its time (`inFlightStartMs` = its time);
  - a step row with tool calls → `generating` from its time: its tools have ended and the next request follows (26 ms
    later in the run);
  - a step row without tool calls → `idle` from its time;
  - a token row for which no step row of the same session and turn with the same four counts (as in *Match*) was
    applied before it — a step that ended and whose tools run, since its row comes after them — → `tools` from its
    `ts`, the step's start (its end is not stored until its row is written);
  - an ingress row of the session whose `status` is `completed`, `failed` or `aborted` and that has a
    `completed_at_ms` → `idle` from `completed_at_ms` (a failed or aborted turn writes no step row);
  - pending rows and other rows change nothing.
- Settings (DESIGN 5) count today's sessions: sessions that are not sub-agents with a row today.

#### Reading

- **Startup**, per database: the sessions whose `updated_at_ms` is `todayStartMs − 15 min` or later (the runtime
  updates it with the session's state, at the latest when a turn ends), with all their message, token and ingress
  rows, processed as above; the key owners come from the lowest `id` of each `msg_id` in the whole table. A session
  left out (a turn that started before the window and still runs) is tracked once its new rows are read.
- **While running**, a change of the database or its `-wal` (watcher, the 1-second fallback, rediscovery) reads the
  message rows above the highest `id` seen, the token rows above the highest token `id` seen, the pending rows again
  (`id IN (…)`), the `local_runtime_sessions` rows of sessions not yet known, and the ingress rows of the sessions
  whose agents are not `idle` or that this read finds first. A pending row that now has `usage` is a step row (applied at its new time); one that is
  gone, or that has no `usage` while its turn's ingress row is no longer `accepted`, stops being pending.
- A database that is replaced (another identity) or shrinks is read again like at startup; its keys update their
  responses. Other rows changed in place, and deleted rows, are not noticed until then: a rewind deletes the rewound
  turns' message and token rows, and an output retry the discarded attempt's step rows. Their calls keep counting
  while the app runs; the history (8) no longer has them.

#### History

The analysis (8) reads every row of every database with the same rules, databases in list order, key owners as at
startup. Contributions are kept per session (key `<database path>#<session id>`; identity: the count and highest `id`
of its message rows and of its token rows, and its `updated_at_ms`); a session whose identity changed is read again,
an unchanged one is not read. Adding the source needs no analysis version. Counting advisor calls (issue #119)
changes what a session contributes, so the identity's hash takes a salt (`advisor|`): every MiniMax Code session an
earlier version analyzed is read once more, and no other source is.

#### Effort, actions, traffic

- Effort and speed: none (EXECUTION-MODES). A session's thinking selection lives in its own settings, and no step
  records one.
- Actions (6.10): each element of a call's `tool_calls` that has a string `tool_call_id` and a string `tool_name` and
  no `parent_tool_call_id` (absent or null; a tool that `run_code` called, not the model), each id once per agent;
  `digest` over `tool_call_args` (a JSON string, hashed as text; any other value hashes as empty text); `callMs` = the
  call's `endMs`; `model` = the call's model.
  `resultMs` = the row's time when `tool_call_status` is 2 (finished) or 3 (failed) — the row is written when the
  step's last tool ended, so each of its tools ends then — else null; `failed` = (`tool_call_status == 3`). A step row
  that adds no call adds no actions.
- Traffic (10.5): a script host whose arguments contain `/@minimax-ai/code/`.

#### Known approximations

- A step with tool calls is written after its tools ran: it reaches the engine late, with its true interval when its
  token row matched. Until then the agent shows `tools` from the step's start.
- The first request of a turn shows `generating` from the user row, which the runtime writes before it prepares the
  request (about 250 ms in the run; longer with memory recall, skills or MCP servers).
- `request_duration_ms` starts at the runtime's request wrapper, a few milliseconds before `ts`, so `endMs` of a step
  with tool calls is up to about 20 ms late; `firstMs` is up to about 20 ms late too (the decode time starts at the
  first token the runtime processed).
- Not counted: interrupted, failed and cut requests (no row; their partial output is dropped by the runtime too),
  context compaction, session titles and the runtime's other calls outside a session's steps and advisor calls.
- An advisor call has no first-token time: its speed is its output over its whole duration, first token included,
  and it adds nothing to first-token latency (6.9 L). An `advisor` call can sit late by the time the step's other tools
  ran after it (*Advisor calls*, *Timing*).
- Whether the desktop app's `inputTokens` still includes `cacheReadTokens` is read from the open-source code, where the
  sum is written and the cache fields are not; a reporter's desktop sample (issue #119) has both, consistent with it.
- Reasoning is not stored apart from output (6.9 R is not recorded).
- A single-step turn read before its token row takes the session's model (`effectiveModel`); the history, which reads
  the token row, takes the turn's.
- Derived from the code of commit `83d6ef82` and `mcode exec` runs with a user's own (BYOK) provider; the TUI,
  `mcode acp`, programmatic tool calling, MiniMax's managed models and the desktop app were not run, and their model
  keys (`minimax/MiniMax-M4`, …) are read from the code. Verification target (by hand): for one session, the sums of
  its responses against the TUI's `/usage`; on macOS and Windows, that the desktop app's local sessions land in
  `~/.minimax/v2/sqlite/runtime-state.sqlite` (confirmed on Windows 11 by the reporter of issue #119, 2026-12-19,
  whose measured speed and first-token latency matched the app's own within 3 %). The advisor's `details` were read
  from the code (`advisor-tool.ts`, `advisor-review-display.ts`) and from that reporter's desktop sample.

### 4.25 Alma

Alma (`yetone/alma`) is an open-source AI desktop app for macOS, Windows and Linux: chats and side chats with models
of any provider, coding threads with tools and sub-agents, chat bots, scheduled tasks. Its backend, `alma-server`,
also runs without the app (a headless Linux server, Docker). Everything it knows is in one unencrypted SQLite database
per data folder, `chat_threads.db`, whose trace tables hold one row per model request. The source `alma` reads that
database: token counts, times, model and provider ids and the folders of threads, never messages, titles, text
previews, tool names, error texts, settings or the keys in the `providers` table. Evidence: `spec/research/alma.md`
(the source at commit `6cfdd3ed`, 2026-12-31, version 0.4.3220; Alma itself was not run); fixtures:
`spec/tools/alma_fixtures.py` (`spec/fixtures/alma`, `spec/fixtures/alma-expected.json`, checked by
`spec/tools/alma_reference.py`).

#### Roots and discovery

- **Data folders** (the automatic entry, section 2): `$ALMA_DATA_DIR` when it is not empty, exactly as it is, and no
  other folder. Without it: macOS `~/Library/Application Support/alma`; Windows `%APPDATA%\alma` (`APPDATA` empty:
  `%USERPROFILE%\AppData\Roaming\alma`); Linux two folders, in this order: the desktop app's `$XDG_CONFIG_HOME/alma`
  (empty: `~/.config/alma`) and the headless server's `$XDG_DATA_HOME/alma` (empty: `~/.local/share/alma`), the one a
  remote host has. The name is lowercase on every platform, `Alma` is another folder where names are case-sensitive.
- **User location**: a folder; its database is `<folder>/chat_threads.db`, looked up again at every rediscovery. It
  covers what Agent Speed cannot see: a server started with `--data-dir`, a container's volume, an `$ALMA_DATA_DIR`
  that Agent Speed's own environment lacks.
- **Database**: a regular file named exactly `chat_threads.db`, never a symbolic link (a data folder may be one). Two
  roots naming the same file (resolved) are one database. A thread, or a sub-agent's run, belongs to the first
  database of the list that reads a row of it; a later one skips its rows (2.1 *Databases*). Nothing else in the
  folder is opened.
- **Detected**: a database exists.

#### Opening and rows

- **Opening**: read-only with the WAL and immutable safeguards of 4.5, every read one short transaction; it never
  creates `-wal` or `-shm` and never writes. Alma keeps the database in WAL mode, so recent rows can exist only in the
  `-wal`. The file can reach a gigabyte (Alma's own performance baseline: 988 MB; chats and its activity recorder
  share it), so every read goes by `rowid`, by id or by one of the times below, and no other table is touched.
- **Required**: `agent_op_traces(id, message_id, thread_id, surface, model, provider_id, status, step_count,
  input_tokens, output_tokens, cached_input_tokens, cache_write_input_tokens, reasoning_tokens, started_at, ended_at,
  updated_at)` and `agent_op_trace_steps(id, op_id, step_type, input_tokens, output_tokens, cached_input_tokens,
  cache_write_input_tokens, reasoning_tokens, duration_ms, created_at)`. A database without them (Alma before June
  2026) is unsupported (warning `unsupportedFormat`) and contributes nothing. Each of these is read when it is present
  with the columns named, and is otherwise empty: `aux_usage_records(id, purpose, model, thread_id, <the five counts>,
  timestamp)`, `usage_records(id, message_id, thread_id, model, <the five counts>, timestamp, created_at)`,
  `providers(id, type)`, `chat_threads(id, workspace_id, metadata)`, `workspaces(id, path, is_temporary)` (and its
  `is_session` when it has one).
- **Values**: ids, models and times are text (another type: missing), trimmed only where said. Times are ISO 8601 text
  (3.1; Alma writes UTC with milliseconds). The five counts are `input_tokens`, `output_tokens`,
  `cached_input_tokens`, `cache_write_input_tokens` and `reasoning_tokens`, each a token value (3.2). A row without an
  id, or without a valid time where its time is needed, is skipped; an op (its `started_at`) or a step (its
  `created_at`) then counts as malformed for its agent.
- **Ops** (`agent_op_traces`): one per turn of a thread (`surface` `chat`) and one per run of a sub-agent (`subagent`;
  any other value is read like `chat`), id `op_<message id>`. The row is inserted with `status` `running` before the
  turn's first request; its counts and `step_count` are running totals of its steps; at the end `status` becomes
  `completed`, `aborted` or `error` and `ended_at` is set. A sub-agent op's `thread_id` is the thread that started it,
  or empty.
- **Steps** (`agent_op_trace_steps`): one per finished model request of an op, inserted once and never changed, id
  `<op id>__<n>`. `step_type` is `call_tool` when the model called a tool, else `call_llm`. Alma writes the row when
  the request has ended **and the tools it called have run**: `created_at` is that moment, and `duration_ms` is the
  time since the op's previous step (the first: since the op started). A request stopped or failed before its end
  writes no row. A step whose op is missing is skipped.
- **Usage rows** (`usage_records`): one per reply, id `usage_<message id>`, `timestamp` the reply's time, `created_at`
  the time of writing. It holds all requests of the reply's turn or only the last one: always the last one before
  version 0.4.3005 (2026-12-24), and in a real database of 0.4.3206 still for 52 of 106 turns of several requests.
- **Aux rows** (`aux_usage_records`): usage without a reply of its own, told apart by `purpose`; `timestamp` is the
  time of writing.
- Alma deletes steps after 30 days, aux rows after 90 and a thread's usage rows with the thread. It never deletes ops.

#### Calls

Every model request Alma makes itself counts once. The steps are the record; the other rows add what the steps lack.

| Row | Counts |
| --- | --- |
| step, whatever its op's `surface`, its `step_type` and `finish_reason` | one call |
| aux row, `purpose` `subagent` | nothing: the total of a sub-agent run, whose requests are steps |
| aux row, `purpose` `turn` (since 0.4.3005) | a *turn total*, below |
| aux row, any other `purpose` (`tool`: titles, compaction, memory, tool search and the like; `vision`; `channel`; later ones) | one call: Alma writes one row per request |
| usage row whose message has an op (`op_<message_id>`) | nothing: its requests are steps |
| usage row whose message has none | a *turn total*, below |
| op with fewer step rows than `step_count` | in the history only, what its steps lack (*History*) |

A row whose `input` and `output` (below) are both 0 is no call. A call's key is `"alma:"` + the row's id. The same key
again in the same database updates the response (4.4) and counts no request (only a database read again, *Reading*,
does that); a key another database owns (3.4) adds nothing.

- **Other agents' requests are left out.** A chat can hand its turns to another coding agent over the Agent Client
  Protocol (Claude Code, Codex, Gemini CLI, Command Code, DeepSeek Harness, Antigravity, or one the user adds). That
  agent runs with the user's own configuration and writes its own transcripts, which its own source reads; the steps
  Alma traces for it are rounds without counts and a last row that holds the size of the context. Its provider has the
  `providers.type` `acp`; the entries Alma offers itself have ids that end in `-acp` (`codex-acp`, `antigravity-acp`),
  which tell also after the provider was deleted. So an op with its steps, an aux row or a usage row adds nothing (no
  call, no agent, no phase) when its provider id is `acp`, ends in `-acp`, or names a `providers` row whose `type` is
  `acp`. The provider id is an op's `provider_id`, another row's the provider part of its `model` (*Model*). Sign-ins
  and plugins through which Alma sends the requests itself (a Claude or Copilot subscription,
  `plugin:openai-codex-auth:openai-codex`) have other types and count. A sub-agent that Alma starts as a run of Claude
  Code or of an ACP agent, and the coding agents it shows in terminals (`herdr`), write no row at all.
- **Turn totals** fill a gap in the steps. A message sent into a running turn (*steering*) moves the turn on to a new
  reply; the trace belongs to the first one, so the requests after it write no steps, the op stays `running`, and the
  turn's total lands on the new reply, which has no op. Such a total counts against that op: `O` = the op of the row's
  thread with a `surface` other than `subagent` and the latest `started_at` that is not later than the row's
  `timestamp`, both compared as text (ties: the higher `rowid`).
  1. Without `O` the total counts whole (replies older than the traces).
  2. A usage row counts whole when `O`'s own message has a usage row (`O` is another turn).
  3. When none of the row's five counts is below `O`'s, the total counts as the difference, count by count. It is 0
     for a turn that was stopped or failed with all its steps traced.
  4. Otherwise a usage row counts whole (it may hold the last request only) and a `turn` row nothing (its op went on
     with the turn's next attempt).
- **Tokens**, from the five counts: `input = input_tokens`, which includes both caches on every path (when
  `cached_input_tokens + cache_write_input_tokens` is above it, as very old rows may have it, their sum is added,
  saturating at the cap of 3.2), `cachedInput = min(cached_input_tokens, input)`, `cacheWriteInput =
  min(cache_write_input_tokens, input − cachedInput)`, `cacheWrite1hInput = 0`, `output = output_tokens` (includes the
  reasoning), `reasoning = min(reasoning_tokens, output)`.
- **Timing**: `endMs` = a step's `created_at`, another row's `timestamp`. `startMs = endMs − duration_ms` for a step
  whose `step_type` is `call_llm` and whose `duration_ms` is above 0 (a finite number, truncated); for every other
  call null: the interval of a `call_tool` step contains the run time of its tools, waiting for approvals and whole
  sub-agents included, and the other rows have no duration. Such calls count their tokens and never a speed. `firstMs`
  null: Alma stores no first-token time per request. `final` true, `fast` false, one request.
- **Model**: `model`, trimmed; blank → none. A sub-agent op's is the model id as it is (`gpt-oss:20b`). Any other
  row's is `<provider id>:<model id>`: the provider id is the part before the first colon, or, when the value starts
  with `plugin:`, its first three colon-separated parts (`plugin:openai-codex-auth:openai-codex`); the model id is
  everything after the colon that follows, further colons included (`home-gpu:gpt-oss:20b` → `gpt-oss:20b`). A value
  without two such parts, neither empty, is the model id itself, without a provider id. The `provider_id` of usage and
  aux rows is not read: Alma cuts it at the first colon, so every plugin's is `plugin`.
- **Provider** (3.2): the `type` of the `providers` row with the provider id (`openai`, `anthropic`, `ollama`,
  `custom`, …); without such a row a sub-agent op's `provider_id` itself, which is the AI SDK's name of the provider
  (`openai`, `anthropic`, `ollama`, …), any other row's null.

#### Agents and phase

- One agent per thread with an op read, agent id `<database path>#<thread id>`; one per sub-agent op, agent id
  `<database path>#<op id>`, a sub-agent whose parent is its thread's agent when that is tracked. An op without a
  thread id has the agent `<database path>#<op id>` too. A step belongs to its op's agent.
- Aux and usage rows carry the agent id of their `thread_id`, tracked or not, but never make an agent. Those without a
  thread id (blank) carry `<database path>#background`, which is no agent: these calls count in every total and in no
  list or count of agents.
- `project` = the last component (split on `/` and `\`) of the `path` of the thread's workspace
  (`chat_threads.workspace_id`) and `cwdPath` = that path, when the workspace is a project: a path that is not blank,
  `is_temporary` 0 and `is_session` 0 (the other kinds are scratch folders Alma makes for a chat). Otherwise `project`
  is the text `Alma`, never the thread's title, and `cwdPath` null. A sub-agent has its thread's. A deleted thread has
  neither row and keeps its calls.
- `model` = the model of the agent's latest op that names one (`started_at`, ties the higher `rowid`).
- A **side chat** is a thread like any other and counts as a session. When the `metadata` of its thread (JSON text of
  at most 1 MiB) has an object `side` whose `parent` is a non-blank string, its parent is `<database path>#<parent>`
  when that is a tracked agent (`agent:…` names a session of another program: no parent).
- **Phase**. Within a read, events are applied in time order; ties: op starts, steps, usage rows, op ends, each by
  `rowid`. An event earlier than the one that last set the agent's phase changes nothing.
  - an op read for the first time → `generating` from its `started_at` (`inFlightStartMs` = that time);
  - a `call_tool` step → `generating` from its `created_at`: its tools have run and the next request follows;
  - any other step → `idle` from its `created_at`;
  - an op whose `status` is not `running` → `idle` from its `ended_at`, else its `updated_at`;
  - a usage row whose message has no op → `idle` from its `created_at` (the end of a steered turn, whose op stays
    `running`), when its thread's agent is tracked.

  Alma marks an op left `running` by a crash or a quit only when it starts again, with the time of its last write, so
  until then the 300 seconds of 6.7 end the phase. There is no `tools` phase: a step is written after its tools ran,
  so running tools and the next request are not told apart.
- `lastLineMs` = the latest time of the events above, those that changed nothing included.
- Settings (DESIGN 5) count today's sessions: agents that are no sub-agents with an op or a step today.

#### Reading

- **Startup**, per database, with `S = todayStartMs − 15 min`: the steps with `created_at`, the ops with `started_at`
  and the aux and usage rows with `timestamp` at `S` or later, and the ops of those steps. The query compares the text
  with `S`'s UTC date (`YYYY-MM-DD`, below every time of that day; Alma has an index on each of these columns but
  `started_at`), the reader then the parsed time. With an op come the `chat_threads` and `workspaces` rows of its
  thread, with every read the `providers` table.
- **While running**, a change of the size or time of `chat_threads.db` or its `-wal` (the 1-second fallback,
  rediscovery) reads the rows above the highest `rowid` seen in each of the four tables, the ops of the new steps, and
  again the op that last set the phase of every agent that is not `idle`. The data folder is not watched: Alma's logs,
  caches and recordings change in it all the time.
- **Moved rows**: the ids are text, so `rowid` is SQLite's own, and a `VACUUM`, which Alma runs now and then, may
  renumber it. Each read therefore checks first that the highest `rowid` seen of each table still has the id seen
  there. When one does not (also: the newest row was deleted), and when the file is another one (identity), the
  database is read again like at startup: its keys update their responses, new ones are seeded (5). A file that
  shrinks is not read again: Alma returns free pages to the disk whenever it is idle.
- A read that fails (locked beyond the busy timeout of 4.5, damaged) changes nothing and is tried again by the next
  check.

#### History

The analysis (8) reads every database with the same rules, databases in list order. Contributions are kept per
database and UTC date `D` (key `<database path>#<D>`, `D` = the first ten characters of the time, `YYYY-MM-DD`): the
ops whose `started_at` is on `D` with **all** their steps, and the aux and usage rows whose `timestamp` is on `D`.
Rows without a valid time belong to no date. Here a row's key alone decides which database has it (3.4), not its
thread.

- **Deleted steps**: for an op with fewer step rows than its `step_count`, the five counts of the op minus the sums of
  its step rows (each at least 0) are one more response: key `"alma:"` + the op's id, `endMs` = `ended_at`, else
  `updated_at`, no `startMs`, `requestCount` = the missing steps (at most 100 000). While running the rule does not
  apply: no step of today is deleted.
- **Identity**: the number of the date's rows (step rows of its ops, aux rows, usage rows whose message has no op) and
  a hash over the count of its ops, the sum of their `step_count` and the three row counts. A date whose identity
  changed is read again, an unchanged one is not.
- **Fewer rows**: a stored date that now has fewer rows than when it was analyzed lost them to Alma's clean-up or to a
  deleted thread. It keeps its stored contributions like a deleted file (8), also when the analysis version, the time
  zone or the price table changes.
- A local day overlaps two UTC dates and a thread goes on over many, so a day's `agents` counts every agent once
  across a database's dates, as for OpenBitFun (4.21). `background` is not counted. Adding the source needs no
  analysis version.

#### Effort, actions, traffic

- Effort and speed (EXECUTION-MODES): none. A thread's `reasoning_effort` is its setting now, `medium` by default and
  not told apart from a choice; no row says what a request used. Fast mode is not recorded.
- Actions (6.10): none. A step holds only the names of its tools.
- Quota: none. Traffic (10.5): the executable `alma-server`.

#### Known approximations

- Speed comes only from requests that called no tool, usually a turn's last. It is the output over the whole step,
  time to first token included, and also what Alma did between the previous step and the request (assembling the
  prompt, compacting the context, waiting to retry).
- A step reaches Agent Speed only after its tools ran; until then the agent shows `generating`, for at most 300
  seconds.
- Not counted, because Alma writes no row: requests stopped or failed before their end, the few background calls that
  skip its usage tracking (a yes/no check of its chat bots) and the requests it forwards for other programs
  (`/api/chat/completions`, its LLM proxy).
- An agent that Alma runs over ACP is counted nowhere when Agent Speed does not know it or it runs on an SSH host.
  When the provider of such a chat is one the user added and is deleted in Alma, its rows can no longer be told apart
  and count from then on wherever they are read again.
- From 2026-06-02 to 2026-06-20 Alma sent the requests of a Claude subscription through the `claude` command line,
  which writes transcripts of its own: the history of those days can hold such turns twice, once under Claude Code.
- Turn totals and the counts of deleted steps are sums over several requests, so 9.3 can price them in a higher tier
  than the single requests had. A steered turn from before 0.4.3005 lacks the requests between the steering and its
  last one.
- Before the traces existed (June 2026) the usage rows are the only record, with one request per reply.
- Derived from the source of commit `6cfdd3ed`, and checked on a real database of version 0.4.3206 on macOS (pull
  request #141, by its author): the tables, the provider ids of other agents, the inclusive counts and the rule that
  only requests without tools have a time hold; the reference and the macOS app agree on a day's 207.3 M tokens.
  Alma's Usage page, which adds `usage_records` and `aux_usage_records`, shows 137.4 M for it without other agents:
  98 % of the difference are requests that the usage rows of finished turns lack and only their steps hold. So the page
  is a lower bound, not a target.

## 5. Reading files

- Startup reading order (it decides which file owns a duplicated key): files sorted by modification time ascending,
  ties broken by ordinal path comparison. Each file is read to its end before the next one starts.
- Startup: every file whose modification time is within `todayStartMs - 15 min` or later is read from offset 0.
  Older files start at their current size (nothing is read). Files larger than 256 MiB are read from
  `size - 64 MiB`, aligned to the next newline, and the snapshot carries a `partialHistory` warning.
- While running: read appended bytes. Changes are detected with the OS file watcher (FSEvents on macOS,
  `FileSystemWatcher` on Windows) plus a 1-second fallback that stats files modified in the last 2 minutes, plus a full
  rediscovery every 10 seconds. Newly discovered files are read from offset 0 (Codex rollouts with several homes by
  their age, 4.2 *While running*).
- The fallbacks must not depend on the watcher: FSEvents reports nothing for appends to a file its writer keeps open
  until the file is closed, and Codex keeps a session's rollout open for as long as the session lives, often for days.
  So the rediscovery re-checks size, modification time and identity of every tracked file whose last observed change
  is within the last 24 hours, and of the other tracked files in turns, each at least once a minute (macOS: one sixth
  of them per round, by file id; Windows re-checks every tracked file in every round). Nothing in this depends on the
  calendar day: a session that goes quiet in the evening and continues after midnight is read like any other.
- Incomplete trailing lines are buffered until their newline arrives, and the buffer is then given back (at most 8 KiB
  stay with a file: thousands of files are tracked at a time, issue #132). A file that starts being read at its end
  skips the bytes before the first newline it reads only when the byte just before its start offset is not a newline
  (so a complete line appended later is never dropped). The 256 MiB tail rule always skips to the next newline.
- If a file shrinks or its identity changes, reset its offset and its parser state (keep the global dedupe set).
  PI-Desktop replaces a transcript whenever an earlier row changes (4.13), so this is an everyday event there. A Codex
  rollout with several names (hard links in Orca's homes) is one file with one reader (4.2 *Same file*).
  Hermes Agent logs follow a renamed file instead and share one parser state per log folder (4.15). A Factory Droid
  sidecar is read whole after the transcript's new lines; its changes never reset the session (4.16).
- Reading never blocks the UI thread. Steady-state CPU target: < 1% on an idle machine.

Responses produced while reading the startup backlog are *seeded*: they count toward totals, peaks and agent speed
history but never produce live events.

### 5.1 zstd frame streams (DeepSeek Harness)
`.zstd` files are read frame by frame: from the current offset, determine the compressed size of the next frame
(zstd `findFrameCompressedSize`); if the frame is not complete yet, stop and wait for more bytes. Decode each complete
frame (at most 64 MiB of output per frame, else the frame counts as malformed and is skipped), feed the decoded bytes
to the line reader, and advance the offset past the frame. A frame that fails to decode is skipped and counted as one
malformed line. Skippable frames are skipped. When the bytes at the offset are not a frame at all (unknown magic or
an invalid block header), count one malformed line and resynchronize at the next zstd frame or skippable-frame magic
after the offset; if none is present yet, keep the offset and retry when the file grows. Files that start at their
end (older files) start at the current size; files over 256 MiB are not seeded at all (they start at their end with the `partialHistory` warning), because a frame
stream cannot be entered in the middle.

### 5.2 SQLite sources (OpenCode)
Change detection watches `opencode.db` and `opencode.db-wal` (file watcher plus the 1 s fallback). On a change, read
new rows with `time_created > cursor` (indexed) plus the current versions of rows that are still in flight or were
updated recently (`id IN (...)`), and sessions whose `time_updated` advanced. Startup reads sessions with
`time_updated >= todayStartMs - 15 min` completely. The source counts as one "file" for discovery statistics.

### 5.3 Compressed Codex sessions (`.jsonl.zst`)
Codex compresses finished rollouts in place (`rollout-….jsonl` becomes `rollout-….jsonl.zst`, written once). Such a
file is one zstd stream (usually one frame; its decompressed size can exceed 1 GB). Read it with streaming
decompression from offset 0 with bounded buffers: any number of frames, skippable frames skipped, no per-frame output
limit, the decoded bytes fed to the line reader (section 5 line rules). A decoding error stops the file there and
counts one malformed line; what was parsed before stays. The file is never tailed: when its size, modification time
or identity changes, reset it (parser state, never the dedupe set) and read it again from the start. Startup follows
the same modification-time rule as other files; the 256 MiB tail rule does not apply. A session compressed while it
is tracked shows up as a new file whose response keys are already owned by the `.jsonl` (3.4), so nothing counts
twice. Reading or re-reading a whole compressed file (or a legacy Gemini `.json`) while running happens off the
live loop, so live updates never pause; its results are applied in one step when the read completes.

### 5.4 Antigravity conversation databases
Real users have hundreds of small conversation databases (one audit: 381); only recently changed ones are opened.

- Startup: a database's modification time is the newer of `<id>.db` and `<id>.db-wal`; with that time it takes part
  in the startup reading order of section 5 (and of section 8). Databases modified within `todayStartMs - 15 min` or
  later are read completely (seeded). Older databases are not opened; the first time one changes while running, it is
  read completely off the live loop (like a whole compressed file, 5.3) and its results are applied in one step.
- Change detection: the file watcher on every `conversations` folder, plus the 1-second fallback, which stats the
  `.db` and `.db-wal` of databases modified in the last 2 minutes, plus rediscovery every 10 seconds (new databases are
  read completely). A change of either file marks the database dirty. The language server writes the WAL continuously
  while a conversation is open, so a dirty database is read at most once every 500 ms.
- Incremental read, one short transaction: `steps` rows with `idx` above the highest `idx` read so far, plus the current
  versions of the rows last seen with an open status (`idx IN (…)`); `gen_metadata` and `executor_metadata` rows above
  their own `idx` cursors; the trajectory metadata until it is found. Then the phase (4.8) is evaluated. A new identity
  of the `.db` file resets the database (parser state, never the dedupe set) and reads it completely.
- Connections: a connection idle for 60 seconds is closed, and at most 16 stay open (the least recently changed is
  closed first). Reopening follows the open rules of 4.8. Windows closes each connection right after its read instead:
  there a file another process holds open cannot be deleted or replaced, so a kept connection would stop Antigravity
  from deleting or rewriting the conversation.

## 6. Engine

All engine functions take an explicit `nowMs` so they are deterministic and testable. Production calls them every
500 ms and after each batch of file changes.

### 6.1 Retention
Keep responses with `endMs >= nowMs - 30 min` for speed computation (the fallbacks in 6.2 look back 30 minutes).
Today totals are aggregated incrementally.

### 6.2 Agent recent speed
For agent `a`: the up to 3 most recent measured responses ending within the last 10 minutes.
`recentSpeed(a) = Σ output / Σ duration_seconds` (and `recentTotalSpeed(a)` with `input + output`).
Fallbacks for estimation when the agent has none: the same formula over the up to 10 most recent measured
responses with the same model within 30 minutes (any agent), else with the same source within 30 minutes, else none.
Only measured responses are ever used as a speed reference.

### 6.3 Live rate
Window `W = 3000 ms`, interval `[nowMs - W, nowMs]`.

- Measured: for every measured response, `output * overlap(interval, [start', end]) / (end - start')`.
- Unmeasured: for every unmeasured response, `estimatedSpeed * overlap(interval, [start', end]) / 1000`, counted as
  estimated (`estimatedSpeed` as below, for that response's agent).
- Estimated (in-flight): for every agent in phase `generating` with `inFlightStartMs != null` and
  `nowMs - lastLineMs <= 300 000`, add `estimatedSpeed * overlap(interval, [estimateStart, nowMs]) / 1000`,
  where `estimateStart = max(inFlightStartMs, latest endMs of any response of that agent)` (so a response that is
  still being written, such as a streaming Claude message, is never counted twice) and `estimatedSpeed` is the
  agent's recent speed or its fallback (6.2). No estimate if none exists.
- `live.output = (measured + estimated) / (W / 1000)`. `live.total` uses `input + output` and total speeds.
- `liveEstimatedShare = estimated / (measured + estimated)` (0 when both are 0).

A completed response replaces its own in-flight estimate automatically, because a response ending moves the agent
out of `generating` or starts a new in-flight interval at the response end.

Per-source and per-agent live rates use the same formula restricted to that source or agent. The live cost rate
(9.5) uses the same window, intervals, estimates and reference responses.

### 6.4 Events (live only, never during seeding)
- `responseCompleted` — the first emission of a key (4.4) whose `endMs >= nowMs - 120 000`, carrying source,
  project, model, output, total, duration and speed. Older responses that appear later (a whole-file source such as a
  legacy Gemini `.json`, a `.jsonl.zst` read for the first time while running, or an older Antigravity database read
  on its first change, 5.4) update totals silently.
- `newPeak` — when the measured+estimated live output exceeds the previous peak of today by at least 1 tok/s, is at
  least 20 tok/s, and no `newPeak` was emitted in the last 60 seconds. This is the all-sources event; floating orbs that
  track a subset of sources use their own `newPeak_A` (6.8).

### 6.5 History
One-second buckets for the last 300 seconds, oldest first. Bucket `k` covers `[k*1000, (k+1)*1000)`.
`measured` = tokens of measured responses distributed uniformly over their intervals (the bucket value is tok/s for
that second). `estimated` = unmeasured-response and in-flight estimates for the same buckets (up to `nowMs`). Both for
output and total.

### 6.6 Today
`todayStartMs` = local midnight, supplied by the caller. A response belongs to today when `endMs >= todayStartMs`.
- `today`: sums of `requests`, `input`, `cachedInput`, `cacheWriteInput`, `output`, `reasoning` of all responses as
  recorded (unfinalized ones included, so output is a lower bound when any exist); per source as well.
- `unfinalizedToday`: number of today's unfinalized responses; when > 0 the snapshot carries the warning
  `unfinalizedUsage(count)`.
- `averageToday = Σ output / Σ duration` over today's measured responses (null when none).
- `peakToday`: maximum over today of the 3-bucket trailing average of *measured* one-second buckets, combined with the
  maximum live value observed while running. Keep a per-second measured array for the current day **per source**
  (`measured_s[k]`; the all-sources array is their sum), allocated only for sources with data today (86 400 Float32,
  ≈ 0.34 MB each), so subsets can be evaluated (6.8).
- `todayCost`: today's cost and unpriced responses, per source as well (9.6).
- On day change everything for "today" restarts at zero.

### 6.7 Agents list

Parent links (`parentId`, an agent id or null):
- Claude: a file at `<dir>/<session>/subagents/<name>.jsonl` has the parent `<dir>/<session>.jsonl` when that file is
  a tracked agent.
- DeepSeek: the tracked dsh file whose first header `id` equals this file's `parentSession` (the earliest created
  one if several).
- Codex: from the first `session_meta`, `parentThreadId = payload.parent_thread_id ??
  payload.source.subagent.thread_spawn.parent_thread_id`. The parent is the tracked file whose first `session_meta`
  has `payload.id == parentThreadId` (the earliest created one if several). `forked_from_id` alone is not a parent.
- Gemini CLI: a file at `<chats>/<dir>/<name>` (where `<chats>` is the directory named `chats`) has as parent the
  tracked Gemini file directly inside `<chats>` whose header `sessionId`, with every character outside
  `[A-Za-z0-9_-]` replaced by `_`, equals `<dir>`; several candidates → prefer `.jsonl` over `.json`, then the
  earliest header `startTime`, then ordinal path. Nested sub-agents therefore attach to the main session; v0.33 – v0.36
  sub-agents (directly in `chats/`) have no parent.
- omp: a file `<dir>/<name>.jsonl` whose path relative to its root has three or more components has the parent
  `<dir>.jsonl` when that file is a tracked agent (a nested sub-agent attaches to the sub-agent that started it).
- Antigravity: the tracked Antigravity database whose conversation id equals this database's
  `parent_conversation_id` (compared case-insensitively); several (copies in two stores) → prefer the one in the same
  `conversations` folder, then the ordinally smallest path. Sub-agents (browser, `invoke_subagent`, image generation)
  are separate conversations; parallel conversations of the agent manager and battle-mode forks are independent agents.
- WorkBuddy (both sources): as Claude — a file at `<slug>/<session>/subagents/<name>.jsonl` has the parent
  `<slug>/<session>.jsonl` when that file is a tracked agent of the same source. Nested sub-agents are stored flat
  under the main session, so they attach to it.
- Hermes Agent: none. Its log does not link a sub-agent session (platform `subagent`, 4.15) to its parent, so
  sub-agents are roots of their own.
- Factory Droid: a session whose `session_start` has a `callingSessionId` (a Task-tool worker, 4.16) has the parent
  `<folder>/<callingSessionId>.jsonl` (its own folder) when that file is a tracked agent. `parent` (forks and
  successors) is not a parent link.
- Devin: none. The CLI database names no parent (4.17).
- Qoder IDE: a session whose `chat_session.parent_session_id` is not blank has the parent
  `<database path>#<parent_session_id>` when that session is a tracked agent (4.18).
- Qoder CLI: as Claude (`<project folder>/<session id>/subagents/…` under `<project folder>/<session id>.jsonl`).
- CodeBuddy Code: as WorkBuddy (4.20).
- OpenBitFun: a session whose `sessionKind` or `relationship.kind` is `subagent` has the parent of its
  `relationship.parentSessionId` when that session is a tracked agent (4.21).
- Command Code: none. It writes no sub-agent transcripts, and a fork's or clone's `parentSession` is not a parent
  (4.22).
- Qianwen Go: none. Each session's thread log is an agent of its own, and the log names no parent session (4.23).
- MiniMax Code: a session whose `parent_session_id` is not blank has the parent `<database path>#<parent_session_id>`
  when that session is a tracked agent (4.24).
- Alma: a sub-agent run has the parent `<database path>#<thread id>` of the thread that started it, a side chat that of
  the thread it is beside (`side.parent`), when that thread is a tracked agent (4.25).
- Self references and cycles resolve to null.

List:
1. Staleness first: a phase older than 300 seconds without a new line is reported as `idle`.
2. Base set: agents whose `lastLineMs` is within the last 10 minutes, or whose phase is `generating`. An agent whose
   file no longer exists (deleted, or replaced by its `.jsonl.zst`) leaves the list as soon as that is noticed; its
   responses stay in every total.
3. Closure: add every ancestor (following `parentId`) of an agent in the set, even if it is inactive.
4. Tree: an agent's tree parent is its `parentId` when that agent is in the list; otherwise it is a root, and the
   reported `parentId` is null.
5. Order groups (roots with all their descendants) by: any member `generating` first; then the sum of the members'
   live output, descending; then the latest member activity, descending; then root id (ordinal). Inside a group, list
   depth-first with every agent immediately followed by its children; siblings ordered by `generating` first, live
   output descending, latest activity descending, id (ordinal).

UIs indent an agent by its depth in this tree and draw connectors from parent to children. To avoid jitter a UI may
keep its previous order between groups or between siblings whose live values are nearly equal, but it never splits a
group or shows a child without its parent.

### 6.8 Orb subsets

A floating orb (DESIGN 2b) tracks a source set `A`: `all` (every enabled source) or an explicit set. Everything below
is evaluated per orb on every engine tick (500 ms) from per-source values the engine already has; an orb with
`A = all` gets exactly the all-sources values. Only enabled sources count; a disabled or undetected source in `A`
contributes nothing (the orb shows it as unavailable).

- **Live value**: `live_A = Σ_{s ∈ A} live_s` (6.3 per source, `output` or `total` per the selected metric), which equals
  6.3 restricted to the responses and agents of `A` because the formula is additive. `liveEstimatedShare_A =
  Σ estimated_s / Σ (measured_s + estimated_s)` over `A` (0 when both are 0).
- **Agents**: the agents list (6.7) filtered to sources in `A`; an orb's dots are its agents in phase `generating`
  (order and cap as DESIGN 2). The hover line counts the filtered agents and `Σ_{s ∈ A} today.output_s` (6.6).
- **Events**: `responseCompleted` is delivered to every orb whose `A` contains the response's source.
- **`peakToday_A`**: the maximum over today of the 3-bucket trailing average of `Σ_{s ∈ A} measured_s[k]` (6.6),
  combined with the maximum `live_A` observed while running. It is kept in memory per orb, rebuilt from the per-source
  arrays after a relaunch (as `peakToday`) and reset at the day change. When an orb is created or its set `A` changes,
  `peakToday_A` is recomputed from the arrays (the live component restarts at that value).
- **`newPeak_A`**: the 6.4 rule applied to `live_A` against `peakToday_A` — exceeds it by at least 1 tok/s, is at least
  20 tok/s, and this orb emitted no `newPeak_A` in the last 60 seconds (live output, like 6.4, whatever the selected
  metric). After a create or a set change no `newPeak_A` is emitted for 60 seconds, so editing an orb never
  celebrates. For `A = all`, `newPeak_A` is `newPeak`.
- **Heat, tiers, titles**: computed by the UI from `live_A` with the orb's redline (DESIGN 1 and 2b), each orb with its
  own trackers.
- **Cost**: an orb showing the money unit (DESIGN 9) shows `liveCost_A = Σ_{s ∈ A, s billable} liveCost_s` and the
  known share over the same sources (9.5); its hover line uses `Σ todayCost_s` (9.6). Heat, titles and `newPeak_A`
  still use `live_A`.
- The history store (8) is unaffected: its `peak` stays the all-sources `peakToday`.
- **Boards** (DESIGN 2c) are evaluated exactly like orbs, each with its own `A`, `peakToday_A` and `newPeak_A`. A
  board's hero adds the 6.9 values of `A` (the highest performance score, *Sets and groups*, and the thinking sums,
  *Live thinking*) and the cost above; its group rows use the group form of 6.9 (*Sets and groups*). Boards show no
  cost per agent or group (9.5).

### 6.9 Performance score

性能 (DESIGN 10, *Performance readout*; the agent rows of DESIGN 4; the boards of DESIGN 2c; the score card and the
History window of DESIGN 12) is the **performance score**: an absolute, benchmark-style number per agent. **1000 is
the fixed reference level and there is no upper limit**: a faster setup scores higher, and agents and models of
different sources are directly comparable, so boards rank meaningfully. It combines everything the logs measure about
how fast an agent works — request output throughput, first-content latency, the pace of its tool calls, reasoning
speed, cache hits, tool time and tool success — into one weighted geometric mean (user's decision, 2026-10-29: it
replaces the task score 智力 everywhere, and the retired task score, its parsers and records are gone).
`spec/tools/perf_score.py` implements 6.9 and 6.11 and checks `spec/fixtures/perf-score-cases.json`, which
`spec/tools/perf_score_cases.py --write` writes after checking every expectation written by hand (it refuses to write
when one differs). Fixtures compare unrounded values within 10⁻⁹ (relative above 1).

The reference values and weights are a calibration on the user's own logs (Claude Code, Claude Desktop and Codex on
the development Mac, 2026-10-29), not an industry standard; the score card says so in one line (DESIGN 12).

#### Sample

Per agent `a` at `nowMs`, evaluated on every engine tick (500 ms) with that tick's agents list (6.7):

- The **sample** (有效計時請求) is the agent's measured responses (3.3) with `nowMs − 30 min ≤ endMs ≤ nowMs`, the
  newest 20 by `endMs`, ties by `key` (ordinal, UTF-16 code units: the smaller key is newer). `n` is its size;
  `n < 3` → the agent has **no score**. Responses are retained 30 minutes anyway (6.1).
- `spanStart` = the smallest `startMs'` (3.3, with the 500 ms rule) of the sample.
- `C` = the agent's completed tool calls: the actions in its storage (6.10: the last 64 in file order, seeded ones
  included) with a result, `callMs ≥ spanStart`, `resultMs ≤ nowMs` and `0 ≤ resultMs − callMs ≤ 15 min`. Sources
  without actions (6.10 table) have none.
- `activeMs` = the length of the union of the sample's intervals `[startMs', endMs]` and `C`'s intervals
  `[callMs, resultMs]`: parallel tool calls and the time a sub-agent works while its parent waits count once.

#### Components

| Id | 名稱 | Weight `w` | Measure | Ratio `r` | Present when |
| --- | --- | ---: | --- | --- | --- |
| T | 輸出吞吐 output throughput | 0.30 | `Σ output / Σ duration_s` over the sample (3.3 durations, 500 ms minimum) | `T / 50` | always (n ≥ 3) |
| L | 首段延遲 first-content latency P50 (ms) | 0.20 | the median of `firstMs − startMs` over the sample responses that have both, with `firstMs ≥ startMs` (an even count: the mean of the two middle values) | `5000 / max(L, 250)` | ≥ 3 values |
| N | 行動節奏 tool calls per active minute | 0.15 | `|C| / (activeMs / 60 000)` | `N / 3` | `|C| ≥ 3` and `activeMs > 0` |
| R | 思考速度 reasoning throughput | 0.10 | `Σ min(reasoning, output) / Σ duration_s` over the sample responses with `min(reasoning, output) > 0` | `R / 20` | ≥ 3 such responses |
| H | 快取命中 cache hit rate | 0.10 | `Σ cachedInput / Σ input` over the sample responses with `input > 0` | `H / 0.95` | ≥ 3 such responses |
| U | 工具耗時 tool time (ms) | 0.10 | the geometric mean of `max(resultMs − callMs, 50)` over `C`: `exp(Σ ln max(d, 50) / |C|)` | `400 / U` | `|C| ≥ 3` |
| S | 工具成功率 tool success | 0.05 | `1 − failed / |C|`, `failed` = the calls of `C` whose `failed` is true (unknown is not failed, 6.10) | `S / 0.95` | `|C| ≥ 3` |

- **Clamps**: `r_T ≥ 0.01` with no upper bound (throughput is what makes the score uncapped); every other ratio is
  clamped to `[0.05, 20]`.
- **Score** `= 1000 × exp(Σ_present w_i · ln r_i / Σ_present w_i)`: a weighted geometric mean, the benchmark
  convention — one outlier cannot dominate, doubling every component doubles the score, and a missing component is
  left out instead of punished. The sums run over the present components in the order T, L, N, R, H, U, S, as plain
  left-to-right IEEE 754 double additions (the reference uses `live_thinking.seq_sum`). Shown rounded half away from
  zero, grouped by locale (`1,286`; DESIGN 12 gives the compact forms).
- **Sub-score** of a present component = `1000 × r_i` (clamped): the score that component alone would give. The card
  shows it beside the measure.
- **Absent components** carry a reason: `notRecorded` when the agent's source never records what the component
  measures — L for every source but Claude (both), Codex, Devin, WorkBuddy, CodeBuddy Code, OpenBitFun, Qianwen Go and
  MiniMax Code (no `firstMs`, 3.3; WorkBuddy and CodeBuddy Code have it from measured attempts, 4.9, OpenBitFun from
  round timing, 4.21, Qianwen Go from `first_content_ms`, 4.23, MiniMax Code from the decode time, 4.24; an agent of
  Pi has an L when PI-Desktop recorded its first tokens, 4.13, but Pi itself never does, so an absent one says
  `notRecorded` there too); N, U and S for sources without actions (6.10); R for DeepSeek Harness, Command Code and
  MiniMax Code, whose output does not split out reasoning (the sources *Live thinking* leaves out of `w'`); H for
  Hermes Agent, whose log line states a cache read only when the provider reported one (4.15) — and `fewSamples`
  otherwise (including `n < 3`, when every component is absent). Each component also reports its `samples`: `n` for T,
  the latency values for L, `|C|` for N, U and S, the responses that count for R and H.
- **Estimated R.** A present R is *estimated* when some sample response's `reasoning` is an estimate rather than a
  count the log states: Qianwen Go allocates a call's output by text length when the provider gives no reasoning count
  (4.23). The measure is computed as for any source; only the mark differs (DESIGN 12 and 10 show `≈`). Every other
  source's reasoning is a stated count, so its R is never estimated.
- Real-data check (2026-10-29, this Mac, the last two days, the score evaluated at the end of every measured response):
  Claude Code `claude-opus-5-5` p10/p50/p90 1109 / 1734 / 2105, Claude Desktop `claude-opus-5-5` 920 / 1235 / 1709,
  Codex `gpt-6.1-sol` 546 / 810 / 1157.

#### Values

**Agent.** Exactly one form, with the phase after the staleness rule (6.7 step 1: a phase older than 300 s without a
new line is `idle`):

- **live**: the agent is not `idle` and has a score;
- **resting**: the agent is `idle` and has a score (shown pale, DESIGN 12);
- **none**: no score (`n < 3`).

The score rises and falls with each response and tool result and as old responses leave the 30-minute window; there
is no other decay. It is **provisional** while `3 ≤ n < 10` (few samples; DESIGN 12 marks it).

**Sets and groups: the highest score.** For a set of agents — all enabled sources (menu bar or taskbar block), an
orb's or a board's set `A` (the agents list filtered by 6.8: the orb readout, the board hero), a board group (a root
and its descendants in the board's agents list, DESIGN 2c), or the agents of one model (live reporting, 11.10):

- **live** when some agent of the set is live: the highest live score;
- else **resting** when some agent is resting: the highest resting score (shown pale);
- else **none**.

Tokens do not weigh. The value names the agent that supplied it (for tooltips): among the agents with that exact
unrounded score in that form, the one with the latest `lastLineMs`, then the smallest id (ordinal). A sub row shows
its sub-agent's own value. Values never drive heat, tiers, titles, peaks or celebrations; live reporting sends them
only through its `perfScore` extension (11.10). Cases: `sets`.

**Readouts of a set** (a `character` orb's 性能 card and models card, DESIGN 2a.6; user's choice, 2026-11-10). For an
orb's set `A` (6.8) at `nowMs`, on every engine tick:

- **First-content latency** (首字): the median of `firstMs − startMs` over the union of the samples (above, per agent)
  of `A`'s agents, the responses that have both with `firstMs ≥ startMs` (an even count: the mean of the two middle
  values), in ms; **none** with fewer than 3 such values. Only the sources 3.3 lists record `firstMs`, so a set of other
  sources has none.
- **Running models**: the agents of `A` whose phase after the staleness rule (6.7 step 1) is not `idle` and whose
  `model` is a string that is not empty, grouped by that exact string. A group's speed is the highest `recentSpeed`
  (6.2, the agent's own responses; no fallback) of its agents, none when none of them has one; its `agents` is the
  number of agents in it. The rows are ordered by speed, fastest first, groups without a speed last, ties by model
  (ordinal, UTF-16 code units); the shown speed is rounded half away from zero. Each model appears once, however
  many tasks run it.

They never drive heat, titles, peaks or the character choice. Cases: `readouts` (`spec/tools/perf_score.py`).

#### Facts for the card

From the same evaluation, for the score card (DESIGN 12): `n`, `tools` (`|C|`, 工具調用次數), `activeMs`,
`spanStartMs`, `provisional`, the model of the newest sample response (`model`, as logged), and every component's
`present`, `reason`, `samples`, `measure`, `ratio` and `subScore` (null when absent), and whether a present R is
estimated (above). With a history store (6.11):
`baseline`, the 14-day baseline of the agent's `(source, model)`, and `vsUsual = score / baseline − 1` with
`vsUsualPercent` = `100 × vsUsual` rounded half away from zero (DESIGN 12 shows `+8%`, `−12%`, `±0%`); both null
without a baseline. Cases: `agents` (every component present with a baseline; the lower and upper clamps; the minimum
sample; the newest 20 with a tie; the 64 stored actions and the 15-minute limit; an even median; sources that record
no latency, no actions, no reasoning or no cache; the 30-minute window edge and the provisional mark).

**Dumps** (parity on real logs). `reference.py --dump-today` ends with one `perf` row per seeded agent with a sample
response — `agentId`, `source`, `phase` (after staleness), `lastLineMs`, `parentId` and the evaluation above — and one
`perfSets` row (the agents list, the all-sources set, one set per source with listed agents, the board groups),
evaluated at `--now MS` or the capture time (`summary.nowMs`). `reference.py --dump-history` ends with one `perf` row
per history record (6.11). `spec/tools/compare_dumps.py` compares them whenever both dumps have them.

#### Privacy

The score reads only times, token counts, models and the 6.10 actions (`tool`, `digest`, times, `failed`, `model`):
no prompt, command, path or output. Live reporting sends the displayed value and, for ranking, per-model sums of the
measures (11.10) — never anything per request or per tool call, and no time.

#### Live thinking

The `思考` line next to 性能 (DESIGN 10) is unchanged by the performance score: the reasoning tokens generating right
now. `spec/tools/live_thinking.py` implements it; the `thinking` cases of `spec/fixtures/perf-score-cases.json` check
it (the values of the retired intelligence and task score cases, carried over unchanged; their inputs are in
`spec/tools/thinking_cases.py`).

**Window sums**, with the window, intervals and estimates of 6.3, over the responses and agents of a set (all enabled
sources, or an orb's `A`, 6.8):

| Contribution | Weight `w` (output tokens) | Reasoning `ρ` |
| --- | --- | --- |
| measured response | `output × f`, `f = overlap / (end − start')` as 6.3 | `min(reasoning, output) × f` |
| unmeasured response (6.3) | `estimatedSpeed × secs` | `w × share_ref` |
| in-flight agent (6.3) | `estimatedSpeed × secs` | `w × share_ref` |

`share_ref` is Σ `min(reasoning, output)` ÷ Σ `output` over the agent's reference set (the set 6.2 used for
`estimatedSpeed`, as 9.5 uses it for `costRate`), 0 when that output is 0. A source that does not record reasoning
apart from output (DeepSeek Harness, 4.3; Command Code, 4.22; MiniMax Code, 4.24) adds its `w` but nothing to the
reasoning share: its
weight is left out of `w'`.

A contribution's `ρ` is *estimated* when it is above 0 and its source records reasoning, and either it is a measured
response whose reasoning is an estimate (Qianwen Go, 4.23) or it is an unmeasured or in-flight estimate whose reference
set holds such a response. A set's (agent's, group's, model's) `liveThinking` is estimated when any of its
contributions is; sums keep the mark when added. The value is computed the same way; the readouts mark it with `≈`
(DESIGN 10).

- `liveThinking = Σ ρ / (W / 1000)` tok/s (formatted as 7).
- `thinkingShare = Σ ρ / Σ w'`, where `w'` is the weight of sources that record reasoning; 0 when `Σ w' = 0`.

Every sum is additive over sources, so an orb adds the per-source sums of its `A` (6.8). *Agent sums* are the same sums
restricted to the contributions of agent `a` — its own measured and unmeasured responses (`agentId` = `a`) and its own
in-flight estimate; `estimatedSpeed` and `share_ref` are exactly those of the all-sources sums (the reference set may
hold other agents' responses, 6.2). A sub-agent is an agent of its own. The sums of all agents add up to the set's, and
a board group's sums add its members' (never an average of their values): `liveThinking_a`, `thinkingShare_a`,
`liveThinking_G` and `thinkingShare_G` follow. The `thinking` cases also give each set's, agent's and group's `Σ w`
(`weight`), the tokens generating in the window; the score no longer uses it.

*Model sums* (for live reporting, 11.10) are the same sums restricted to one model: a measured or unmeasured response
counts for its own model, an in-flight estimate for its agent's current model, with `estimatedSpeed` and `share_ref`
exactly those of the all-sources sums. The sums of all models add up to the set's. Cases: `modelWindows` (keyed by the
raw model, the empty string when unknown; reporting adds the raw models that resolve to one id, 11.3).

### 6.10 Work signals

Per agent, from the tool calls in its own file: whether it is going in circles, and whether its recent actions keep
finding something new. Signals appear on the agent's row and tooltip (DESIGN 4); the performance score (6.9) and its
history (6.11) take their tool components from the same actions. `spec/tools/work_signals.py` implements the signals
and checks `spec/fixtures/work-signal-cases.json`; `spec/tools/tool_actions.py` reads the actions from log lines for
`reference.py`, and `spec/fixtures/parser-expected.json` lists them for the files that have them (`actions`).

**Actions.** A parser turns every tool call into an action `(callMs, tool, digest, model)` and the first tool result
of that call into its outcome `(resultMs, failed)`, matched by call id:

| Source | Call | `tool`, `digest` input | Result | `failed` |
| --- | --- | --- | --- | --- |
| Claude (both) | assistant `message.content[]` block `tool_use` (each `id` once per file: a message's lines repeat it) | `name`; `input` | user block `tool_result` with that `tool_use_id` | `is_error == true` |
| Codex | `response_item` `function_call` / `custom_tool_call` | `name`; `arguments` / `input` | `…_output` with that `call_id` | the output's leading JSON object (in the first `input_text` item when `output` is an array) has an integer `exit_code` ≠ 0; unknown when there is no integer `exit_code` |
| omp, Pi, OpenClaw | assistant `toolCall` block | `name`; `arguments` | `toolResult` with that `toolCallId` | `isError == true` |
| Pi, a PI-Desktop transcript | the `tool_call` block of a `tool` row without a parent call, with `completedAt` or `durationMs` (4.13), each `callId` once per file | `name`; `args` | the same block (the row is written after the tool ended) | `isError == true` on the row or the block, or the block's `status` is `error` or `denied` |
| Factory Droid | assistant `message` line, `message.content[]` block `tool_use` (each `id` once per file) | `name`; `input` | user `message` line, block `tool_result` with that `tool_use_id` | `is_error == true` |
| Command Code | assistant `message` entry, `message.content[]` block `tool_use` (each `id` once per file) | `name`; `input` | user `message` entry, block `tool_result` with that `tool_use_id` | unknown (no error flag is written, 4.22) |
| Qianwen Go | `canonical_item` whose `payload.item.kind` is `tool-call`, the original only (`revision` 0 or absent; approval updates repeat the `callId` with a higher revision), each `callId` once per file (4.23) | `toolName`; `input` | the first `canonical_item` of kind `tool-output` with that `callId` | `isError == true`; unknown when `isError` is not a boolean |
| MiniMax Code | an element of a call's `tool_calls` with a string `tool_call_id` and `tool_name` and no `parent_tool_call_id`, each id once per agent (4.24) | `tool_name`; `tool_call_args` | the same element, when its `tool_call_status` is 2 or 3 (the row is written after the step's tools ended) | `tool_call_status == 3` |
| others | — (no actions; no signals, no tool components) | | | |

- A call needs a string id and a string tool name; an id the file already had adds nothing. A PI-Desktop transcript
  keeps its actions when it is replaced (4.13), and with them the ids it had.
- `callMs` is the time (3.1) of the line that holds the call, `resultMs` the time of the line that holds its first
  result (null until one is read). Command Code writes a round's lines after its tools ran, so its `callMs` is the
  end of the response that holds the call (4.22: `message.meta.createdAt`, else the entry `timestamp`); MiniMax Code
  times a call at its step's `endMs` and its result at the step row's time (4.24); PI-Desktop times a call at its
  row's `createdAt` and its result at the row's end `E` (4.13). Qianwen Go times both from the item (4.23): `callMs` is
  the `tool-call` item's `createdAt`, `resultMs` the `tool-output` item's `finishedAt`, each else the event
  `timestamp`. Only the first result of a call counts: a later result with the same id is ignored, and so is a result
  whose id names no call. `failed` is true, false or unknown (Codex and Qianwen Go say nothing sometimes, Command Code
  never); unknown is not a failure.
- `model` is the agent's model (4) right after the call's line is read: the model of the response that issued the
  call (Claude, omp, Pi, OpenClaw, Factory Droid and Command Code name it on the same message; a Codex call precedes
  the usage record that takes the model of the current turn, and a Qianwen Go call precedes its call's usage item, so
  it takes the model of the turn: `turn_started`, `session_meta` or the previous usage item, 4.23; a PI-Desktop tool
  row follows the assistant row that asked for it).

`digest` = the first 16 lowercase hex digits of SHA-256 over the call's input as the file stores it: the UTF-8 text of
a string input (Codex `arguments` and `input` are strings), the raw JSON text of an object or array exactly as it
appears in the line (Claude, Factory Droid, Command Code and Qianwen Go `input`, omp and Pi `arguments`, PI-Desktop
`args`; OpenClaw: in the decoded entry); an absent or null input hashes as empty text. It is computed while the line
is parsed. An assistant line or entry ignored because its key was first seen in another file (4.1 step 2, 4.7 step 2,
4.16 *Calls*, 4.22 step 1) adds no actions, and its results match nothing; neither do lines that copied-history rules
skip (3.5, 4.7, 4.22). Qianwen Go's calls come before the usage item whose key decides which file owns the call, so a
copied thread log adds its calls too (4.23). An OpenClaw assistant entry that is a mirror (4.14) adds no actions: the
runtime that ran the delegated turn records its tools in its own log.

**Storage.** Per agent, the last **64 actions** in file order, each with `tool`, `digest`, `callMs`, `resultMs`,
`failed`, `model` and `seeded`; inputs and outputs are never kept. Lines read while seeding (5) add actions with
`seeded = true`, so the performance score (6.9) is the same before and after a relaunch; the signals ignore seeded
actions, so their list still starts with the file's live lines. The history analysis (6.11) reads whole files and
uses every action, without the cap.

**Signals** of an agent at `nowMs`, over its actions that are not seeded and whose `callMs` is within the last 10
minutes (`recent`), in file order:

- **Looping**: the newest actions repeat the same block of 1, 2 or 3 consecutive `(tool, digest)` pairs at least 3
  times in a row (the same call 3 times; `A B A B A B`; `A B C A B C A B C`), the newest action is less than 120 s
  old, and at least one action of the repeated run failed. The count shown is the number of repeats (the largest over
  the three block sizes). Shown as long as it holds.
- **Repeating**: the same, with no failure in the repeated run (polling, waiting). Shown only in the tooltip.
- **Novelty**: `distinct (tool, digest) in recent ÷ |recent|` when `|recent| ≥ 8`, else none. Shown in the tooltip
  only, as a percentage.
- **Recovered**: an action that failed was followed, within the next 5 actions and 10 minutes, by an action with the
  same `tool` that did not fail. The counts of failed and recovered actions in `recent` are shown in the tooltip.

A signal never changes phase, speed, totals or anything reported (11): it describes behaviour, not quality, and
identical actions can be legitimate (a test re-run after an edit has the same digest when the command is the same).

### 6.11 Performance history

The per-day records of the history analysis (8), the baseline the score card compares with, and the 性能表現 section of
the Usage History window (DESIGN 12). `spec/tools/perf_score.py` implements this section with 6.9.

#### Records

The history analysis (8) reads every whole file (copied lines excluded as 3.5 and 4.7 say; seeding does not apply) and
keeps per local day, source and raw model (the model as logged; the empty string when null) a **record**:

| Field | Meaning |
| --- | --- |
| `n`, `outputSum`, `durationMsSum` | the measured responses (3.3) whose `endMs` falls on the day (local date, as 8), Σ `output`, Σ `endMs − startMs'` |
| `latencyBins` | 64 counts of `firstMs − startMs` over those responses that have both with `firstMs ≥ startMs` (below) |
| `reasonN`, `reasonOutput`, `reasonDurationMsSum` | those with `min(reasoning, output) > 0` of every source but DeepSeek Harness, Command Code and MiniMax Code (6.9 R; Qianwen Go's estimated reasoning counts, 4.23), Σ `min(reasoning, output)`, Σ durations |
| `cacheN`, `cacheInput`, `cacheCached` | those with `input > 0` of every source but Hermes Agent (6.9 H), Σ `input`, Σ `cachedInput` |
| `toolN`, `toolLnSum`, `toolFailed` | the tool calls (6.10) with a result and `0 ≤ d = resultMs − callMs ≤ 15 min`, on the day of `resultMs`, under the action's `model` (the model of the response that issued it); Σ `ln max(d, 50)` (a double); the calls whose `failed` is true |
| `activeMs` | the online union rule (below) |

- A response counts with its final values (after the whole file); one that never becomes measured does not count.
  Responses and calls without a date (8) are left out.
- **Latency buckets.** Bucket `k` of an integer latency `v` (ms) is the number of edges `E_1 … E_63` with `v ≥ E_j`,
  where `E_j = ⌈100 · 2^(j/4)⌉` (integers, so every platform buckets alike: 119, 142, 169, 200, 238, … 4 634 096,
  5 510 899; the fixture's `edges` lists `E_0 … E_64`). So bucket `k` holds `[100 · 2^(k/4), 100 · 2^((k+1)/4))` ms;
  below 119 ms is bucket 0 and from 5 510 899 ms on bucket 63. Cases: `latencyBins`.
- **Completion order.** An agent's responses and calls are taken in the order they complete while its file is read:
  a response at the upsert (4.4) that first makes it measured (final with a valid interval: a Claude message usually
  at its line with `stop_reason`), a tool call when its first result is read; within one line in the order the parser
  emits them (content order; Factory Droid's responses when a read cycle allocates them, 4.16).
- **Online union rule** (this section and live reporting, 11.10). Per agent and per model of the record (history: the
  raw model; reports: the resolved id, 11.3) keep `coveredUntil`, initially none. Each interval `[s, e]` — a measured
  response's `[startMs', endMs]`, a counted call's `[callMs, resultMs]` — taken in completion order adds
  `max(0, e − max(s, coveredUntil))` (`e − s` while there is no `coveredUntil`) to the `activeMs` of the record of the
  day of `e`, then `coveredUntil = max(coveredUntil, e)`. Parallel calls and the time a sub-agent works while the agent
  waits count once, and the sum is computed incrementally; an interval that completes late but started before an
  uncovered gap does not fill that gap, so it can be a little below the exact union the live score uses (6.9).

Cases: `days` (completions in order → records: unmeasured responses, calls over 15 minutes or without a result, the
online rule, a response ending after midnight, a call without a model, a source without separate reasoning).
`spec/fixtures/history-expected.json` → `perf` holds the records of every fixture file (written by `reference.py
--write-history-fixture` from the parsers, so ports check their analyzer end to end; `toolLnSum` within 10⁻⁹).

#### Pooled score

For any set of records of one source — the days of a `(source, model)`, a range, the baseline — add every field
(`latencyBins` bucket by bucket; `toolLnSum` as doubles in record order) and apply 6.9 to the pooled measures:

| Id | Pooled measure | Present when |
| --- | --- | --- |
| T | `outputSum / (durationMsSum / 1000)` | `n ≥ 3` |
| L | `100 · 2^((k + 0.5) / 4)`, the geometric centre of the bucket `k` that holds the `⌈count / 2⌉`-th value in ascending order, `count = Σ latencyBins` | `count ≥ 3` |
| N | `toolN / (activeMs / 60 000)` | `toolN ≥ 3` and `activeMs > 0` |
| R | `reasonOutput / (reasonDurationMsSum / 1000)` | `reasonN ≥ 3` |
| H | `cacheCached / cacheInput` | `cacheN ≥ 3` |
| U | `exp(toolLnSum / toolN)` | `toolN ≥ 3` |
| S | `1 − toolFailed / toolN` | `toolN ≥ 3` |

Ratios, clamps, weights, the formula and the reasons are those of 6.9. The pooled set has a **score only when
`Σ n ≥ 20`**; below that its components are still shown, without a score. Cases: `pooled`.

A record keeps no per-response provenance, so it cannot tell a stated reasoning count from an estimate (6.9
*Estimated R*). The pooled R of Qianwen Go, the only source that estimates reasoning (4.23), is therefore always marked
estimated (DESIGN 12 shows `≈`), even when every response of the set had the provider's count; no other source's pooled
R is.

#### Baseline (比平常)

For an agent with a score: the pooled score of the records of the agent's source and the raw model of its newest
sample response (6.9 *Facts*) whose day lies in `[today − 14, today − 1]` (local dates; today never counts), as the
store last saved them (8: on launch, every 10 minutes, at midnight). None when `Σ n < 20`. Cases: `baseline` and the
first `agents` case.

#### History window

性能表現 (DESIGN 12) over the window's range [`first`, `last`] — of every source, or only of the one source chosen in
its source picker — has one row per `(source, model)` with records in the range: the pooled values (score, `n`,
`tools`, `activeMs`, components) and the daily trend, one point per day of the range: that day's pooled score, null
(a gap) when the day has fewer than 20 responses. Rows are ordered by the source order of section 1, then `n`
descending, then the model's UTF-8 bytes. Cases: `range`.

#### Store

The side table `perf_records` of the history database (8):

```
perf_records(file_id INTEGER NOT NULL, day TEXT NOT NULL, source TEXT NOT NULL, model TEXT NOT NULL,
             n INTEGER NOT NULL, output_sum INTEGER NOT NULL, duration_ms_sum INTEGER NOT NULL,
             latency_bins TEXT NOT NULL, reason_n INTEGER NOT NULL, reason_output INTEGER NOT NULL,
             reason_duration_ms_sum INTEGER NOT NULL, cache_n INTEGER NOT NULL, cache_input INTEGER NOT NULL,
             cache_cached INTEGER NOT NULL, tool_n INTEGER NOT NULL, tool_ln_sum REAL NOT NULL,
             tool_failed INTEGER NOT NULL, active_ms INTEGER NOT NULL, version INTEGER NOT NULL,
             PRIMARY KEY (file_id, day, source, model)) WITHOUT ROWID
```

- One row per day, source and model of the agents of a `files` entry (a log file; an OpenClaw transcript window; a
  Hermes Agent log adds up its agents). `latency_bins` is a JSON array of 64 integers; `version` is the analysis
  version that wrote the row (the file's `files.version`).
- Created if missing every time the database is opened, like `contribution_unpriced` (9.10): `user_version` does not
  change, and older builds ignore the table.
- **Writes**: whenever a file's contributions are saved, the same transaction deletes the file's rows and inserts its
  new ones.
- **Reading**: only rows whose `version` equals the file's `files.version` count; a day's record of a `(source,
  model)` is the sum over files (latency bins per bucket). Rows of files whose logs are gone stay, like their
  contributions. "Clear history" deletes the table with the store.
- **Migration** (analysis version **9**): every open also runs `DROP TABLE IF EXISTS task_records`, the records of the
  retired task score (user's decision, 2026-10-29). Raising the analysis version analyses every log that still exists
  again, which writes its performance rows; days whose logs are gone keep their totals (8) and have no performance data,
  which the History window shows as unavailable (DESIGN 12).
- No content: only the numbers above, and the model as logged, like the per-model rows of the history (8).

## 7. Number formatting (both platforms)

| Value | Display |
| --- | --- |
| `< 10` | one decimal (`4.2`); exactly 0 → `0` |
| `< 1000` | integer (`128`) |
| `< 10 000` | `1.28k` (two decimals) |
| `< 1 000 000` | `12.8k` / `128k` |
| `< 1 000 000 000` | `1.28M` / `12.8M` / `128M` |
| else | `1.28B` / `12.8B` / `128B` (three significant digits, more digits only above 999B) |

A value that rounds up to the next unit uses that unit (`999 700` → `1.00M`, `999 700 000` → `1.00B`). Token counts in
summaries use the same compact form (`1.2M`, `384k`, `2.49B`).
## 8. Daily history

Daily statistics are computed from the complete logs and kept permanently, so they survive tools deleting their own
logs (Claude Code removes transcripts after 30 days by default). Only aggregates — the daily totals below and the
performance records of 6.11 — are stored, never requests, keys in plain text, prompts or content.

Scope: every discovered file of every enabled source with no date filter and no file-count limit (Codex `.jsonl.zst`,
all Gemini roots with legacy `.json`, every omp root including profiles, every Antigravity conversation database
of every store, both WorkBuddy roots, CodeBuddy Code's, Command Code's and every Qianwen Go account's sessions, the rotated logs of every Hermes Agent profile, every Factory Droid session
with its sidecar, every row of Devin's, Qoder IDE's and MiniMax Code's databases, the usage rows of Alma's and every ledger file of OpenBitFun included), plus Codex `archived_sessions` (the sibling of every Codex root) and the whole OpenCode
database. Parsing uses exactly the rules of section 4 (same state machines, dedupe, copied-history rules) over whole
files and complete database reads, in startup order (5; an Antigravity database's time is the newer of its `.db` and
`-wal`, 5.4).

Per local calendar day (date of `endMs`, `YYYY-MM-DD` in the computer's time zone at computation time) and source:
`requests`, `input`, `cachedInput`, `cacheWriteInput`, `output`, `reasoning`, `measuredOutput` and `measuredMs`
(sum of output and widened duration of measured responses, 3.3), `unfinalized` (count), `agents` (distinct agent ids
with at least one response), and per model `requests`, `output`, `measuredOutput` and `measuredMs` (so a model's average speed can be shown). The day's average speed is
`measuredOutput / (measuredMs / 1000)`. The day's total tokens are `input + output` (3.2), added up when they are shown
(DESIGN 4b, item 3) and never stored; a model has no `input` of its own, so it has no total. `peak` is stored only for
days observed live: it is the day's overall `peakToday` (all sources together), repeated on every source row of that
day; a UI shows it only for all sources and combines rows with max, never sum.

A response whose `endMs` is before `0001-01-03T00:00:00Z` or after `9999-12-29T23:59:59.999Z` (only broken timestamps
get there, 3.1, 3.6) has no date, since in some time zone it would fall outside the years 0001–9999: it is left out of
daily history and has no cost (it counts as unpriced, 9.3, 9.6), while it still counts in the live totals.

Incremental cache: for each file keep its identity (path, size, modification time; for an Antigravity database also
the size and modification time of its `-wal`), the 64-bit FNV-1a hashes of the response keys it owns, and its per-day
contributions. On launch and periodically (every 10 minutes and at midnight), unchanged files reuse their
contributions; new or changed files are re-parsed completely, skipping keys owned by any other file (ownership follows
startup order); files that no longer exist keep their contributions. Hermes Agent logs (4.15) are cached by file
identity instead of path: a rotation renames a log without changing it, so it keeps its contributions and keys under
its new name, and the oldest log, which rotation deletes, keeps its contributions like any deleted file. Daily totals
are the sums over files. The history store is versioned: a parser change bumps the version and triggers a full
recomputation that keeps previously stored days for which no logs exist any more (analysis version 13: PI-Desktop's
transcripts, 4.13, which earlier builds stored as files without responses when their folder had been added by hand;
12: the measured attempts of WorkBuddy calls, 4.9, which change their duration and `firstMs`; 11: Grok Build reasoning
counted apart, 4.12; 10: the effort and speed of omp, OpenClaw, Kimi, ZCode, Antigravity and Droid responses,
EXECUTION-MODES; 9: the performance records of 6.11, with `firstMs` (3.3) and the action times (6.10), and the retired
task records dropped; 8: the task records of the retired task score; 7: the unpriced facts of 9.10; 6: the Codex
ordinal rule of 3.5). "Clear history" (settings) deletes the store and recomputes from the current logs.

Factory Droid (4.16): a session's identity adds its sidecar's size and modification time and, for a session with a
`parent`, those of the parent's sidecar, whose counters it subtracts; the history rule of 4.16 makes its contributions a
function of these files alone; a session whose parent sidecar is unreadable is not stored by that analysis and is
analysed again by the next one (4.16 *Own counters*). Adding the source needs no new analysis version: no earlier build
read its files, so the first analysis finds them as new files (this covers the `custom` step of 9.2 too, which in
practice only Droid's ids reach).

Devin (4.17): contributions are kept per CLI session, with the identity of 4.17 *History*. Adding the source needs no new
analysis version either; nor does its `firstMs`, which only the performance records (6.11) use.

Qoder IDE (4.18): contributions are kept per chat session, with the identity of 4.18 *History*; Qoder CLI (4.19) per file,
like Claude. Adding the two sources needs no new analysis version. CodeBuddy Code (4.20): per file, like WorkBuddy; the
source needs no analysis version of its own (version 12 is for the WorkBuddy files that already carry measured
attempts).

OpenBitFun (4.21): contributions are kept per ledger date, with the identity of 4.21 *History*. Adding the source needs
no new analysis version.

Command Code (4.22): per file, like Pi. Adding the source needs no new analysis version.

Qianwen Go (4.23, Windows and macOS): per thread log, like Pi; its `reasoning` totals include the 4.23 length-weighted
estimates, and the day rows keep no mark of which are estimates (6.11 *Pooled score*). Adding the source needs no new
analysis version: no earlier build read its files.

MiniMax Code (4.24): contributions are kept per session, with the identity of 4.24 *History*. Adding the source needs
no new analysis version.

PI-Desktop (4.13): per file, like Pi, whose family the files keep; the project and effort in `pi.sqlite` are not part of
the history. Version 13 is for the files a user location already named. Orca's Codex homes (4.2) need none: their
rollouts are Codex files under more roots, and a rollout an earlier build stored under one name keeps its contributions
when another name of it is read from now on (*Same file*).

Alma (4.25): contributions are kept per database and UTC date, with the identity of 4.25 *History*. A stored date that
lost rows (Alma deletes steps after 30 days) keeps its contributions like a deleted file. Adding the source needs no new
analysis version.

Cost (9.7): every row also has `costMicroUsd` and `unpricedRequests`, every model `costMicroUsd` and
`unpricedRequests`, and every date a `priceVersion`. The cost feature bumps the store version; days kept from an
older store whose logs no longer exist have no cost data (`costMicroUsd` null, `unpricedRequests` null): UIs show
them as unavailable (DESIGN 9), never as 0.

Unpriced facts (9.10) are stored in the side table `contribution_unpriced` of the same database, written with each
file's contributions; older builds ignore it, and readers check its rows against the file's analysis version.

Performance records (6.11) are stored the same way in the side table `perf_records`, per file, day, source and model,
written with the file's contributions; the store upgrade to analysis version 9 drops the retired `task_records` table
(6.11 *Store*).

Network traffic (10.9) is stored in its own table of the same database. It is observed, not derived from logs:
version bumps and recomputations never touch it, and "Clear history" deletes it too.

## 9. Cost

Agent Speed estimates what the counted responses would cost at the providers' official API list prices — the
*API-equivalent* cost (DESIGN 9). Costs are exact integers in US dollars; conversion to the display currency happens
only when a value is shown (9.8). `spec/tools/prices.py` implements 9.1–9.3 and 9.7; `reference.py` uses it for 9.5–9.7
and `--dump-history` / `--dump-today` (`--prices PATH` selects another table); `spec/tools/unpriced.py` implements 9.10
(`reference.py --dump-unpriced`).

### 9.1 Price table

`spec/assets/prices-schema-2.json` is bundled with every build and synced daily from this repository (NETWORK 3). The
*current* table is the higher `version` of the bundled table and the synced copy. Of two tables with the same
`version` a build uses the higher `schema`, wherever it holds tables (the synced copy, the copies of 9.7): the two files
below share their versions. `python3 spec/tools/prices.py` validates it (the same rules apps apply to a download) and
runs its `tests`.

`spec/assets/prices.json` exists only for builds before schema 2 (1.10.0 and earlier), which bundle and sync it: the
same table in schema 1, generated by `python3 spec/tools/prices.py --write-legacy` and never edited by hand. It has
the same `version` and `updated`, no `ultrafastSuffixes` and no `ultrafast` prices, and only the `tests` that such a
build resolves as written (an ultrafast id is unknown there). `prices.py` fails while it is not exactly that file, so
CI catches a stale copy.

| Field | Meaning |
| --- | --- |
| `schema` | `2`. Builds read schemas 1 and 2: schema 1 is the format before `ultrafast` (no `ultrafastSuffixes`, no `ultrafast`, no `periods` in `fast`), kept by stored copies of tables before version 13 (9.7) and by `prices.json`. A table with a higher schema is never used by a build that does not know it. |
| `version` | Positive integer, increased by one with every published change, never reused. |
| `updated` | `YYYY-MM-DD` of the change. |
| `currency`, `unit` | `"USD"`, `"perMillionTokens"`. |
| `providers` | key → `{name, url}`, `url` = the provider's official pricing page. |
| `normalize` | The lists used by 9.2; schema 1 has no `ultrafastSuffixes`. |
| `models[]` | `id` (lowercase, the provider's API id), `provider`, `name`, `status` (`current` · `preview` · `legacy` · `deprecated` · `retired`; retired models stay so that old days keep a price), either `prices` (with optional `tiers`, `offPeak`, `periods`, `fast` and `ultrafast`) or `"free": true`, optional `aliases`, `source` (https URL of the page the prices come from, or an archived copy of it for past prices), `checked` (date it was verified, ≤ `updated`), optional `note`. |
| `unknown[]` | `{match: "exact" \| "prefix", value, reason}`: ids known to have no public price (internal or opaque ids). |
| `tests[]` | `{model, provider?, expect}`: `expect` is a model id (followed by ` fast` or ` ultrafast` when the id selects that mode), `free` or `unknown` (9.2). |

**Price set**: `input` (uncached input), `cachedInput` (cache read; absent → `input`), `cacheWrite` (cache write with
the default lifetime, e.g. Anthropic's 5 minutes; absent → `input`), `cacheWrite1h` (1-hour cache write; absent →
`cacheWrite`), `output` (includes reasoning). Values are USD per million tokens, 0 – 10 000, with at most 6 decimals.
Implementations convert every price to the integer `p = price × 1 000 000` — micro-USD per million tokens, which is
pico-USD per token — by parsing the JSON number as a decimal, or by rounding `price × 1e6` to the nearest integer
(exact for at most 6 decimals).

**Tiers**: `tiers` = `[{above, …the same fields as prices}]`, `above` strictly ascending. The tier with the highest
`above` that is less than the response's `input` (3.2: all input, cached and cache writes included) replaces the
prices for the *whole* response. Thresholds are exclusive: "more than 200 000 tokens" is `above: 200000`, "200 000 or
more" is `above: 199999`.

**Periods**: `periods` = `[{from?, to?, prices, tiers?, offPeak?, note?}]`, at least one bound, never overlapping.
Bounds are UTC instants, `YYYY-MM-DD` (00:00 UTC) or `YYYY-MM-DDTHH:MMZ`; a period covers `from ≤ endMs < to`. A
response whose `endMs` lies in a period uses that period's `prices`, `tiers` and `offPeak` (absent = none) instead of
the model's. Periods carry announced future price changes, earlier prices for old days, promotions, and retired ids
that the provider bills at another model's price. Instants, not local dates, so every computer prices alike.

**Off-peak**: `offPeak` = `{peakUtc, peakWeekdays, offPeakDates?, prices, tiers?}` (DeepSeek bills half price outside
its peak hours). A response is at peak when the UTC date of its `endMs` is not in `offPeakDates`, its ISO weekday (1 =
Monday) is in `peakWeekdays`, and its UTC time of day lies in one of the `peakUtc` windows (`HH:MM-HH:MM`, start
inclusive, end exclusive). Otherwise it uses the `offPeak` prices and tiers.

**Speed modes**: `fast` and `ultrafast` = `{prices, tiers?, periods?}` (schema 1: `fast` only, without `periods`),
their periods `{from?, to?, prices, tiers?, note?}` as above: the prices of a faster service tier (Anthropic's fast
mode, OpenAI's Fast, formerly Priority, and Ultrafast). A response is in the mode its id selects (9.2), else in fast mode when it has `fast` (3.2). The mode's
prices — those of its period covering `endMs`, else its own — are used instead of everything above (periods and
off-peak included). A response in a mode its model has no prices for has an unknown cost: never the cheaper standard
price.

**Free**: `"free": true` — every response of the model costs 0, a known value.

### 9.2 Model resolution

Input: a response's `model` and `provider` (3.2). Result: a priced entry, `free` or `unknown`. No fuzzy matching:
everything these rules do not reach needs an explicit alias.

1. `provider`, trimmed and lowercased, is in `normalize.freeProviders` (local runtimes: `ollama`, `lmstudio`,
   `llama.cpp`, …) and the lowercased model does not end with an entry of `cloudSuffixes` (Ollama Cloud models run
   remotely) → **free**. A base URL is never used: local proxies to paid APIs exist.
2. Missing or empty model → **unknown**.
3. Candidate keys, formed in this order, each one looked up as soon as it is formed; the first hit wins. A key equal to
   an `id` or alias resolves to that entry (`free` when the entry is free); otherwise a key that equals an `exact`
   `unknown` value or starts with a `prefix` one is **unknown** with its reason.

   | Step | Key | Example |
   | --- | --- | --- |
   | exact | remove every `[…]` group, collapse whitespace, trim, lowercase | `claude-opus-5-5[1m]`, `Claude-Opus-5-5` → `claude-opus-5-5` |
   | custom | a key starting with `custom:` (Factory Droid's ids of the user's own models, `custom:<name>-<n>`, 4.16) loses that prefix, then a trailing `-` followed by one or more digits (droid's index), then spaces and `-` at both ends (left by a removed `[…]` group) | `custom:GPT-5.5-[OpenAI-BYOK]-0` → `gpt-5.5`; `custom:Claude-Opus-5.5-Thinking-0` → `claude-opus-5.5-thinking` (→ `claude-opus-5-5` by the steps below) |
   | route | the part after the last `/` | `anthropic/claude-sonnet-4.5` → `claude-sonnet-4.5`; `models/gemini-2.5-pro` |
   | cloud | `<region>.` (from `bedrockRegions`) is removed when a `<vendor>.` (from `bedrockVendors`) follows; a leading `<vendor>.` is removed and then a trailing `-v<N>` or `-v<N>:<M>`; a trailing `@YYYYMMDD` becomes `-YYYYMMDD`, any other trailing `@…` is removed | `us.anthropic.claude-sonnet-4-5-20250929-v1:0` → `claude-sonnet-4-5-20250929`; `claude-opus-5-5@default` → `claude-opus-5-5` |
   | free | the key ends with an entry of `freeSuffixes` (and is longer) → **free**, no lookup | `deepseek-v4.1-flash-free`, `…:free` |
   | variant | remove entries of `variantSuffixes` at the end, repeatedly | `gpt-5.5:nitro:exacto` → `gpt-5.5` |
   | rewrite | the first `rewrites` entry whose `prefix` starts the key replaces that prefix with `to` | `duo-chat-sonnet-5-5` → `claude-sonnet-5-5` |
   | speed | a key ending with an entry of `fastSuffixes`, else of `ultrafastSuffixes`, loses it and selects fast or ultrafast mode (9.1) for this and every later step: a hit on an entry with that mode's prices is priced in that mode, a hit on an entry without them is **unknown** yet still names that entry (11.3) | `claude-opus-5-5-fast` → `claude-opus-5-5` (fast); `gpt-6.2-sol-ultrafast` → `gpt-6.2-sol` (ultrafast); `claude-sonnet-5-5-fast` → unknown, entry `claude-sonnet-5-5` |
   | date | for keys starting with an entry of `dateSuffixPrefixes`, remove a trailing `-` and 8 digits | `claude-sonnet-4-5-20250929` → `claude-sonnet-4-5` |
   | modifier | for the first `modifierSuffixes` entry whose `prefix` starts the key, remove its suffixes at the end repeatedly, as long as more than the prefix remains | `claude-opus-5-thinking-max` → `claude-opus-5`; `gemini-3.1-pro-high` → `gemini-3.1-pro` |
   | dotHyphen | for keys starting with an entry of `dotHyphenPrefixes`, replace every `.` by `-` | `claude-opus-4.8` → `claude-opus-4-8` |

4. No hit → **unknown**.

The lists are data, so a synced table can extend them. The rules are scoped on purpose: elsewhere a date or suffix is
a different model at a different price (`gpt-4o-2024-05-13` $5/$15 vs `gpt-4o` $2.5/$10, `mistral-large-2411` vs
`-2512`, `qwen3-max`, `gpt-5.5-pro`), so none of those is stripped; `-fast` and `-ultrafast` are tried only after the
full id (so `grok-4-fast`, a model of its own, matches first) and never fall back to the standard price. They name a
service tier of the model, not another model: OpenCode and Factory Droid offer OpenAI's tiers as ids of their own
(`gpt-6.2-sol-fast` asks for Fast, `-ultrafast` for Ultrafast), Anthropic's fast mode as `-fast`.
`-latest` and display names (`Gemini 3.1 Pro (High)`) resolve only through aliases. The validator checks that every
id and alias resolves to its own entry, so a rule can never shadow an alias. Examples: `spec/fixtures/price-cases.json`
`resolve` and the table's `tests`.

### 9.3 Response cost

Billed token classes of a response (3.2):

- `uncached = max(0, input − cachedInput − cacheWriteInput)`
- `cacheRead = cachedInput`
- `write1h = min(cacheWrite1hInput, cacheWriteInput)`, `write = cacheWriteInput − write1h`
- `output` (reasoning included; every source counts reasoning inside `output`)

Each class is clamped to 100 000 000 tokens (no real response comes near; it keeps the sum below 2^63 with prices up
to 10 000 USD per million tokens).

With the price set of 9.1 — the prices of the response's speed mode, else the period covering `endMs`, then its
off-peak prices when `endMs` is off-peak, then the tier chosen by `input` — in 64-bit integers:

```
costPicoUsd  = uncached·p_input + cacheRead·p_cachedInput + write·p_cacheWrite + write1h·p_cacheWrite1h + output·p_output
costMicroUsd = (costPicoUsd + 500 000) div 1 000 000          (half up)
```

`costMicroUsd` is *the* cost of the response everywhere — live rate, today, history, CSV — so every total is a sum of
integers and any grouping (per file, day, source, model) gives the same number. Free → 0. Unknown → no cost (null),
never 0: it is counted in `unpricedRequests` instead. A response without a date (8) has no cost either. The cost is
computed when a response is emitted and again when an update replaces it (4.4), with the table of its date (9.7);
periods and off-peak hours follow its `endMs`. Cases: `spec/fixtures/price-cases.json` `cost` (fixture tables) and
`bundled.cost` (the real table of 9.1, each at a fixed `at`).

### 9.4 Subscriptions

Settings can mark sources as used through a subscription (DESIGN 9). Costs of every source are always computed and
stored; marks apply only when values are shown: with `includeSubscriptions` off (the default) every displayed cost
(live, today, orb, board, history totals) sums only the *billable* sources, the ones not marked; with it on, all
sources. A mark is a current setting, not data: changing it rewrites nothing.

### 9.5 Live cost rate

The money unit of the orb, menu bar and dashboard (DESIGN 9) and a board's 費用 (DESIGN 2c). Window, intervals and
estimates are those of 6.3.

- Measured: for every measured response with a known cost, `costMicroUsd * overlap(interval, [start', end]) /
  (end - start')`.
- Estimated: for every unmeasured response and every in-flight agent that 6.3 estimates, with the same `secs`
  (`overlap / 1000`), add `costRate(a) * secs`. `costRate(a)` = Σ `costMicroUsd` / Σ widened duration (seconds) over
  the responses of `a`'s *reference set* that have a known cost; the reference set is the set 6.2 used for
  `estimatedSpeed(a)` (the agent's up to 3 most recent measured responses within 10 minutes, else the model's up to 10
  within 30 minutes, else the source's). No cost estimate when none of them has a known cost.
- `liveCost = (measured + estimated) / (W / 1000)` micro-USD per second.
- `liveCostKnownShare` = the output tokens of 6.3 (measured and estimated) that carry a known cost ÷ all of them (1
  when there are none): a measured response counts when its cost is known, an estimate when `costRate` exists.
- Per source: the same formula restricted to the source's responses and agents. Both values are additive over
  sources, so an orb or a board (6.8) and the billable sum (9.4) add per-source values:
  `knownShare = Σ known tokens / Σ tokens`.
- No per-agent or per-group form: boards show only the cost of their sources (DESIGN 2c; user's choice, 2026-10-28,
  the per-row and tooltip costs are retired), and nothing else shows a live cost per agent, so the engine keeps none.
- The money value never drives heat, tiers, titles, peaks or `newPeak`; those follow the token metric.

Engine cases with `liveCost` in `spec/fixtures/engine-cases.json` give responses their `costMicroUsd` directly.

### 9.6 Today

- `today.costMicroUsd`: Σ `costMicroUsd` of today's responses with a known cost, as recorded (unfinalized ones
  included, so it is a lower bound like `output`).
- `today.unpricedRequests`: today's responses without a known price.
- Both per source, and per model for breakdowns. The dashboard's today cost equals the history's row for today
  (Factory Droid: up to the split of a session's tokens between its calls, 4.16).
- `today.unpricedFacts`: per source, the unpriced facts of today's responses (9.10 *Live*), for Settings → Cost.

### 9.7 Day binding and history

Each day reads like a bill: it keeps the prices that applied to it.

- **Binding**: the history store keeps `date → table version` for every local date that has been priced. The first
  time a response of a date is priced (by the engine or by the history analysis), the date is bound to the current
  table version. A binding never changes afterwards — not when a newer table arrives, not when a changed file is
  re-analysed, not on a full recomputation after a store version bump.
- **Pricing a response of date `d`**: with the table bound to `d` (its periods and off-peak hours apply by `endMs`). If that table
  cannot price it (`unknown`), the current table is used instead (*late pricing*): a new model added to the table later
  fills in the days before, while a price that was known never changes. Still unknown → unpriced.
- A price change in a new table therefore shows from the next day on (today stays bound); a change announced in
  advance takes effect on time when the bound table already carries it as a period.
- **Re-analysis**: per-day contributions of a re-analysed file are recomputed with these rules, so they are a pure
  function of the file's responses, the bindings and the stored tables. When the current table changes (a new
  version, or its version in a higher schema, 9.1), every file whose stored contribution has `unpricedRequests > 0`
  is re-analysed (as if it had changed), and the engine re-prices today's unpriced responses; it keeps the
  normalized usage of today's unpriced responses (at most 10 000) for that, with their `model`, `provider`, `fast`
  and `endMs`.
- **Storage**: the store keeps a copy of every table version that a binding references (deleted when no binding
  references it). A binding whose table is missing or invalid is replaced by the current version (logged). Of two
  copies of one version the higher schema is used (9.1), so after an update from a build before schema 2 its copy of
  such a version gives way to the schema 2 one. "Clear history" deletes bindings and tables with everything else.
- **Rows** (section 8): per date and source `costMicroUsd` (Σ known costs) and `unpricedRequests`; per model the same
  two; `priceVersion` = the date's binding (repeated on each row of the date); the unpriced facts (9.10). Subscription
  marks are not stored.
- Fixtures: `spec/fixtures/history-expected.json` `prices` (the fixture tables, the highest version current, and the
  bindings to load before the analysis) and `spec/fixtures/price-cases.json` `days` (among them a model that only a
  newer table prices: `mimo-v2.6-pro` of a custom provider, issue #20).

### 9.8 Display currency

Costs are stored and summed in micro-USD. A shown amount is `costMicroUsd / 1 000 000 × rate(currency)`, with the
latest accepted daily rate (NETWORK 4; USD = 1). History days are converted with that same latest rate, not the rate
of their own day: a range total then always equals the sum of its days, switching currencies changes no stored data,
and no historical rates are needed. The UI states the rate date (DESIGN 9). Rounding and formatting are DESIGN 9.

### 9.9 Known approximations

- List prices only: subscriptions, free tiers and credits, enterprise discounts, batch and flex tiers, regional or
  data-residency surcharges (for example Bedrock regional endpoints and Vertex regions, +10 % on newer Claude models)
  and taxes are not modeled.
- Charges that are not tokens of a recorded response are not counted: web search and fetch requests, code execution,
  grounding, cache storage per hour, image and audio inputs priced differently from text.
- Calls an agent does not record (titles, compaction summaries, classifiers; 4.x approximations) are missing, so costs
  are lower bounds, like tokens. Unfinalized Claude Desktop responses count with their recorded usage (complete input,
  partial output).
- Only Claude Code separates 1-hour cache writes; every other source prices all cache writes at `cacheWrite`
  (OpenAI's 12-hour writes, 2.5× input, are priced as its 30-minute writes, 1.25×).
- Speed modes (9.1) are known only from Claude Code's `usage.speed` and from ids that name them (`-fast`,
  `-ultrafast`); OpenAI's Fast and Ultrafast tiers selected in Codex are priced at standard rates. US-only inference
  (`usage.inference_geo == "us"`, 1.1× on newer Claude models) is not applied.
- DeepSeek's off-peak rule needs the list of Chinese public holidays in `offPeakDates`; weekend make-up workdays are
  treated as off-peak. Qwen's implicit-cache price (20 % of input) is used for every cache read, explicit caching
  (10 %) is not distinguished.
- A tier is chosen by the normalized `input`; for Gemini CLI that includes tool-use prompt tokens.
- OpenCode and omp record their own cost; it is not used, so every source follows one rule (resellers such as
  OpenCode Zen sometimes charge other prices than the original provider).
- Models behind a user's own proxy or router are priced by the model name the agent logged; opaque names stay unknown.
- WorkBuddy bills in credits, which are not used; calls through its routing slots stay unpriced unless the stream names
  the model it chose (4.9).
- Factory Droid's Factory credits are not used either. Its per-call tokens are allocated from session counters (4.16),
  so the tier a call is priced in can differ from the provider's bill; the user's own models price only when their
  name, after the `custom` step of 9.2, is a model id or alias of the table.

### 9.10 Unpriced diagnostics

Why responses have no price, shown on this computer only (DESIGN 9 *Unknown prices*). Nothing of it is reported:
section 11, `spec/REPORTING*.md` and `spec/report-schema.json` are unchanged, and raw model names leave the app only in
text the user copies. `spec/tools/unpriced.py` implements this section and checks `spec/fixtures/unpriced-cases.json`
(written by `spec/tools/unpriced_cases.py`, expectations by hand); both apps run the same cases.

**Facts.** Every response without a known cost (9.3) is an *unpriced fact* `(model, provider, fast)` counting its
requests (`requestCount` where a source records one, else 1): `model` is the response's model *trimmed* (4.9; missing
→ the empty string), `provider` its provider (3.2; null when missing or empty), `fast` its fast flag (3.2). Equal facts
add up. A free response (cost 0) is never a fact, and days kept without cost data (8) have none. Trimming does not
change the resolution (9.2 trims and collapses whitespace itself), so a fact has the reason of each of its responses.

**Reason.** Computed from `(model, provider, fast)` with the *current* table (9.1) every time it is shown, never stored,
so a model that a newer table prices leaves the list by itself (late pricing, 9.7). The resolution of 9.2 decides:

| Reason | When | `canonical` |
| --- | --- | --- |
| `noModel` | step 2: the model is empty | null |
| `unpriceable` | a candidate key equals or starts with a value of the table's `unknown[]`; that entry's `reason` is the fact's *rule* | the key that matched |
| `noFastPrice` | a candidate key hits a priced entry without the prices of the speed mode that applies (9.1): fast or ultrafast selected by the `speed` step, else fast by the fact's `fast` | the key that hit |
| `notInTable` | no candidate key hits (step 4) | the `exact` step key; null when it is empty (`[proxy]`) |
| `noDate` | live only: the response's `endMs` has no date (8), whatever its model | null |
| *priced now* | the current table prices the fact (free included): no reason, it counts in `pricedNow` | — |

`Index.diagnose` in `prices.py`; cases `diagnose` (each also checks that the reason is null exactly when 9.3 prices the
response). Router and internal labels (`neko-model-*`, `codex-auto-review`, WorkBuddy's routing slots, …) stay
`unpriceable`: the table never maps them to a similar model's or a source's default price.

**History store.** A side table of the history database (section 8) keeps the facts of every stored contribution:

```
contribution_unpriced(file_id INTEGER NOT NULL, day TEXT NOT NULL, source TEXT NOT NULL, model TEXT NOT NULL,
                      provider TEXT NOT NULL, fast INTEGER NOT NULL, requests INTEGER NOT NULL,
                      version INTEGER NOT NULL, PRIMARY KEY (file_id, day, source, model, provider, fast)) WITHOUT ROWID
```

- Created if missing every time the database is opened, like `day_traffic` (10.9). The schema version
  (`user_version`) does not change, so older builds keep opening the store; they ignore the table.
- A row is one fact of one contribution (an entry of `files` — a log file or a database session such as OpenCode's
  or ZCode's — day, source): `model` trimmed (empty when none), `provider` the provider or the empty string for null
  (3.2 never yields an empty provider), `fast` 0 or 1, `requests` ≥ 1, `version` the analysis version that wrote it
  (the file's `files.version`).
- **Writes**: whenever a file's contributions are saved, the same transaction deletes the file's side rows and inserts
  the facts of each of its contributions. A contribution without unpriced responses has no rows. Re-analysis after a
  table change (9.7) rewrites them with the file.
- Adding the table raised the analysis version to **7**, so every file whose logs exist is analysed again and fills
  it. Contributions kept from files whose logs are gone get no rows; *Reading* derives theirs.
- An older build that re-analyses a file rewrites `contributions`, `contribution_models` and `files.version` (its own,
  lower version) but leaves the side rows: their `version` no longer matches, so readers ignore them until a build
  with this table analyses the file again (it does, since the version differs).
- "Clear history" deletes the table with the store.

**Reading** (cases `read`), for each stored contribution (file, day, source):

1. `unpriced_requests` null (no cost data, 8): no facts; its `requests` count as `noCostData`.
2. `unpriced_requests` 0: no facts; stray side rows are ignored.
3. The contribution's side rows are *valid* when there is at least one, every row has `version` = the file's
   `files.version` and `requests` ≥ 1, and their `requests` add up to `unpriced_requests`. Valid rows are the facts
   (rows equal after trimming the model add up).
4. Otherwise the facts are *derived* from `contribution_models`: in the order of the models' UTF-8 bytes, each model's
   `unpriced_requests`, at most what is still left of the contribution's `unpriced_requests`, becomes the fact
   `(trimmed model, null, false)`; what is left after the last model becomes `("", null, false)`. The contribution's
   `unpriced_requests` count as `derived`: provider and fast flag are unknown, so the reason is computed as if there
   were none (a Fast response can then read as priced now).

Side rows without a contribution row are ignored. A day's facts per source are the sum over its contributions, and
add up to its stored `unpricedRequests`.

**Live** (cases `live`): the engine's today (6.6, 9.6). The day ledger keeps per source the requests of today's
responses without a known cost per `(model, provider, fast, noDate)`, added and removed with each response like every
other today tally, so replacements (4.4) and re-pricing (9.7) move them; it restarts at zero at the day change.
`noDate` is true for a response whose `endMs` has no date (8; such a response belongs to today when
`endMs ≥ todayStartMs`), and such a fact is always `noDate`, never the reason of its model. The live view has one
part per source with today's responses: `requests` = today's requests of the source, its facts, `noCostData` and
`derived` 0. Settings → Cost shows it (DESIGN 9); the History window never does (its today comes from the store).

**Rows** (cases `reports`). A *view* takes *parts* — per (day, source) the requests, `noCostData`, `derived` and facts —
whose day lies in [`first`, `last`], for one source or all, without the sources the window excludes as subscriptions
(9.4, exactly as its costs). The History window's parts are the stored days (today included) after *Reading*; the live
view's single day is the engine's.

- Per source with at least one part in the view: `requests`, `noCostData`, `derived` (Σ over its parts), `unpriced`
  (Σ of its facts) and `pricedNow` (Σ of its facts the current table prices).
- A *row* gathers the facts of one (source, model, provider, fast, noDate) that have a reason: `reason`, `canonical`,
  `rule` (only for `unpriceable`), `requests` (Σ), `first` and `last` (the earliest and latest day of its facts).
- Order: sources by `unpriced` descending, then the order of section 1; a source's rows by `requests` descending, then
  the model's UTF-8 bytes, then provider (null first, then UTF-8 bytes), then `fast` (false first), then `noDate`
  (false first).
- Per source, Σ rows' `requests` + `pricedNow` = `unpriced`; over the view Σ `unpriced` equals the History window's
  `history.unpricedNotice` count (Σ stored `unpricedRequests`) and, live, today's `unpricedRequests` (9.6).

**Text** (`history.unpricedModels.copy`; cases `reports` `expect`, byte-identical on both platforms). UTF-8 without
a byte order mark; every line ends with LF:

```
Agent Speed unpriced diagnostics 1
app version=<app version> platform=<macos | windows> os=<os>
prices version=<current table version> updated=<its updated date>
range view=<view> first=<date> last=<date> days=<n> source=<source id | all> excluded=<ids | none>
source id=<id> requests=<n> unpriced=<n> pricedNow=<n> noCostData=<n> derived=<n> rows=<n>
row source=<id> reason=<reason> requests=<n> first=<date> last=<date> fast=<bool> model=<text> provider=<text> canonical=<text> rule=<text>
total requests=<n> unpriced=<n> pricedNow=<n> noCostData=<n> derived=<n> rows=<n>
```

- `1` is the format version: any change of lines, fields or their order raises it.
- One `source` line per source of the view in the order of *Rows*, each followed by its `row` lines; `total` sums the
  source lines (`rows` = the number of rows). A view without parts has only the header lines and `total`.
- `os`: `macos-<major>` (`macos-26`), `windows-11` (build ≥ 22000) or `windows-10`. The reference prints
  `platform=reference` with its own OS; the app version is the build's (`VERSION`).
- `view`: the History window's range — `today`, `yesterday`, `7d`, `30d`, `90d`, `year`, `all`, `custom` — or `live`.
  `first` and `last`: the resolved range (live: today); `days` = `last − first + 1`. `excluded`: the excluded sources
  in the order of section 1 joined by `,`, else `none`. Source ids are those of section 1.
- Numbers: decimal integers without separators. `<bool>`: `true` or `false`. Dates: `YYYY-MM-DD`.
- A `<text>` is `null` or a double-quoted string (cases `quote`): a lone surrogate becomes U+FFFD; a *path-like*
  value (except `rule`, which comes from the table) becomes `<path>`; more than 120 Unicode scalars keep the first 120
  followed by `…` (U+2026); then `"` and `\` are written `\"` and `\\`, U+0008, U+0009, U+000A, U+000C and U+000D
  `\b`, `\t`, `\n`, `\f` and `\r`, every other character of U+0000–U+001F, U+007F–U+009F, U+2028 and U+2029 `\u`
  with four lower-case hex digits, and everything else as is. *Path-like* (ASCII letters compared in lower case):
  starts with `/`, `\`, `~` or `file:`, or with a letter, `:` and `/` or `\`, or contains `/users/`, `\users\` or
  `/home/`.
- The text names no path, project, agent, session or file and holds no prompt or content: model ids as logged
  (path-like ones redacted; an empty model is `""`, *no model metadata*), providers, the table's rule texts, dates
  and counts.

**Command line.** `reference.py --dump-unpriced [--days N | --first YYYY-MM-DD --last YYYY-MM-DD | --live]
[--source ID] [--prices PATH]` prints the text over every log on this computer: the daily history (8; the reference
keeps no store, so every day is priced with the given table), or with `--live` today's engine responses (the rows of
`--dump-today`). `--days N` (default 30) is the last N local days with today; N = 1, 7, 30 and 90 print the views
`today`, `7d`, `30d` and `90d`, other values `custom`; `--first`/`--last` print `custom`. Both probes take the same
options and print the same text from their own history analysis — written to a store (in memory, or
`--history-store PATH`) and read back through *Reading* — and their own engine; only the `app` line differs.
`--dump-history` rows carry the day's facts as `unpriced` (`[{model, provider, fast, requests}]`, in the fact order
of *Rows*; `[]` when none); `spec/fixtures/history-expected.json` checks them.

**Recovery** (what changes once a missing price or alias is published; issue #20):

- *New requests* are priced with the current table, which the app has as soon as a build bundles it or the daily sync
  fetches it (NETWORK 3). A day's binding (9.7) keeps the prices it was first priced with; a request its bound table
  cannot price takes the current table.
- *Stored history*: when the current table version changes, every file whose stored contribution has unpriced
  requests is analysed again and the newly known prices fill in its days; a price that was known never changes. Days
  whose logs are gone cannot be re-priced: their facts show as `pricedNow`, not as rows. Nothing is estimated: a
  request is priced only through an exact table entry or alias (9.2).
- *Reporting*: reports carry increments only and history is never sent (11). A live response priced later adds its
  cost once to a later report (11.4, while its key is counted); the `unpricedRequests` increment it already added
  stays, as `unpricedRequests` never decreases; a built report is never resent. The receiver's past numbers
  therefore never change, and no request or cost is counted twice.

## 10. Network traffic

Agent Speed also measures network traffic: the whole computer's live upload and download speed, and how many bytes
each source (and, where it can be told apart, each agent) sends and receives. Only byte counts are read — never
content, addresses, ports or host names — and nothing leaves the computer. Display rules are DESIGN 10; the Windows
helper service is `spec/WINDOWS-SERVICE.md`. `spec/tools/traffic.py` implements 10.4–10.9 and 10.11 (10.5 and 10.6
from recorded process tables and agent activity) and checks `spec/fixtures/traffic-cases.json`; both apps run the same
cases through their own sampler-independent core.

### 10.1 Vocabulary

| Term | Meaning |
| --- | --- |
| `rx` / `tx` | Bytes received (download, ↓) / sent (upload, ↑). Unsigned 64-bit counters, deltas and totals in bytes. |
| Machine traffic | Bytes on the computer's physical network interfaces (10.2), all programs together. Includes protocol headers and VPN encryption overhead. |
| Process traffic | Bytes of one process's TCP and UDP sockets that do not go over loopback (10.3), tunnel interfaces included: transport payload, including TLS and QUIC framing, excluding IP/TCP headers. |
| Agent process | A process that runs a source (10.5). Its *tool processes* are all its descendants that are not agent processes themselves. |
| Self / tools | A source's traffic is split into `self` (its agent processes) and `tools` (their tool processes). |
| Agent traffic | Traffic attributed to one agent tree (6.7) by 10.6; best effort. |

### 10.2 Machine counters

Read on every sampling tick (10.4), cumulative 64-bit counters per interface.

- **macOS**: `sysctl {CTL_NET, PF_ROUTE, 0, 0, NET_RT_IFLIST2, 0}`, `RTM_IFINFO2` messages, `if_msghdr2.ifm_data`
  (`struct if_data64`: `ifi_ibytes`, `ifi_obytes`). Not `getifaddrs`, whose `if_data` counters are 32-bit and wrap
  every 4 GiB (34 s at 1 Gbit/s). One call costs ≈ 0.14 ms (measured, 40 interfaces). Since at least macOS 26 the
  values an unprivileged process sees move in steps of 1 KiB (observed on macOS 27.0.1: every counter is a multiple of
  1024), which is below display precision. Counted interfaces: the BSD names of `SCNetworkInterfaceCopyAll()` (the
  hardware ports of System Settings → Network: Wi-Fi, Ethernet, Thunderbolt, USB and iPhone tethering, …) except
  interfaces of type Bridge, Bond and VLAN (their member or parent interfaces already carry the bytes), and only while
  `IFF_UP` and `IFF_RUNNING`. The list is refreshed on a SystemConfiguration network-change notification and every
  60 s. Not counted: `lo0`, `utun*`/`ipsec*`/`ppp*` (VPN tunnels: the tunnelled bytes are counted once, encrypted, on
  the physical interface), `awdl0`/`llw0` (AirDrop and other peer-to-peer links), `bridge*`, `vmenet*`/`feth*` (virtual
  machines, whose internet traffic leaves through a physical interface), `anpi*`, `gif0`, `stf0`.
- **Windows**: `GetIfTable2Ex(MibIfTableNormal)` rows with `InterfaceAndOperStatusFlags.HardwareInterface` set and
  `FilterInterface` and `EndPointInterface` clear, `Type` not `IF_TYPE_SOFTWARE_LOOPBACK` or `IF_TYPE_TUNNEL`,
  `TunnelType == TUNNEL_TYPE_NONE`, `OperStatus == IfOperStatusUp`; `InOctets` / `OutOctets`. This excludes NDIS
  filter-module duplicates of the same adapter, Hyper-V/WSL/VMware virtual adapters, WAN miniports (VPN), Bluetooth
  PAN and Teredo/6to4/IP-HTTPS tunnels (verified against `Get-NetAdapter -IncludeHidden` on the test machine). The
  table decides the counted set; between table reads each tick reads only the counted rows, one `GetIfEntry2` per
  `InterfaceLuid` (10.10). The table is read again every 10 s and as soon as a counted row fails or is no longer up.
- An interface is identified by its BSD name (macOS) or `InterfaceLuid` (Windows).

Machine counters need no permission and work whether or not process traffic is available.

### 10.3 Process counters

- **macOS**: one long-running child process
  `/usr/bin/nettop -P -L 0 -s <interval> -x -n -t external -t undefined -J bytes_in,bytes_out` (interval 10.10). `nettop` ships
  with every macOS since 10.7 and carries Apple's private `com.apple.private.network.statistics` entitlement, which a
  third-party app cannot obtain; it is the only supported way for an unprivileged app to read every process's
  counters. Requirements, all verified on macOS 27.0.1 (M5 Pro):
  - **stdin** must be an open pipe that is never written (or a terminal). With `/dev/null` nettop busy-loops at
    ≈ 120 % of a core.
  - **stdout and stderr** must be a pseudo-terminal (`openpty`), and it must be the child's **controlling terminal**
    (new session, `TIOCSCTTY`). On a pipe, nettop buffers its output until it exits, so no sample arrives while it
    runs; without a controlling terminal, a crashed parent leaves nettop spinning at ≈ 126 % of a core instead of
    receiving SIGHUP.
  - Environment `LC_ALL=C`; the child is in its own process group and is killed with the app.
  - Output: each sample starts with a header line beginning with `,` (`,bytes_in,bytes_out,`); every following line
    until the next header is `<name>.<pid>,<bytes_in>,<bytes_out>,`. The pid is the digits after the last `.` of the
    first field (names are the 15-character kernel name and may contain `.` and spaces; they are never used). Columns
    are located by header name; a line that does not parse is skipped. Values are plain integers (`-x`).
  - Semantics: per-process totals since the process started, including connections that already closed (a process
    that opened three connections one after another showed one growing total), TCP and UDP. An exited process stays
    in the output for 2–3 samples with its final totals, so its last bytes are not lost at 1 Hz.
  - **Interface types** (`-t`): nettop gives every socket the type of the interface it last sent through (the
    kernel's `inp_last_outifp`), not of an interface it is bound to as its help text says: `wifi`, `wired`,
    `loopback`, `awdl`, `expensive`, `undefined` (no outgoing interface yet, or one of no defined type), and
    `external` (every defined type except loopback). Tunnel interfaces (`utun*`, `ipsec*`) have no defined type, so
    the traffic of a program behind a TUN-mode proxy or a VPN is `undefined`, a sibling of `external`, not part of
    it. Several `-t` add up, and nettop lists each socket once even when it matches more than one: a process with
    sockets in both views showed the same total under `-t external -t undefined` as with no `-t`, not the sum of
    the two views. The pair therefore selects every socket except loopback ones. Measured on macOS 27.0.1
    (2026-10-28, issue #35), per-process totals (received + sent) in each view:

    | Transfer | no `-t` | `external` | `undefined` | `loopback` | `external` + `undefined` |
    | --- | --- | --- | --- | --- | --- |
    | `curl` download over Ethernet, 9.0 MB | 9.0 MB | 9.0 MB | 0 | – | 9.0 MB |
    | UDP sent through a tunnel interface (`utun4`), 283 KB | 283 KB | – | 283 KB | – | 283 KB |
    | `curl` through a local HTTP proxy on `127.0.0.1`, 7.0 MB: `curl` | 7.0 MB | – | 0 | 7.0 MB | 0 |
    | the same, the proxy process | 14.0 MB | 7.0 MB | 0 | 7.0 MB | 7.0 MB |

    With `-t external` alone (until 1.4.1) a program behind a TUN-mode proxy or a VPN had no traffic at all. Loopback
    stays excluded (local model servers, MCP servers, an app's own client and server): 40 MB a test process moved
    over `127.0.0.1` were listed neither by `-t external` nor by the pair.
  - **Counted once**: a byte counts for the process whose socket carried it. Behind a TUN or VPN, the agent's own
    socket counts (`undefined`); the tunnel's encrypted packets count for the tunnel's process (a proxy core such as
    mihomo, a VPN app's network extension) or for no process (the kernel's IPsec), which is not an agent process
    and so belongs to no source (10.5), and the machine counters (10.2) count only the physical interface. Through a
    local HTTP or SOCKS proxy, the agent's socket goes only over loopback and is not counted; the proxy's outgoing
    socket counts for the proxy process, which belongs to no source either (10.12). Windows counts the same set: its
    helper drops loopback addresses only, whatever the interface (WINDOWS-SERVICE 3, step 5).
  - `-d` (delta mode) is not used: its first sample is neither a delta nor a total, and deltas are computed by the app
    anyway (10.4). One-shot runs (`-L 1` every second, as some monitors do) cost ≈ 50 ms of CPU each (5 % of a core at
    1 Hz) versus ≈ 16 ms per sample when streaming.
  - Health: no complete sample for 10 s, an exit, or 10 consecutive unparseable samples → restart after 1, 2, 4 … 60 s;
    5 restarts within 10 minutes → `processTraffic = unavailable(sampler)` until the next app launch or a manual retry.
    `/usr/bin/nettop` missing or not executable → `unavailable(sampler)`.
  - The private `NetworkStatistics.framework` (what nettop and Activity Monitor use) is not used directly: private
    API, private entitlement, unversioned kernel structures.
- **Windows**: the traffic helper service (`spec/WINDOWS-SERVICE.md`): per (pid, create time) cumulative `rx`/`tx`
  since the service first saw the process, for the processes of the user's session, plus the service `epoch`.
  Unavailable states: `helperNotInstalled`, `helperStopped` (could not be started), `helperOutdated`, `helperDenied`,
  `helperError`.
- **Process identity** everywhere is (pid, start time): macOS `proc_pidinfo(PROC_PIDTBSDINFO)` `pbi_start_tvsec/usec`;
  Windows `GetProcessTimes` creation time, which equals the helper's `createTime` (both are the kernel's process
  create time). A counter row whose identity does not
  match the app's process table entry for that pid is ignored for that sample.

### 10.4 Sampling and deltas

Sampling runs while `trafficEnabled` is on (DESIGN 10, default on). All times below are monotonic except where a local
date is needed.

1. **Tick**: every 1000 ms the app reads the machine counters (10.2), refreshes its process table (10.5) when 10.10
   says so and applies the newest process-counter sample (nettop's latest complete sample, or a helper snapshot when one
   is due). Sample time = the tick's time.
2. **Delta** of one counter key (interface, or process identity) between consecutive values `prev` → `cur`:
   - `cur ≥ prev` → `d = cur − prev`;
   - `cur < prev` (counter reset: interface re-created, helper restarted, nettop restarted) → `d = 0` and the new value
     becomes the baseline;
   - `d` greater than `12.5 GB/s × Δt` (100 Gbit/s) → treated as a reset (`d = 0`).
3. **First sight** of a key. Interfaces: always a baseline (`d = 0`; an interface that comes up may carry older
   counts). Processes: in the **first sample of a stream** every process is a baseline, so processes that were running
   before sampling started never add a burst. A stream starts at launch, when sampling is turned on, when nettop is
   started again after a failure, and on every new connection to the helper (WINDOWS-SERVICE 4); restarting nettop
   for an interval change (10.10) continues the stream. A process that first appears later in a running stream has
   `d = cur`: nettop lists a process only once it has used the network and the helper only after its first counted
   event, so all of it is new (a short tool run is not lost).
4. **Disappearance**: a key absent from three consecutive samples is forgotten (its last delta was already counted).
5. **Gaps**: when `Δt > 15 s` (sleep, a stalled sampler) the deltas are still added to totals — the bytes are real —
   but not to the live-rate series, and the rate window (10.7) restarts.
6. **Day**: a delta belongs to the local date of its sample time; deltas after local midnight start the new day.
7. **Continuing a stream** across a nettop restart keeps the process baselines: nettop reports totals since process
   start, so the first sample of the new child continues the same counters.

### 10.5 Attribution: processes → sources

The app keeps a **process table** of the current user's processes (on Windows: of the app's session), refreshed on the
ticks 10.10 gives: pid, parent pid, start time, executable path and, only for script hosts (`node`, `bun`, `deno`,
with or without `.exe`), Python hosts (`python`, `pythonw`, or `python` followed by digits and dots such as `python3`
and `python3.14`, compared case-insensitively on both platforms because macOS framework builds run `Python`; with or
without `.exe`), WorkBuddy's executables, PI-Desktop's, a plain `language_server` and `antigravity` (below), the
argument list; on macOS, for WorkBuddy, also the bundle id of the app whose `Contents/MacOS` holds the executable
(`CFBundleIdentifier` of its `Contents/Info.plist`, read once per app path).
macOS: `proc_listallpids`, `proc_pidinfo(PROC_PIDTBSDINFO)`, `proc_pidpath`, `sysctl(KERN_PROCARGS2)`. Windows: one
`NtQuerySystemInformation(SystemSessionProcessInformation)` listing of the session (pid, parent pid, create time; no
handles opened; `SystemProcessInformation` filtered by session where the session listing fails), then, once per new
identity, `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` with `GetProcessTimes` (the handle's create time must match
the listing), `QueryFullProcessImageNameW` and `NtQueryInformationProcess(ProcessCommandLineInformation)` (Windows
8.1+). Path
and arguments are read once per process identity; an exited process stays in the table for 10 s, so the counter rows
that still list it (10.3) can be matched. Paths compare with `/` and `\` equivalent, case-insensitively on Windows;
`~` is the home folder. File **names** compare without the `.exe` extension: case-sensitively on macOS, where the
command-line tools are lower-case (`claude`, `codex`, `opencode`) and the desktop apps' own executables capitalized
(`Claude`, `Codex`, `OpenCode`); case-insensitively on Windows, where an image path has the case the process was
launched with (observed 2026-10-25: Claude Desktop 3.6556 runs `app\claude.exe`, DeepSeek Harness
`DeepSeek Harness.exe`), so Windows tells the desktop apps by location (below), never by case. WorkBuddy and PI-Desktop
run their agents on the app's own executable, so their rows need the argument list.

**Agent processes** (first matching row; `name` = executable file name without `.exe`):

| Source | Agent process |
| --- | --- |
| `claudeDesktop` | `name == claude` and the executable lies under Claude Desktop's bundled Claude Code folder (macOS `~/Library/Application Support/Claude/claude-code/`; Windows `%LOCALAPPDATA%\Claude\claude-code\`, `%LOCALAPPDATA%\Claude-3p\claude-code\`, `%APPDATA%\Claude\claude-code\`), or `name == claude` with an ancestor that is the Claude Desktop app (`/Applications/Claude.app/Contents/MacOS/Claude`, bundle id `com.anthropic.claudefordesktop`; Windows `claude.exe` directly in the `app` folder of the `Claude_*` package, or under `%LOCALAPPDATA%\AnthropicClaude`). Observed: macOS `Claude → disclaimer → …/claude-code/2.1.308/<hash>/claude.app/Contents/MacOS/claude`, one per Code session; Windows `Claude.exe → %LOCALAPPDATA%\Claude-3p\claude-code\2.1.299\<hash>\claude.exe`. |
| `claudeCode` | `name == claude` (native installer `~/.local/bin/claude` → `~/.local/share/claude/versions/<version>` — matched by that folder, since the file name is the version —, Homebrew, IDE extensions' `native-binary/claude`), or a script host whose first script argument contains `@anthropic-ai/claude-code/`. Not a process whose arguments contain `--chrome-native-host` (the Claude in Chrome bridge, a child of the browser). |
| `codex` | `name == codex` or `name` starts with `codex-` followed by a target triple or `x86_64`/`aarch64` (npm-vendored binaries), or a script host running `@openai/codex/bin/codex.js`. Covers the CLI, `codex app-server` started by the Codex app (macOS `…/codex-cli/CodexCLI.app/Contents/MacOS/codex`, Windows `%LOCALAPPDATA%\OpenAI\Codex\bin\<hash>\codex.exe`) and IDE extensions, and the app-server daemon (`~/.codex/packages/app-server-daemon/…/codex`). |
| `deepseek` | `name == dsh`; the DeepSeek Harness desktop app's main process (macOS bundle id `com.deepseek.dsh`, `DeepSeek Harness.app/Contents/MacOS/DeepSeek Harness`; Windows `DeepSeek Harness.exe`). The whole app tree counts. Observed on Windows (2026-10-25): the app runs its host (`…/app.asar/dsh/node_modules/@deepseek-ai/dsh-desktop-host/…`) and one runner per tool call (`…/dsh-subprocess-local/lib/runner.js`) on `DeepSeek Harness.exe` itself; the host holds the model connections, the runners start the tools (`powershell.exe`). |
| `opencode` | `name` in `opencode`, `opencode-cli` (desktop sidecar `opencode-cli serve`), or starting with `opencode-` followed by an OS and architecture (npm-vendored); or a script host running `opencode-ai/bin/opencode`. |
| `gemini` | A script host whose arguments contain `/@google/gemini-cli/` (npm, Homebrew `…/libexec/lib/node_modules/@google/gemini-cli/…`), or `name == gemini` for a native build. Gemini CLI relaunches itself as a child; the child is a descendant either way. |
| `omp` | `name == omp`, or a script host whose arguments contain `/@oh-my-pi/` or `/oh-my-pi/`. |
| `antigravity` | `name == agy`, or `name` starts with `language_server_` (the Antigravity language server, started by the CLI, the desktop app and the IDE with `--app_data_dir`), or `name == language_server` (the desktop app 2.32.1's server, `Antigravity.app/Contents/Resources/bin/language_server`, observed 2026-11-14) whose arguments contain `--app_data_dir` (or `--app_data_dir=…`) and an argument containing `antigravity` (case-insensitive), or whose path is inside `Antigravity.app`, `Antigravity IDE.app` or `Gemini.app` (QUOTAS 9.4), or `name == antigravity` whose first argument after the executable is `acp`: the agent T3 Code starts (4.8: `<exe> acp --gemini-dir <instance folder> --app-data-dir antigravity-acp`, or `acp --login` to sign in) from its own download `<t3>/tools/antigravity-acp/<platform>-<arch>/versions/<hash>/antigravity` on macOS and Linux (`agy.exe` on Windows, which `agy` covers) or from a CLI the user chose, named `agy` or `antigravity`. The plain `language_server` name is generic, so it never counts alone, and `antigravity` never counts without `acp`: the macOS desktop app's executable is `Antigravity` (names compare case-sensitively there) and no desktop app passes `acp`. |
| `workbuddy`, `workbuddyAi` | The embedded CodeBuddy Code CLI, which makes the model calls itself: an executable of the edition — macOS: in the app with bundle id `com.tencent.workbuddy.mac` (WorkBuddy) or `com.workbuddy.workbuddy-ai` (WorkBuddy AI), whose main executable is named `Electron`; Windows: `name` `WorkBuddy` or `WorkBuddyAI` — whose arguments after the first contain a path with `/app.asar.unpacked/cli/` (the CLI entry `…/app.asar.unpacked/cli/bin/codebuddy`, run with `ELECTRON_RUN_AS_NODE`). Observed in the 5.8 code: pooled `--prewarm` processes that later serve one conversation each (`--serve --session-id <id>`; the command line does not change when one is taken from the pool), cold `--serve` starts, and the fallback `--acp` with first argument `wb-acp:<id>`. Not verified with a running app; the Windows install folder is unknown, so only the name is used. |
| `pi` | `name == pi` (release binaries), or a script host whose arguments contain `/@earendil-works/pi-coding-agent/` or `/@mariozechner/pi-coding-agent/` (npm, and the installers' `<agent dir>/install/releases/<version>/node_modules/…`, started by the `<agent dir>/bin/pi` launcher). PI-Desktop has two: its agent process, which sends the model requests of every session — `name` `PI-Desktop` (macOS, Windows) or `pi-desktop` (Linux) with an argument after the first whose path ends `/agent-runtime/sidecar.js` (the app's own executable run as Node: macOS `PI-Desktop.app/Contents/MacOS/PI-Desktop …/Resources/agent-runtime/sidecar.js`, Windows and Linux with `--use-system-ca` before the script), or a script host with such an argument inside a folder whose name starts with `pi-host` (the headless runtime, `~/.pi-desktop/pi-host/pi-host-<version>-<platform>/agent-runtime/sidecar.js`) — and its Rust host, `name == pi-desktop-host-core`, whose children are the sessions' tools (its own traffic is the optional settings sync). Read from its source (`apps/desktop/electron/main/agent-sidecar.ts`, `apps/pi-host/src/config.ts`, `docs/spec/03-runtime/07-process-model.md`); not verified with a running app. |
| `openclaw` | `name == openclaw` (standalone builds), or a script host whose arguments after the first contain `/openclaw.mjs` (the npm package's `bin`, which may respawn itself with the same script; git checkouts) or `/openclaw/dist/` (services started on `dist/entry.js` or `dist/entry.mjs` of the npm or pnpm package). The Gateway process sends OpenClaw's own model requests. The agents it starts for delegated turns match their own rows and count for their sources: Claude Code and Codex app servers, like their turns (4.14); Gemini CLI too, although its turns count under `openclaw`. The Windows Hub's Gateway runs inside WSL, outside the process table. Not verified with a running OpenClaw; the macOS app's bundled runtime is assumed to run the same `openclaw.mjs`. |
| `hermes` | A Python host whose arguments after the first contain `hermes_bootstrap`, `hermes_cli` or `acp_adapter` (Hermes's launchers run `python -I -c "…import hermes_bootstrap…"`; the desktop app, the TUI's local gateway and the gateway services run `-m hermes_cli.main` or the same bootstrap; source checkouts `hermes_cli/main.py`), or one with an argument whose file name without `.exe` is `hermes`, `hermes-agent` or `hermes-acp` (pip and uv console scripts `bin/hermes`, `Scripts\hermes.exe`, and Hermes's Windows launcher `.hermes\bin\hermes.exe`, which runs Python on its own path). The Python process sends Hermes's model requests; a launcher process sends nothing and is not a row, since `hermes` is also the name of the Hermes JavaScript engine's command-line tool. Not verified with a running Hermes. |
| `droid` | `name == droid`: droid is one native executable (built with Bun), installed as `~/.local/bin/droid` (the install script), `%USERPROFILE%\bin\droid.exe` (the PowerShell installer), by the Homebrew cask `droid`, or as the npm package `droid`'s platform binary (`@factory/cli-<os>-<arch>[-baseline]/bin/droid`; on Windows a Node shim, which is not a row and sends nothing, starts `droid.exe`). The interactive CLI starts a second `droid` (`droid exec --input-format stream-jsonrpc …`), which counts as part of it; Factory Desktop runs `droid daemon` and `droid exec` children from its bundle (Windows `…\resources\bin\droid.exe`), and the app's own processes are app processes like the other desktop apps'. From the installers, the Homebrew cask, the npm package and Factory's issue reports; not verified with a running droid. |
| `devin` | `name == devin`: the CLI, one native executable (Devin's install script, the Homebrew cask, the Windows installers), interactive, `devin -p` or `devin acp` — also when Devin Desktop or another client starts `devin acp` as its local agent, whose sessions are in the database (4.17). Devin Desktop's own executables (macOS `Devin.app/Contents/MacOS/Devin` and its helpers; Windows `%LOCALAPPDATA%\Programs\Devin\Devin.exe`, an assumed path, since Windows compares names case-insensitively) are app processes, never Devin agents. From Devin's documentation and a third-party reader; not verified with a running Devin. |
| `qoder` | `name == Qoder` and the executable lies in a `resources/bin/<platform>/` folder of a Qoder IDE install (macOS `…/Qoder IDE.app/Contents/Resources/app/resources/bin/aarch64_darwin/Qoder`; observed 2026-11-10): the IDE's agent core, which makes the model calls. The IDE's own processes (its `Contents/MacOS/Qoder`, Electron helpers) are app processes, below. |
| `qoderCli` | `name` in `qodercli`, `qoderclicn` (native installers), or a script host whose arguments contain `/@qoder-ai/qodercli/` (npm `bundle/qodercli.js`). |
| `codebuddyCode` | A script host whose arguments contain `/@tencent-ai/codebuddy-code/`: the npm package's `bin/codebuddy`, which the `codebuddy`, `codebuddy-code` and `cbc` links start (Windows: npm's shims run `node.exe` on the same path), and its `bin/cbc-prewarm` and `bin/codebuddy-lowmem`. No native build was found. WorkBuddy's embedded copy runs from `app.asar.unpacked/cli/` and is WorkBuddy's row. Read from the npm package; not verified with a running CLI. |
| `openbitfun` | `name == openbitfun` (the command-line edition, Linux) or `name == openbitfun-desktop`: the desktop app's own executable (macOS `OpenBitFun.app/Contents/MacOS/openbitfun-desktop`, bundle id `com.openbitfun.desktop`, observed in the 1.0.12 bundle; Windows and Linux assumed the same name), whose process runs OpenBitFun's agent runtime and makes the model calls (4.21). The whole app tree counts, as DeepSeek Harness's. |
| `commandCode` | A script host whose arguments contain `/node_modules/command-code/dist/`: the npm package's `dist/index.mjs`, which the `cmd`, `cmdc`, `command-code` and `commandcode` links start (npm, pnpm, bun, Volta, `npx`; Windows: npm's shims run `node.exe` on the same path) and which loads `dist/cli.mjs` into the same process; `/reload` starts the same script again as a child, which counts as part of it. A source checkout (`…/command-code/dist/` outside `node_modules`) is not a row. The VS Code extension runs the agent inside the editor's extension host, a process shared with other extensions, so its traffic is not attributed. Read from the npm package (4.22); not verified with a running CLI. |
| `qianwenGo` | Windows and macOS only (Linux has no Qianwen app): the dedicated agent host of the Qianwen desktop app's local agent tasks (4.23). Windows: `name` `agent_host` or `agent_node_launcher` whose path (`/` separators, compared case-insensitively) has a `QianwenApp` folder and ends `/agent_host/<name>.exe` — the app's versioned `QianwenApp\<version>\agent_host\` folder, wherever the app is installed (observed with 5.4.2.326). macOS: `name == agent_host` whose path ends `/Qianwen Framework.framework/Versions/<version>/Helpers/agent_host.app/Contents/MacOS/agent_host` or, through the framework's `Helpers` link, `/Qianwen Framework.framework/Helpers/agent_host.app/Contents/MacOS/agent_host`, wherever `Qianwen.app` is (bundle id `com.alibaba.tongyi.agent-host`, an unmodified Node; there is no `agent_node_launcher`: the app's `node` and `npx` scripts `exec` agent_host, so such a script under the agent counts as part of it). The app's own processes — the browser (`QianwenApp\Qianwen.exe` and its versioned `Qianwen.exe` helpers on Windows, `Qianwen.app/Contents/MacOS/Qianwen` and its `Qianwen Helper` apps on macOS) and its proxy — also serve ordinary Qianwen chats and are never rows. The Windows rule is from a running 5.4.2.326; the macOS rule from the 5.4.5.332 bundle, not run. Not verified on either: the engine that calls the model may run in a shared `Qianwen Helper` utility process (5.4.5's `quantum_peer` host, 10.12) rather than in agent_host, which would leave the model traffic unattributed. |
| `minimaxCode` | A script host whose arguments contain `/@minimax-ai/code/`: the npm package's `cli.js`, which the `mcode` link starts (npm, pnpm; Windows: npm's shims run `node.exe` on the same path) and which the install scripts also install, with their own Node.js, under `~/.minimax-code` (`%USERPROFILE%\.minimax-code`). The CLI runs its runtime in the same process (`exec` and `acp` too); a source checkout's `dist/cli.js` is not a row. The desktop app's processes are not rows: which of them makes the local mode's model calls is not known (4.24). Read from the source and the npm package layout; not verified with a running CLI. |
| `alma` | `name == alma-server`: Alma's backend, which makes the model requests, and its Node child of the same name (macOS `Alma.app/Contents/Resources/alma-server/go/alma-server` and `…/alma-server/runtime/alma-server`, Windows `%LOCALAPPDATA%\Programs\Alma\alma-server\go\alma-server.exe` likewise, a headless Linux server `/opt/alma-server/go/alma-server` or `<data folder>/server/versions/<version>/go/alma-server`). The whole tree counts, tools included, but for the coding agents Alma starts over ACP or in terminals, which match their own rows. Alma's window (`Alma`) and its helpers are app processes. Read from the source (4.25); not verified with a running Alma. |

The desktop apps' own processes are **not** agent processes, nor are their Electron or Tauri helpers: macOS
`/Applications/{Claude,ChatGPT,Codex,OpenCode,Antigravity,Devin,Qoder IDE,Alma}.app/Contents/MacOS/<name>`; Windows executables directly in
the `app` folder of the `WindowsApps\Claude_*`, `WindowsApps\OpenAI.Codex_*` and `WindowsApps\OpenAI.ChatGPT*`
packages (`app\claude.exe`, `app\Codex.exe`; the tools a package bundles deeper follow the rows, so
`app\resources\codex.exe` is a Codex agent), everything under `%LOCALAPPDATA%\AnthropicClaude\` and
`%LOCALAPPDATA%\Programs\Devin\Devin.exe` itself. Their own traffic (chat UI, updates, telemetry) is outside the sources' scope, like
Claude Desktop chats are in section 2; only the agent processes they start count. DeepSeek Harness and OpenBitFun are
the exceptions above. WorkBuddy's main process, its helpers, renderers and its daemon (the same executable running
`app.asar/main/daemon-app-server-entry.js`, which starts the CLI processes) are app processes like these, so the
CLI processes are roots and their children are their tools. PI-Desktop's main process, windows and helpers are app
processes too, since no row matches them without the sidecar script; the two processes of its row are roots.

**Agent Speed's own processes**: the app's own process and its descendants are never agent processes and never part
of one, whatever they run (the `agy` of the Antigravity usage report, QUOTAS 9.4, would otherwise count as Antigravity
running and keep its own route going). The app is the table entry with its own pid and start time.

**Ancestry**: a process's parent is the table entry with its parent pid whose start time is not later than its own
(otherwise the link is broken: the pid was reused). The **nearest** ancestor-or-self that is an agent process decides:

- the process itself matches a row and has no agent ancestor of the same source → it is an agent process (a root);
- it matches a row but its nearest agent ancestor is of the same source → it is part of that agent process (a
  wrapper's native child, Gemini's relaunch): counted as `self` of the ancestor's root;
- it matches a row of a different source → it is an agent process of its own source (an agent run as another agent's
  tool counts for itself);
- otherwise, if it has an agent ancestor → a tool process of the nearest one (`tools`);
- otherwise → not attributed (it is still part of machine traffic).

Attribution is decided when a process is first seen and kept for its lifetime: a tool whose parent exits (reparented
to launchd or orphaned) stays with its agent. A process that detaches before the first tick that sees it cannot be
linked (known approximation, 10.12).

`includeTools` (DESIGN 10, default on) chooses whether displayed source and agent values include `tools`; totals and
history always keep `self` and `tools` separately, so the setting changes no stored data.

**Disabled sources** (Settings → Data Sources, DESIGN 5) are attributed, counted and stored like the others: bytes,
unlike transcripts, cannot be read again later, so a source turned back on shows its traffic for the days it was off,
as it shows its tokens. Every view leaves a disabled source out (DESIGN 10) — its live rates, today's bytes, its
sparkline and its history rows, and every sum shown over sources (orbs, menu bar and taskbar, dashboard, history
chart, table and CSV) — so it shows no traffic anywhere, as it shows no tokens. This computer's traffic (10.2) is
unaffected.

### 10.6 Attribution: agent processes → agents (best effort)

Per-agent traffic attaches to **agent trees** (the roots of 6.7 with their sub-agents: sub-agents run inside their
parent's process). Each tick, for every root agent process `P` of source `s` with a non-zero delta (self or tools):

1. **Candidates**: the agent trees of source `s` that are *active* during the tick interval: some member is in phase
   `generating` or `tools` (after the 6.7 staleness rule), or has `lastLineMs ≥ intervalStart − 2000`.
2. **Open-file evidence** (macOS only: `proc_pidinfo(PROC_PIDLISTFDS)` and `PROC_PIDFDVNODEPATHINFO`, refreshed every
   10 s for agent processes): if `P` or a process counted as part of it (10.5, `self`) has the transcript (or
   database) of a member of one or more candidates open, keep only those. Codex app servers keep their rollout files
   open (observed: two `rollout-….jsonl` held by one app server); Claude Code, Gemini CLI and omp do not.
3. **Working-directory evidence**: if `P`'s working directory is known and some candidates' root `cwdPath` (below)
   equals it, keep only those. macOS: `proc_pidinfo(PROC_PIDVNODEPATHINFO)` `pvi_cdir`, read once per process
   (observed: Claude Code and Claude Desktop's Code-session CLIs run in the project folder; Codex app servers in `/`).
   Windows: optional — `NtQueryInformationProcess(ProcessBasicInformation)` and `ReadProcessMemory` of
   `RTL_USER_PROCESS_PARAMETERS.CurrentDirectory` (same-user processes only; an undocumented but long-stable layout);
   when not implemented or not readable the directory is unknown and this step is skipped.
4. Each step applies only if it leaves at least one candidate. If exactly **one** candidate remains, the interval's
   deltas of `P` and its tools belong to that agent tree; otherwise they stay with the source only (counted in the
   source's `unassigned` share).

`cwdPath` is new parser metadata (section 4): the full working directory the transcript names — Claude: the latest
`cwd`; Codex: `session_meta`/`turn_context` `cwd`; dsh: header `cwd`; OpenCode: `session_v2.directory`; Gemini CLI: the
`.project_root` content; omp: header `cwd`; Antigravity: the decoded path of the first workspace URI; WorkBuddy: the
latest `cwd`; Pi, OpenClaw and Command Code: header `cwd` (PI-Desktop: null, 4.13); Factory Droid:
`session_start.cwd`; Devin: `sessions.working_directory`; Qoder IDE: the path of `chat_session.project_uri`; Qoder CLI
and CodeBuddy Code: the latest `cwd`; OpenBitFun: the session's `workspacePath`; Qianwen Go: the latest `session_meta`
`payload.session.cwd` (4.23); MiniMax Code: `local_runtime_sessions.workspace_dir` (4.24); Alma: the path of the
thread's workspace when it is a project (4.25).
Null when absent.
It is metadata only (no effect on tokens or history).

Typical outcomes: one Claude Code session per terminal → exact; several Claude Desktop Code sessions (one CLI process
each, own project folder) → exact; two sessions of one tool in the same folder working at the same time → source
only; a Codex app server, OpenCode server or Antigravity language server serving several conversations → exact while
one conversation is active, else source only; WorkBuddy (one CLI process per conversation, but a pooled process starts
before its conversation, so its working directory need not match) → exact while one conversation is active, else
source only; PI-Desktop (one agent process for every session, not in the project's folder) → the same.

### 10.7 Live rates

- For a series of deltas (machine; each source with self and tools; each agent tree), the live rate is
  `Σ deltas of the samples in (t − 3000 ms, t] ÷ ((t − t₀) / 1000)`, where `t` is the latest sample time and `t₀` the
  latest sample time ≤ `t − 3000` (or the first sample of the series when none). With 1 Hz sampling this is the mean of
  the last three intervals — the same 3-second window as the token live rate (6.3). Before two samples exist the rate
  is unknown (null). Separate for `rx` and `tx`.
- Values update once per sample (1 Hz); UIs never interpolate between samples.
- **History buffer**: one-second buckets for the last 300 s (as 6.5), per direction, for the machine and per source
  (self + tools), for sparklines. A bucket holds the bytes of the sample whose interval ends in it ÷ interval seconds.

### 10.8 Today

`todayStartMs` as 6.6. Sums of deltas whose sample time is today:

- `machine`: `rx`, `tx`, `sampledMs` (sum of intervals ≤ 15 s between consecutive machine samples).
- per source: `rxSelf`, `txSelf`, `rxTools`, `txTools`, `unassignedRx`, `unassignedTx` (the part, self and tools,
  not attributed to an agent tree), and `processSampledMs` (sum of intervals ≤ 15 s between consecutive process
  samples of one stream; the first sample of a stream adds nothing).
- per agent tree (memory only, not stored): `rxSelf`, `txSelf`, `rxTools`, `txTools` attributed today while running.
- On day change everything restarts at zero; a relaunch restores machine and source values from the history store
  (10.9), agent values start at zero.
- Kept for every source, enabled or not; views show and sum only the enabled ones (10.5).

### 10.9 Daily history

Traffic is observed, not read from logs: there is no history before sampling started, and it cannot be recomputed.

- **Store**: a new table in the history database (section 8), created if missing every time the database is opened (the schema
  version does **not** change, so older builds can still open the file; the analysis version does not change either,
  so nothing is re-analysed):
  `day_traffic(day TEXT, key TEXT, rx INTEGER, tx INTEGER, rx_tools INTEGER, tx_tools INTEGER, sampled_ms INTEGER,
  PRIMARY KEY (day, key)) WITHOUT ROWID`. `key` is a source (section 1), whose `rx`/`tx` are `self` and
  `rx_tools`/`tx_tools` are `tools`, or `machine` (`rx_tools` and `tx_tools` are 0). `sampled_ms` is the machine
  `sampledMs` on the `machine` row and `processSampledMs` on source rows. The meta key `trafficSince` holds the first
  local date with a stored sample.
- **Writes**: today's in-memory totals are written (upsert) every 60 s, at the day change, before sleep and at quit;
  a crash loses at most 60 s. Readers merge the unsaved part, so today's dashboard values equal today's history row.
- **Recomputation and clearing**: section 8's version bumps and full recomputations never touch `day_traffic` (like
  `day_peaks`). "Clear history" deletes it with everything else (DESIGN 10 says so in the confirmation). Older builds
  ignore the table.
- **Rows shown**: a date before `trafficSince` has no traffic data (UIs show it as not recorded, never 0); a date with
  `sampled_ms` below its elapsed time is partial (UIs say how long it was recorded).
- CSV export columns: DESIGN 10.

### 10.10 Sampling intervals and CPU budget

- Machine counters: every tick (1 Hz) while traffic sampling is on. Cost: ≤ 0.02 % of one core. macOS reads every
  interface in one `sysctl` (10.2). Windows reads each counted interface by its `InterfaceLuid` (`GetIfEntry2`: ≈ 0.2 ms
  wall, no measurable CPU) and reads the whole table (`GetIfTable2Ex`) only every 10 s and when a counted row fails or
  goes down: the table call asks every adapter and NDIS filter driver for its statistics, ≈ 0.8 ms of CPU and ≈ 100 ms
  wall per call (measured on the test machine, 47 rows), so reading it every second alone would cost 0.08 % of one
  core, four times the budget; every 10 s it costs 0.008 %. A new interface (Wi-Fi joined, tethering) is counted within
  10 s.
- Process counters (macOS nettop child), measured on the M5 Pro with ≈ 760 open sockets and `-t external` alone:
  ≈ 1.6 % of one core at `-s 1` (≈ 15 ms per sample plus ≈ 0.25 % fixed), ≈ 0.5 % at `-s 5`, 1.0 % at `-s 2`;
  memory 5 MB. Adding `-t undefined` (10.3) makes nettop follow ≈ 40 % more sockets (≈ 310 instead of ≈ 215 of
  ≈ 335 open; the added ones are mostly idle UDP sockets and listeners) and costs ≈ 40 % more. Measured 2026-10-28,
  both invocations side by side through a pseudo-terminal: 0.88 % → 1.22 % of one core at `-s 1` (180 s; four
  earlier runs: +0.37 to +0.52 points), 0.38 % → 0.59 % at `-s 5` (120 s). `-c` saves nothing measurable; `-m tcp`
  would cost less than `-t external` alone but would drop QUIC and other UDP traffic, so it is not used. To stay
  near the app's budget the interval adapts:
  - no agent process in the process table → nettop is not running (0 %);
  - agent processes exist, but no agent is active (10.6) for 60 s and no visible surface shows per-source or per-agent
    traffic → `-s 5`;
  - otherwise → `-s 1`.
  An interval change restarts nettop (≈ 50 ms of CPU) and happens at most once per 30 s; bytes are never lost by it
  (10.4.7), only the rate resolution changes.
- Windows helper: ≈ 0.1 % of one core at normal desktop traffic, < 1 % at 1 Gbit/s (WINDOWS-SERVICE 3). It counts every
  event and has no interval; the same three states decide how often the app asks it for a snapshot: never (the
  connection closes and the service stops itself after 120 s), every 5 s, or every second. Its counters are cumulative,
  so a slower poll loses no bytes, only rate resolution.
- App side (process table, parsing, attribution): ≤ 0.2 % of one core at 1 Hz with 800 processes; path and argument
  reads only for new processes. macOS lists every tick, and every 2 s while nettop is not running (only to notice agent
  processes).
- Windows process table: one listing of the session costs ≈ 1.6 ms of CPU for 143 processes (≈ 4.7 ms for all 273
  processes of the machine; measured on the test machine), so listing every second would take most of the app-side
  budget by itself. The table therefore matters only while per-process counters can arrive, and is listed:
  - never while the helper is not installed, outdated or refused (its state is checked again every 30 s): nothing
    could be attributed, and the first sample of the next stream is a baseline (10.4.3), so nothing is lost;
  - every 2 s while no agent process exists (the helper is not asked), only to notice agent processes;
  - every tick while an agent is active (10.6) or was within the last 60 s: its tool processes come and go then;
  - otherwise every 5 s, and in the same tick whenever a counter row names a process the table does not know yet. A
    process's first row arrives in the tick it first uses the network, so it is listed while it still runs, as a 1 Hz
    listing would find it; rows of processes that had already exited when listed do not ask again.
  With a typical session this keeps the listing at ≈ 0.16 % of one core while an agent is active and ≤ 0.08 %
  otherwise, within the app-side budget; it is not needed at all for the machine counters.
- Benchmark harness (both platforms): 10 minutes idle with agents running, 10 minutes with a 100 MB download in a tool
  process; report average CPU of the app plus nettop or the helper.

### 10.11 Byte formatting (both platforms)

Decimal units (1 KB = 1000 B), as macOS and network speeds use. Rates: `B/s`, `KB/s`, `MB/s`, `GB/s`; totals: `B`,
`KB`, `MB`, `GB`, `TB`. With the bits unit (DESIGN 10) rates are `× 8` with `b/s`, `Kb/s`, `Mb/s`, `Gb/s`.

| Value `x` in the unit | Display |
| --- | --- |
| bytes `< 1000` | integer (`0 B/s`, `512 B`) |
| `< 10` | two decimals (`1.28 KB/s`) |
| `< 100` | one decimal (`12.8 MB`) |
| `< 1000` | integer (`128 KB/s`) |

A value that rounds to 1000 in its unit moves to the next unit (`999.6 KB/s` → `1.00 MB/s`; `999.5 B` → `1.00 KB`);
the largest unit keeps larger integers (`5000 TB`).
Rounding is half-up on the decimal value. Number and unit are separated by a no-break space; units are never
translated. Cases: `spec/fixtures/traffic-cases.json` `format`.

### 10.12 Known approximations

- Machine traffic counts link-layer bytes (headers, retransmissions, VPN overhead, other programs, other users);
  process traffic counts socket payload, so the same transfer adds slightly less to its source than to the machine.
  The two are sampled at slightly different moments, so per-second values may briefly disagree.
- Child processes that detach before the first 1 Hz process-table refresh, or that are started on the agent's behalf
  by another process (a system service, Codex's Windows sandbox service `codex-windows-sandbox-service.exe`, an IDE's
  integrated terminal for Antigravity IDE commands, a browser opened by URL), are not attributed to the agent.
- Traffic of a remote machine an agent works on (SSH sessions are counted; the remote's own downloads are not).
- Per-agent attribution falls back to the source whenever more than one candidate is active (10.6).
- Windows counts start when the helper first sees a process; traffic of an agent process before the helper started is
  not counted (it is a baseline, 10.4.3).
- macOS unprivileged interface counters move in 1 KiB steps.
- Loopback traffic (local model servers such as Ollama or LM Studio, MCP servers on localhost, OpenCode's own client and
  server) is excluded everywhere. So is an agent's traffic through a **local HTTP or SOCKS proxy** (`HTTPS_PROXY` or
  a system proxy on `127.0.0.1`): the agent's socket only reaches the proxy over loopback, and the proxy's own process
  is not an agent's. Behind a TUN-mode proxy or a VPN the agent's traffic counts (10.3).
- An agent that starts a TUN-mode tunnel as its own tool (a user-space VPN client) and sends through it counts the
  same bytes twice: once on its own tunnel socket (`self`) and once, encrypted, on the tool's socket (`tools`). A
  proxy started as a tool counts once (as `tools`): the agent reaches it over loopback.
- WorkBuddy's app processes (chat UI, cloud conversations, sync) are not counted; its CLI processes are recognized by
  rules derived from the 5.8 code, not yet from a running app.
- Qianwen Go's rows (10.5) count the dedicated agent host and the tools it starts. The 5.4.5.332 bundle suggests that
  the agent engine that calls the model runs as a Node service in a utility process of the shared browser (`hostMode`
  `quantum_peer`; on macOS a `Qianwen Helper`, presumably a `Qianwen.exe` helper on Windows), which is never a row
  because the same helpers serve ordinary chats. If that is where the model requests go, Qianwen Go shows only its
  tools' traffic and the model traffic stays unattributed (machine traffic still counts it). Not yet checked with a
  running app's process list on either platform.

## 11. Live reporting

Execution modes are additive metadata specified in [EXECUTION-MODES.md](EXECUTION-MODES.md); they do not change
any token, request, speed, duration or price formula. Optional per-model Harness/mode breakdowns and separate
profile APIs are defined in [REPORTING-EXTENSIONS.md](REPORTING-EXTENSIONS.md).

When the user turns on live reporting (DESIGN 11), the app sends the values below to a service of the user's choice
with the protocol of `spec/REPORTING.md`. This section defines how every reported value comes from the engine, the
*report ledger* that makes deltas exact, and the report scheduler. `spec/tools/report_reference.py` implements 11.5 as
a simulator and checks `spec/fixtures/report-vectors.json` → `scheduler`; both apps run the same cases through their
own scheduler core with a fake clock and instant sends. Only realtime values are reported: nothing of sections 6.6
(today), 6.10 (signals), 6.11 (history records, baselines), 8 (daily history), 9.6–9.7 or 10.8–10.9 is ever sent.
The performance score of 6.9 is sent, as live values and as per-model sums of its measures over the work completed
while reporting is on, only by the `perfScore` extension with the `models` section (11.10).

### 11.1 Scope and clock

- **Sources**: the enabled sources, all together. Never an orb's subset (6.8) and never filtered by subscription marks
  (9.4): cost is reported for every source.
- **Sections**: an optional section is built only when the service lists it and the user's switch is on (REPORTING
  6.1). Default switches (DESIGN 11): `sources`, `models`, `cost`, `traffic`, all on. A section that
  is off is left out of the report.
- **Extensions** of REPORTING-EXTENSIONS add fields when the confirmed document advertises them; the per-model ones
  (Harness counts, execution modes, the performance score of 11.10) ride with the `models` section and its switch.
- **Build time** `t` is an engine tick (6: every 500 ms) with `nowMs = t`. Durations (`windowMs`, holds, retries) use
  the monotonic clock. `sentAt` is the wall clock at `t` plus the session's clock correction (11.6), formatted
  `YYYY-MM-DDTHH:MM:SS.sssZ` in UTC.
- **Order within a tick**: first the gap rule (11.5 step 2) may discard the ledger; then the engine applies the tick's
  file changes and traffic sample and the ledger (11.4) receives that tick's increments; then the rest of the
  scheduler (11.5) runs. Increments of the tick that ends a gap therefore belong to the new window.

### 11.2 Instantaneous values (at `t`)

| Report field | Computation |
| --- | --- |
| `live.outputTokS`, `live.totalTokS` | 6.3 `live.output`, `live.total` at `nowMs = t` |
| `live.estimatedShare` | 6.3 `liveEstimatedShare` |
| `live.agents.generating`, `.tools` | agents of the 6.7 base set (steps 1–2: staleness applied, no ancestor closure) in phase `generating` / `tools` |
| `live.agents.active` | the size of that base set |
| `peak.outputTokS`, `peak.totalTokS` | the maximum of 6.3 `live.output` / `live.total` over the ticks in `(windowStart, t]` (so never below the values at `t`) |
| `title.metric`, `title.redline` | the General speed metric and its redline `R` (DESIGN 1), never an orb's |
| `title.level` | the *report title tracker*: the DESIGN 1 title tracker (levels 0–13, entered at the threshold, left at 90 % of it, 0.8 s hold) fed with the live value of `title.metric` and `R` on every tick while a run is active; it starts at 0 when the run starts. An implementation may reuse the dashboard hero's tracker only when that tracker runs on every tick with the same inputs. |
| `title.heat` | `min(1, (v / R)^0.6)` with `v` the unrounded live value of `title.metric`; not smoothed (no spring) |
| `cost.liveMicroUsdPerSecond`, `cost.knownShare` | 9.5 `liveCost` and `liveCostKnownShare` over all enabled sources |
| `cost.peakMicroUsdPerSecond` | the maximum of 9.5 `liveCost` over the ticks in `(windowStart, t]` |
| `cost.priceVersion` | the table version bound to the local date of `t` (9.7), or the current version when that date is not bound yet |
| `traffic.*BytesPerSecond` | 10.7 live rates of the latest sample at or before `t`: Σ over sources of `self + tools` (`self` only when `includeTools` is off); `null` while that series has fewer than two samples |
| `traffic.peak*BytesPerSecond` | the maximum of those rates over the samples in `(windowStart, t]`; `null` when there is none |
| `traffic.status` | `off` when `trafficEnabled` is off (DESIGN 10); `unavailable` when process traffic is unavailable (10.3 states); else `ok` |
| `traffic.includesTools` | the `includeTools` setting |

Per source (`sources[]`) every value is the same computation restricted to the source (6.3 and 9.5 per source; 10.7
per source series). The local network frame (`spec/LAN.md` 3) carries the `live` values and their per-source
counterparts with these computations and the rounding of 11.7, at every tick, whether or not reporting is on. Per model (`models[].generating`): agents counted in `live.agents.generating` grouped by the
resolved id (11.3) of the agent's current model (the model the agents list shows for it).

### 11.3 Model ids

`models[].id` is the 9.2 resolution of a response's (or agent's) `model` and `provider`: a hit on a price table entry
(priced, free, or unknown for want of its speed mode's prices) → that entry's `id`, so `gpt-6.2-sol-ultrafast` is
`gpt-6.2-sol`; free by `freeProviders` (step 1) → `local`; everything else (missing model, any other `unknown`, a free
suffix without an entry) → `unknown`. The raw model string never leaves the app. Entries are grouped
by id and sorted by `output` descending, then `id`. With more than `maxModels` (discovery, ≤ 16) entries the first
`maxModels − 1` are kept and the rest are merged into `other` (fields summed, `sources` united, placed last).
`maxModels = 0` means the section is not sent. With the `perfScore` extension, more ids get entries and the merged
`other` entry also merges the performance fields (11.10).

### 11.4 Report ledger

The ledger holds the increments since the last build (or discard) of a report, in total, per source and per model.

**Counting a response.** A response key (3.4, 4.4) becomes *counted* at its first emission when all hold: the engine
is running live (not seeding, 6.4), `endMs ≥ nowMs − 120 000` (the `responseCompleted` rule of 6.4), and its source is
enabled. Counting adds to the ledger: `requests` + 1; `output`, `input`, `cachedInput`, `cacheWriteInput`,
`reasoning`; `measuredOutput` = `output` and `measuredMs` = `endMs − startMs'` (3.3) when the response is measured,
else 0; `costMicroUsd` (9.3) when known, else `unpricedRequests` + 1. A key that was not counted at its first emission
is never counted later (it is history).

**Growth of a counted response.** For every counted key the ledger keeps the values it already added (`reported_k`,
field by field: the token fields, `measuredOutput`, `measuredMs`, `costMicroUsd`). When an upsert (4.4) or a
re-pricing (9.7) changes the response, each field adds `max(0, new − reported_k)` and `reported_k` becomes
`max(reported_k, new)`. So a streaming Claude message adds its growth where it is seen, a response that becomes
measured (its `stop_reason` arrives) adds its measured output and duration then, and a response priced later adds its
cost then; `unpricedRequests` never decreases (REPORTING 6.6.1). Counted keys are kept while their response is in the
engine's retention (6.1, by its latest `endMs`), at most 65 536 (FIFO); a change after that is not reported.

**Attribution.** Each increment also goes to the response's source and to the resolved model id (11.3) of the
response's model at that moment. The mode attributions are frozen when a key is counted (EXECUTION-MODES, *Report
extension*); a response with an unknown effort freezes the agent's current effort when its evidence is `selected` or
better (EXECUTION-MODES, *Current values*, Ledger), and a configured value never.

**Traffic.** Every sample delta of 10.4 adds to the ledger at its sample time — per source `self` and `tools`; the
machine series (10.2) is never reported — except deltas of a sample whose interval is longer than 15 s (10.4.5 gap: those bytes are older than the
window) and the baseline of a stream's first sample (which adds nothing anyway). Agent traffic = Σ over sources of
`self + tools` (`self` only when `includeTools` is off). A source the user disabled (Settings → Data Sources) reports
no traffic — no rate and no delta — like every view of it (10.5); its bytes keep counting underneath, so the deltas
after it is enabled again start from the latest report, never from before it was disabled.

**Exactly once.** Every increment is applied once, at the tick where the engine produces it. *Build* (11.5) takes the
whole ledger into a report and empties it in one step; *discard* empties it without a report. Every increment
therefore ends up in exactly one built report or is discarded — never in two reports. The deltas of a report that is
built but not delivered are **lost**: they are never resent and never added to a later report (REPORTING 6.2). Tests
check: Σ deltas of built reports + Σ discarded = Σ increments, and the windows of built reports are disjoint.

### 11.5 Report scheduler

Limits come from the discovery document (REPORTING 3.2, clamped to its ranges): `I` = `intervalSeconds` (or the
`intervalSeconds` of the latest success, 5–300), `H` = `heartbeatSeconds` (≥ `I`), `A` = `maxAgeSeconds`. Fixed:
`HOLD` = 15 s, `QUIET` = 10 min, `GAP` = 15 s, `RETRY` = 2 s.

**Activity.** A tick is *active* when an agent of an enabled source is in phase `generating` or `tools` (after the 6.7
staleness rule), or `live.output > 0`, or the ledger received a token increment at that tick. `lastActive` = the
latest active tick of the run (none at its start).

**Mode** at tick `t`: `active` when `t − lastActive < HOLD`; `idle` when `t − lastActive < QUIET`; otherwise (and
before any activity in the run) `quiet`.

**Ready** = reporting on, the service confirmed (REPORTING 3.3) and registered (REPORTING 4.1), the network master
switch on (NETWORK 1), not paused, not inside a backoff or `Retry-After` wait, and no error that needs the user
(REPORTING 8.3).

**Run.** A run starts when reporting becomes ready for the first time after a launch (after seeding has finished), after
turning reporting on, after switching services, and after `seq_conflict`: a new random `run.id`, `seq = 0`, an empty
ledger, `windowStart = t`, no `lastActive`, the report title tracker at 0. Pausing, the network switch and backoff do
not start a new run.

**Each tick `t`**, in this order:

1. User events of this tick: pause, resume, network switch, turning reporting off, quitting.
2. **Gap**: when `t − previous tick > GAP` (sleep, a stalled engine), discard (empty the ledger, `windowStart = t`)
   before this tick's increments are added (11.1).
3. Update `lastActive` and the mode.
4. **Leaving on a user action**: when this tick pauses or turns off reporting or quits the app, the previous mode was
   not `quiet`, and nothing but a backoff kept the scheduler from being ready before this tick's event (the network
   switch is on, no `Retry-After` wait is in effect, the service is confirmed and registered, no error needs the
   user), build a `leaving` report and make one attempt (no retry; at quit wait at most 1 s). A waiting report and an
   in-flight report waiting for its retry are lost. During a `Retry-After` wait nothing is built or sent, not even
   this report (REPORTING 7.2); a backoff does not stop it.
5. **Not ready** → discard; stop here.
6. **Quiet**: on the tick the mode becomes `quiet` (the previous mode was `active` or `idle`), build a `leaving`
   report; on later quiet ticks discard.
7. **Due**: otherwise, when `t − windowStart ≥ I` (mode `active`) or `≥ H` (mode `idle`), build a report with
   `activity` = the mode.
8. **Deliver** (below).

**Build**: `seq + 1`; the report takes the ledger and the instantaneous values at `t` (with the `perfScore`
extension also the statistics ledger, 11.10, which discards leave alone); `windowMs = t − windowStart`;
then the ledger is empty and `windowStart = t`. A built report goes to the one-slot outbox; a report already waiting
there is lost (the newer one replaces it), and an in-flight report that is waiting for its retry is lost too (newest
wins).

**Deliver**: at most one request in flight. When nothing is in flight the outbox report is sent at once. An attempt
signs with a fresh timestamp and nonce and sends the report's fixed body. A report whose `t − builtAt > A` is lost
instead of sent. Outcomes:

| Outcome | Effect |
| --- | --- |
| `2xx` | delivered; `failures = 0`; adopt `intervalSeconds` when present |
| network error, timeout, `3xx`, `5xx` without `Retry-After` | retry once at `t + RETRY` if `t + RETRY − builtAt ≤ A`; otherwise (or when the retry fails too) lost |
| `429`, or `503` with `Retry-After` | lost; not ready until `t + Retry-After` (5 s – 1 h; 60 s when a `429` has none) |
| `401 timestamp_out_of_window` | correct the clock (11.6); the report is lost (its `sentAt` is on the old clock) |
| `401 nonce_replayed` | attempt again at once with a new nonce (once) |
| `401 signature_invalid` with a pending rotated key (REPORTING 4.5) | attempt again at once signed with the pending key (once) |
| any other error | lost; the reaction of REPORTING 8.3 (re-register, start a new run, or not ready until the user acts) |

**Backoff**: every lost report increments `failures`; when `failures ≥ 2` the scheduler is not ready for
`min(300 s, 5 s × 2^(failures − 2))` × a random factor in `[0.8, 1.2]` (the fixtures use 1). A delivered report resets
`failures` to 0.

**Rate guarantees** (what services can rely on): at most one request in flight; two consecutive built reports of a run
are at least `I` apart (at least `H` while idle), except that a `leaving` report may follow at any time; at most one
transient retry per report; never a report older than `A`; no queue on disk and nothing replayed after a relaunch.
(`windowStart` only moves forward from the last build or discard, so every path back to *ready* — resume, network on,
end of a backoff — waits at least `I` after the previous report.)

### 11.6 Time, midnight, restarts and sleep

- **Clock correction**: on `401 timestamp_out_of_window` with `serverTime`, `correction = serverTime − local Unix
  seconds` when `|correction| ≤ 24 h`; it applies to `X-AgentSpeed-Timestamp` and `sentAt` of every later report of
  the session and is discarded at quit. The rejected report itself is lost (11.5).
- **Local midnight** has no effect: deltas belong to windows, not to days, and today's totals (6.6) are never sent. A
  window that contains midnight is reported like any other; services assign days themselves (REPORTING 6.10).
- **Relaunch**: a new run (11.5). Responses read during seeding are never counted (11.4), so nothing that happened
  before the run is reported; the ledger is never persisted.
- **Sleep**: the gap rule (11.5 step 2) discards the window that contains the sleep; traffic gap deltas are excluded
  (11.4).
- **Wall-clock changes** do not affect windows (monotonic); `sentAt` may jump with the clock. Services order by
  `run.seq` and their own receive time.

### 11.7 Rounding and size

- Rounding is half away from zero (all values are ≥ 0): tok/s to 0.1, shares and heat to 0.001, bytes per second and
  micro-USD per second to integers. Token, byte and micro-USD deltas are exact integers. Every value is rounded on its
  own, so rounded per-source values may differ from the rounded total by the rounding.
- `sources[]` lists, in the source order of section 1, every source with activity (REPORTING 6.6.3): some number of
  its entry as sent — rounded, `null` as 0 — other than `agents.active`, `live.estimatedShare` and `cost.knownShare`
  is above 0. A source whose only increment in the window is cost (a counted response priced only now, 11.4) is
  listed, so the per-source cost sums add up. `models[]` lists every resolved id (11.3) that received a ledger
  increment in the window, a cost increment included, or that an agent is generating with at `t`; with the
  `perfScore` extension also the ids of 11.10 *Membership*.
- The body stays within `min(16384, maxBodyBytes)` bytes: when it would not, drop `models`, then `sources`, for that
  report only (11.10 *Size* for the `perfScore` fields).

### 11.8 Fixtures

`spec/fixtures/report-vectors.json` → `scheduler`: each case gives tick ranges in 500 ms steps (a jump between two
ranges is a sleep), activity ranges, output increments (`from`, `to`, `step`, `output`), user events
(`pause`, `resume`, `networkOff`, `networkOn`) and per-`seq` attempt outcomes (`ok`, `fail`, `rateLimited:<s>`;
default `ok`). `expect.delivered` lists `[seq, endMs, windowMs, activity, output]` of every delivered report and
`expect.lost` the lost `seq`s. The expected values were written by hand from 11.5 and the simulator must reproduce
them. The `perfScore` extension has its own vectors (11.10 *Fixtures*).

### 11.9 WebSocket transport

The user picks the transport of a service (DESIGN 11): **WebSocket** (default) or **HTTP** (11.5). The **effective**
transport is WebSocket when it is chosen and available (below), otherwise HTTP. With WebSocket the client follows the WebSocket extension of the protocol (`spec/REPORTING-WEBSOCKET.md`, kept with the partner
documents): reports are built when data changes, sent over one long-lived connection and acknowledged one by one. The
report body is the v1 body of 11.2–11.7 with one added object, `realtime` (below). Nothing of 11.5 (interval, retry,
outbox, backoff) applies to this transport; this section replaces it. `spec/tools/report_websocket.py` implements
this section as a second simulator; `spec/tools/report_reference.py` writes and checks
`spec/fixtures/report-vectors.json` → `websocket` with it; both apps run the same cases through their own stream
scheduler.

**Availability.** The transport is available when the confirmed document has `extensions.reportWebSocket` equal to
the JSON integer `1` and a valid `websocket` object: `path` exactly `/v1/reports/ws`, `subprotocol` exactly
`agent-speed-report.v1`, and the optional integers `minIntervalMs` 10–1000 (default 50), `maxInFlight` 1–64 (8),
`ackTimeoutMs` 500–10 000 (2000), `maxMessageBytes` 32 768–65 536 (65 536), `pingIntervalSeconds` 10–60 (20),
`pongTimeoutSeconds` 5–30 (10) and below `pingIntervalSeconds`. A field that is present with another type or out of
its range makes the whole object invalid (never clamped, unlike `limits`); unknown fields are ignored; an invalid
object or another extension value leaves the HTTP document valid. Unavailable while WebSocket is chosen: reports go
over HTTP (11.5) until a confirmed document offers the transport again; the choice is kept. A change of the effective
transport — the user's choice, or a stored or refreshed document that adds or drops the capability — is a change of
transport: the old run stops and a new one starts on the new transport (below). A `stop` of this transport never
falls back to HTTP; it waits for the user. The connection URL is `api` with `https` → `wss` (`http`
→ `ws` only for the loopback test service of REPORTING 2.2), authority and base path kept, plus `path`. A change of
these settings in a refreshed document applies at the next connection.

**Connection.** One connection at a time, opened with the v1 signature headers over `GET`, the URL path and an empty
body (11.6 clock correction applies), the API key when set, `Sec-WebSocket-Protocol: agent-speed-report.v1`, no
compression extension, no cookies, no authentication challenge answered, no redirect followed. The `101` response
must select that subprotocol, else the connection is closed and counts as `close 1002`. At most 10 s from `connect`
to `101` and 10 s from `101` to a valid `ready`; then `abort` and a failure. While open the client sends a Ping every
`pingIntervalSeconds` and aborts with a failure when no Pong arrives within `pongTimeoutSeconds` (the libraries answer
the service's Pings themselves; this bounds the "two Ping intervals without a frame" rule). `abort` drops the socket
without a close handshake; `close 1000` sends a close frame.

**Messages.** Each report is one text message `{"type":"report","headers":{…},"body":"…"}`: the four
`X-AgentSpeed-*` headers of a v1 signature over `POST`, the `api` base path + `/v1/reports` and the body bytes (a
fresh nonce per report), and `body` the compact body as a JSON string; the whole message stays within
`maxMessageBytes` and the body within 11.7 (drop `models`, then `sources`; a message still too large is dropped and
counted as `stale`). The body string is written with `"` and `\` escaped, control characters as `\b \f \n \r \t`
or `\u00xx`, and everything else as is (`/` and non-ASCII included). Received messages are parsed strictly (UTF-8
text, one JSON object, no duplicate member names, no lone surrogates, no NaN, depth ≤ 32, at most `maxMessageBytes`):
`ready` with `protocol`, `version` 1, `transportVersion` 1, `serverTime` and the six limits as integers; `ack` with
`run.id`, `run.seq` (≥ 1), `status` `accepted` or `duplicate`, `bodySha256` (64 lower-case hex digits), `receivedAt`,
`acceptedAt`, `processingMs` and an optional `rank` ≥ 1; `error` with `run` (object or `null`), `httpStatus`
400–599, `error.code`, optional `error.retryAfterSeconds` and `error.serverTime`, and `fatal`. A message of another
`type` is ignored; an invalid message from the service, or a binary one, counts as `close 1002`.

**`realtime`** (only in WebSocket bodies, last member of the body, after the `perfScore` object of 11.10, or the
legacy `taskScore` object):

| Field | Value |
| --- | --- |
| `sourceMode` | `log` (transcripts and databases read on change notifications, section 5); `mixed` when the report carries the `traffic` section with status `ok` (traffic is sampled, 10.10) |
| `observedAt` | `sentAt − observationAgeMs` on the same corrected clock, or `null` when the window had no new data |
| `observationAgeMs` | `builtAt − observed` (monotonic ms) of the window's earliest observation (below), or `null` |
| `sourceResolutionMs` | `1000` for `log` (the 1 s fallback stat of section 5 bounds a missed notification); `null` for `mixed` (the traffic interval adapts, 10.10) |

*Observations.* The monitor records, for every read that changed the engine (a file or database read on a change
notification, the 1 s fallback, a completed whole-file read), the monotonic time the read began; the snapshot
published after it carries the earliest such time since the previous snapshot. A tick passes it to the scheduler
when the tick is *changed* (below); the window keeps the earliest one since it started.

**Scheduler state** (per run, monotonic ms): `seq`, `windowStart`, the window's `observed`, `dirty`, `lastBuildAt`,
`lastActivity` (the `activity` of the last built report), `lastActive` and the mode of 11.5, the connection
(`closed`, `connecting`, `opening`, `open`, `closing`) with its deadline, `readyAt`, `awaiting` (reports written and
not yet answered, with their write time and observation), `failures`, `reconnectAt`, `rateLimitedUntil`, `stop` (a
reason, or none), the strike counts `rejectStrikes`, `nonceStrikes`, `signatureStrikes`, `runConflicts`, `oversize`,
and the `ready` mismatch flags. A run starts as in 11.5 and also when the user changes the transport, after
`seq_conflict` and on every launch; a new run closes the connection of the old one (no `leaving`) and drops its
awaiting reports as `unknown`. The counters `built`, `accepted`, `duplicate`, `rejected`, `stale`, `saturated`,
`unknown`, `unmatched` and the latency samples belong to the transport session (from turning reporting on, a launch,
or a change of service or transport), not to a run, so `seq_conflict` keeps them.

**Ready** is the readiness of 11.5 (reporting on, confirmed, registered, network on, not paused, no error that needs
the user) and the transport available and no `stop`. A tick is **changed** when the ledger received an increment at
it, or when one of the values a report would carry at it, rounded as sent (11.7) — `live.outputTokS`,
`live.totalTokS`, `live.estimatedShare`, `live.agents.generating`, `.tools`, `.active` — differs from the last built
report's; with the `perfScore` extension (or the legacy `taskScore`) also as 11.10 *WebSocket* says.

**Each tick `t`** (an engine tick, a snapshot after a read, or a wake-up the scheduler asked for), in this order.
*Discard* empties the ledger, sets `windowStart = t` and clears the window's observation; *leave* builds `leaving`
when fewer than `maxInFlight` reports are awaited (no minimum interval), writes it, and makes the connection
`closing` with the deadline `t + 1000` — closed with `close 1000` at once when nothing is awaited.

1. User events as 11.5 step 1. `networkOff`: `abort` (every awaiting report `dropped unknown`, connection `closed`).
2. Gap (11.5 step 2): discard; a connection that is not `closed` is aborted (after a sleep the socket is stale).
3. Mode and `lastActive` as 11.5; `dirty` becomes true when the tick is changed or the mode differs from
   `lastActivity`; a changed tick's observation joins the window (the earliest stays). A `closing` connection at or
   past its deadline is aborted.
4. **Leaving on a user action** (pause, turning reporting off, quit): when the connection is `open`, the previous
   mode was not `quiet` and `t ≥ rateLimitedUntil`: leave.
5. **Not ready** (paused, off, network off, `stop`, transport unavailable): an `open` connection is closed with
   `close 1000` when nothing is awaited, else becomes `closing` with the deadline `t + 1000`; a `connecting` or
   `opening` one is aborted; discard; stop here.
6. **Quiet**: on the tick the mode becomes `quiet` with the connection `open`: leave. On any quiet tick a
   `connecting` or `opening` attempt is aborted; discard; stop here (nothing connects until activity returns).
7. **Connect**: when the connection is `closed`, `t ≥ reconnectAt`, `t ≥ rateLimitedUntil` and no refreshed settings
   are awaited (*`ready`* below): `connect` (connection `connecting`, deadline `t + 10 000`); discard; stop here.
   `connecting` / `opening` at or past their deadline: `abort`, failure (below); discard; stop here. `closing`:
   discard; stop here.
8. **Answers overdue**: when `t > writeTime + ackTimeoutMs` for an awaiting report: `abort`, failure; discard; stop
   here.
9. **Due**: `dirty` and `t − lastBuildAt ≥ minIntervalMs` (`lastBuildAt` is none after `ready`, which also sets
   `dirty`), or `t − (lastBuildAt, else readyAt) ≥ H` (`heartbeatSeconds`, 11.5) in either mode — the service keeps a
   device online by its reports, so a long tool run with nothing changing still sends one. When due and fewer than
   `maxInFlight` reports are awaited: **build** — `seq + 1`, the ledger and the instantaneous values at `t`,
   `activity` = the mode, `windowMs = t − windowStart`, then `windowStart = t`, the observation cleared,
   `dirty = false`, `lastBuildAt = t`, `lastActivity` = the mode; when its observation age is above 1000 ms it is
   `dropped stale`, otherwise written at once (`write`, awaited from `t`). When due and `maxInFlight` reports are
   awaited: discard (the window is lost, `saturated`), `dirty = false`. When `dirty` and not due: `wake` at
   `lastBuildAt + minIntervalMs` (once per distinct time).

**Answers** (only from the current connection; events of an ended one are ignored). An `ack` matches an awaiting
report by `run.id`, `seq` and `bodySha256`; a matched one is `delivered` (`accepted` or `duplicate`; the last
delivery time, the latency sample below and `rank` are taken from it, and the five strike counts return to 0); when
the connection has been `open` for at least 60 s, `failures = 0`. Anything else is `unmatched`. An `error` whose
`run` matches an awaiting report drops it as `rejected`; its code then gives the reaction below, also for `run: null`.
When a `fatal` error's reaction leaves the connection up, the client aborts it and counts a failure, so the close that
the service sends after it is never acted on. A `closing` connection is closed with `close 1000` once nothing is
awaited.

Whenever a connection ends — `abort`, `close`, a close by the service, a failed handshake — the reports it still
awaits are `dropped unknown` (their outcome is not known; they are never resent) and the connection is `closed`.

**Failures** (a refused handshake whose reaction does not stop, wait or start over, a deadline, an unexpected close
or abort, a fatal error): the connection ends, `failures + 1`, `reconnectAt = t + d × jitter` with `d` = 500, 1000,
2000, 4000, 8000, 16 000, then 30 000 ms for the 1st, 2nd … failure (jitter in [0.8, 1.2]; the fixtures use 1).
`Retry-After` always wins: `rateLimitedUntil = max(current, t + s)` with `s` clamped to 5 s – 1 h (60 s when a `429`
or a `4429`/`4503` close gives none); a wait is not a failure. A `stop` aborts a connection that is still up.

**Reactions** to an `error` code, a handshake rejection (its HTTP status and v1 error body) or a close code; an
explicit `error` received on a connection takes precedence over the close code that follows it:

| Code or close | Reaction |
| --- | --- |
| `timestamp_out_of_window` | correct the clock (11.6, `serverTime`); a handshake rejection is a failure |
| `nonce_replayed` | `nonceStrikes + 1`; at 3 `stop nonce`; a handshake rejection is a failure |
| `signature_invalid` | `react recheckRegistration` (REPORTING 8.3: pending key, then `POST /v1/devices`); `signatureStrikes + 1`, at 3 `stop keyMismatch`, else `close 1000` and a failure |
| `api_key_required`, `api_key_invalid`, close `4001` | `stop apiKey` |
| `forbidden`, close `4003` | `stop forbidden` |
| `unknown_device`, close `4004` | `react reRegister` (at most once per hour, REPORTING 8.3), failure |
| `username_mismatch` | `react rename` |
| `seq_conflict` | `abort`, `react newRun`: a new `run.id` with `seq` from 1 and a new window (the mode, `failures` and waits stay); it connects at the next tick |
| `run_conflict` | `close 1000` (every awaiting report `dropped unknown`), `runConflicts + 1`; at 2 `stop clientState`, else reconnect at the next tick |
| `version_unsupported` | `react refreshDiscovery`, `stop upgrade` |
| `payload_too_large`, close `1009` | `react refreshDiscovery`; a close is a failure; `oversize + 1`, at 3 `stop incompatible` |
| `report_stale` | nothing more |
| `rate_limited`, a `503` with `retryAfterSeconds`, close `4429` / `4503` | `abort`, `wait` (`Retry-After` as above) |
| `gone`, close `4410` | `stop gone` (reporting turns off, REPORTING 8.3) |
| close `4009` | `stop replaced` (another connection of this device took over) |
| close `4000` | failure (reconnect with the current key) |
| close `1002`, `1003`, `1007` | `stop incompatible` |
| `bad_request`, `payload_invalid`, `device_mismatch`, `not_found`, `method_not_allowed`, other 4xx | `rejectStrikes + 1`, at 3 `stop rejected`; a handshake rejection is also a failure |
| a `5xx` code, close `1000` not asked for, `1001`, `1011`, `1006` and every other close | failure |

A refused handshake takes the code of its v1 error body (`retryAfterSeconds` from the body, else the `Retry-After`
header, delay seconds only); a body that cannot be read is classified by its status: `401` as `signature_invalid`,
`403` as `forbidden`, `404` as `unknown_device`, `410` as `gone`, `413` as `payload_too_large`, `429` as
`rate_limited`, `503` with a `Retry-After` header as `rate_limited`, any other 4xx as `bad_request`, 5xx and others
as a failure. Every refused handshake whose reaction does not stop, wait or start over is also a failure. `stop`
ends automatic attempts until the user acts (`stop mismatch` and `stop replaced` offer *Try Again*, which clears the
stop and reconnects) or the settings change; `stop gone` turns reporting off.

**`ready`.** A valid `ready` (on an `opening` connection) whose six limits equal the document's opens the
connection: `readyAt = t`, discard, `dirty = true`, `lastBuildAt` none; its limits govern the connection. A `ready`
that differs: `close 1000`, `react refreshDiscovery` (forced, once), and the next connection waits for the refreshed
settings (`settings`) and uses them; a second differing `ready` before a matching one, a failed refresh or a document
without the capability (`settings` with none while waiting) gives `stop mismatch`. A refreshed document without the
capability at any other time makes the transport unavailable. Nothing is written before a valid `ready`. *Try Again*
(`retry`) clears a `stop`, the strike counts, the mismatch flags and `failures`, and connects at the next tick.

**Latency.** For each delivered report with an observation the client keeps `answer time − observed` (monotonic,
the conservative upper bound of REPORTING-WEBSOCKET 12) in a ring of the last 512 samples; settings show its p50 and
p95 next to the counters (DESIGN 11).

**Fixtures** (`report-vectors.json` → `websocket`): `discovery` (document → stream settings or `null`), `url`, the
signed `handshake` and `report` of REPORTING-WEBSOCKET 14, `encoding` (body → message text with given headers),
`realtime`, `messages` (service message text → parsed fields, `{"type":"other"}` or `"invalid"`), `rejections`
(status, body, `Retry-After` → code and wait), `backoff`, `latency` (samples → p50 and p95, nearest rank) and
`scheduler`. A scheduler case gives `config` (stream settings, `heartbeatSeconds`, `available`) and events at
monotonic ms: `tick` (`active`, `changed`, `observedAgo` — the observation is `t − observedAgo` —, `events`; `until`
and `step` repeat it), `open` (101 with the subprotocol), `ready` (`limits` that differ from the configured ones),
`ack` (`seq`, `status`, `sha` `"match"` or `"other"`), `error` (`seq` or none, `code`, `httpStatus`, `retryAfter`,
`fatal`), `close` (`code`, sent by the service or the network), `reject` (a refused handshake: `status`, `code`,
`retryAfter`), `settings` (refreshed stream settings, `null` for none) and `retry` (*Try Again*). Events at the same
time run in the listed order; a requested wake-up becomes a tick without new data (the `active` of the latest tick)
unless a listed tick has the same time. Writes are instant. `expect.log` lists every action as text — `<t> connect`,
`abort`, `close 1000`, `build <seq> <activity> <windowMs> <observationAgeMs or ->`, `write <seq>`,
`delivered <seq> <status>`, `dropped <seq> <stale|rejected|unknown>`, `saturated`, `react <name>`, `stop <reason>`,
`backoff <reconnectAt>`, `wait <rateLimitedUntil>`, `wake <at>` —, `expect.counters` the counters other than 0,
`expect.latency` the samples, `expect.state` the connection, `seq`, `failures`, `stop` and the last delivery time.
The expected values were written by hand from this section; the simulator and both apps must reproduce them.

### 11.10 Performance score (extension `perfScore`)

User's decisions (2026-10-29): live reporting carries the performance score (6.9) for **ranking and statistical
analysis** — the highest 性能 with its form and the thinking speed, overall and per model, plus per model and source
the **sufficient statistics** of the score (6.11 *Records*) for the work that completed since the previous report, so
that a service recomputes the exact pooled score of any set of reports, users and days with the 6.9 formula and its
constants and weighs by sample size. It replaces the retired `taskScore` extension. It rides with the `models`
section: no switch, section or consent of its own; DESIGN 11 says it under the `models` switch, and the README privacy
sections name it. The protocol is `spec/REPORTING-EXTENSIONS.md` section 9 (kept with the partner documents).
`spec/tools/report_perf_score.py` implements this section and checks `spec/fixtures/report-vectors.json` →
`perfScore`.

**Active.** The extension is *active* for a report when the confirmed document has `extensions.perfScore` equal to the
JSON integer `1` (a missing value, `null`, `true`, `"1"` or another number is not) and the report carries `models` by
consent: the document lists `models`, `maxModels` ≥ 1 and the user's `models` switch is on (11.1). A report while it is
inactive carries nothing of this section, and its models list is exactly that of 11.3 and 11.7 (*Legacy* below aside).
A refreshed document that adds or drops the capability takes effect at once and asks for no new consent (REPORTING 3.3
lists the changes that do; existing users are not asked again).

**Body.** With the extension active the body adds:

- a top-level object `perfScore`, after `models` and before `realtime` (11.9); it stays when the size rule drops
  `models`;
- on every `models[]` entry, after its other fields: `perfScore` (the same shape) and `perfStats` (an array, empty when
  the statistics ledger has no row of that model).

`perfScore` is `{score, form, thinkingTokS}`:

| Field | Value |
| --- | --- |
| `score` | the set's value (6.9 *Values*) rounded half away from zero, an integer ≥ 0, at most 10 000 000 (a larger value, which only a broken log could give, is sent as 10 000 000); `null` exactly when `form` is `none` |
| `form` | `live`, `resting` or `none` (6.9 *Values*) |
| `thinkingTokS` | the set's `liveThinking` (6.9 *Live thinking*), rounded to 0.1 |

At the top level the set is all enabled sources — the value the menu bar or taskbar block shows — with the all-sources
sums. Per model it is the agents of that set whose current model (the model the agents list shows for it, as for
`models[].generating`, 11.2) resolves to the entry's id (11.3), with the *model sums* of 6.9 *Live thinking* added over
the raw models that resolve to that id. The top-level value is the highest of every agent, not of the listed entries:
a model with nothing else to report has no entry.

**Membership.** With the extension active, `models[]` also lists every id that an agent of the set is *live* with (an
agent waiting for a tool is in phase `tools` and has no increment) and every id with a row in the statistics ledger
(below); `sources` adds the sources of those agents and rows. A model that is only resting gets no entry. Order,
`maxModels` and `other` stay as 11.3 says. The merged `other` entry's `perfScore` is the set rule over the merged ids'
agents (the highest live score, else the highest resting, else none), its `thinkingTokS` the sum of their unrounded
model sums, rounded once, and its `perfStats` their rows added up per source (latency buckets per bucket, `toolLnSum`
unrounded, then rounded once).

**Statistics.** `perfStats` has one row per source, in the source order of section 1, with the 6.11 record fields of
the completions counted (below) since the previous build:

| Field | Value (each completion adds) |
| --- | --- |
| `source` | the agent's source; one of the entry's `sources` |
| `n`, `outputSum`, `durationMsSum` | a measured response: 1, its `output`, its duration `endMs − startMs'` (3.3) |
| `latencyBins` | sparse `[[k, count], …]`, ascending `k`, only counts ≥ 1: the response's `firstMs − startMs` in bucket `k` of 6.11 when both exist and `firstMs ≥ startMs` |
| `reasonN`, `reasonOutput`, `reasonDurationMsSum` | a response with `min(reasoning, output) > 0` of a source other than DeepSeek Harness: 1, that minimum, its duration |
| `cacheN`, `cacheInput`, `cacheCached` | a response with `input > 0` of a source other than Hermes Agent: 1, `input`, `cachedInput` |
| `toolN`, `toolLnSum`, `toolFailed` | a tool call: 1, `ln max(resultMs − callMs, 50)` (sent rounded half away from zero to 6 decimals), 1 when `failed` is true |
| `activeMs` | the online union rule of 6.11, per agent and resolved id, over the counted intervals in the order they complete |

A row is listed when its `n + toolN ≥ 1`. The sums are additive across reports, users, sources and time; the pooled
score of any set of rows is 6.11 *Pooled score* (T, L, N, R, H, U, S from the summed fields, a score only from
`Σ n ≥ 20`), so a service ranks with exactly the app's formula and constants.

**Watch.** The *watch* is on at a tick when reporting is on for a confirmed and registered service, the network switch
is on, reporting is not paused, no error or `stop` needs the user (REPORTING 8.3, 11.9), the extension is active and
seeding has finished (6.4). Transient waits leave it on: a backoff, a `Retry-After`, quiet, a sleep gap, a new run
(`seq_conflict`, a change of transport, `run_conflict`).

**Counting.** While the watch is on:

1. a **measured response** counts once, at the tick at which it first becomes measured (its completion, 6.11), when
   the report ledger counted its key (11.4: read live, not while seeding, `endMs ≥ nowMs − 120 000`, its source
   enabled), with its values at that moment, under the resolved id (11.3) of its model and its source;
2. a **tool call** (6.10) counts once, when its first result is read live (not while seeding) with
   `resultMs ≥ nowMs − 120 000`, `0 ≤ resultMs − callMs ≤ 15 min` and its agent's source enabled, under the resolved
   id of the action's `model` (the response that issued it) and its agent's source;
3. each counted interval (`[startMs', endMs]`, `[callMs, resultMs]`) adds to `activeMs` by the online union rule
   (6.11), with one `coveredUntil` per agent and resolved id, kept in memory until a relaunch.

When the ledger already holds 100 000 responses (Σ `n`), a further response is dropped, not deferred, and likewise for
100 000 tool calls. Nothing else is counted: completions read while seeding, before the watch was on, or that are older
than 2 minutes when read (a session found late) are history.

**Statistics ledger.** The rows counted since the previous build, per resolved id and source. A *build* (11.5, 11.9)
with the extension active takes the whole ledger into `models[].perfStats` and empties it; a build whose `models` the
size rule dropped empties it too, and those completions are lost. Discards (11.5 steps 2, 5 and 6; 11.9 *discard* and
`saturated`) leave it alone: completions are outcomes, not usage of a window, so work that completes during a quiet
period, a sleep or a backoff goes out with the next built report. **Break**: at the tick the watch turns off —
reporting turned off, paused or switched to another service, the network switch off, the `models` switch off, a
refreshed document without `models` or the capability, an error or `stop` that needs the user, quitting — the ledger is
emptied, after a `leaving` report of that tick (11.5 step 4, 11.9 step 4) has taken it. A built report that is lost
loses its rows, which are never resent (REPORTING 6.2): across retries, duplicates, `seq_conflict`, new runs and
reconnections every completion is in at most one built report. The ledger is never persisted: a relaunch starts empty.
Completions are already activity through the report ledger (11.5 *Activity*); the statistics ledger adds none.

**WebSocket.** A tick is also *changed* (11.9) when the statistics ledger received a completion at it, or when a
`perfScore` the report would carry — the top-level one or an entry's, rounded as sent — differs from the last built
report's: a tool result changes the score while every token value stands still.

**Size.** The top-level `perfScore` always stays. The per-model fields go with `models` when 11.7 drops it; a step that
first drops the per-model Harness and mode breakdowns (REPORTING-EXTENSIONS 2, 3) keeps them.

**Other extensions.** An entry that exists only for this extension has zero usage: its `harnessRequests` is empty or
absent and its `modeUsage` absent, so their sums stay exact. Rows are not split by Harness beyond `source`, nor by
execution mode.

**Legacy (`taskScore`).** The retired task score extension: when `perfScore` is not active but the confirmed document
has `extensions.taskScore` equal to `1` and the report carries `models` by consent, the body carries the top-level
`taskScore` `{score: null, form: "none", thinkingTokS}` (the all-sources thinking speed, as above) and on every
`models[]` entry `taskScore` of the same shape with the entry's thinking speed and `taskStats: []` — and no extra
membership, no other field. A tick is *changed* when a `taskScore` the report would carry differs from the last built
report's. When both are active, only `perfScore` is sent. Services that still advertise `taskScore` keep receiving
the thinking speed until they advertise `perfScore` (REPORTING-EXTENSIONS 10).

**Never sent**, also with the extension: anything per request or per tool call (only sums per model and source within
one report); any time (start, end, first content, call or result); prompts, commands, outputs, paths, digests or tool
names; the components as the card shows them, baselines, the history records of 6.11 and the work signals of 6.10.

**Fixtures** (`report-vectors.json` → `perfScore`): `edges` (the latency bucket edges of 6.11), `capability` (a
discovery document and the models switch → the extension a report carries: `perfScore`, `taskScore` or none),
`assembly` (agents' values, model sums, the models of 11.3 and the statistics ledger → the top-level object and the
final `models[]`; one case in the legacy form), `ledger` (events in order — `watch`, `response` with `counted`, `call`
with `seeding`, `build` with `models: false` for a size drop, `discard`, `newRun`, `relaunch` — → the `perfStats` of
each build, `null` when `models` was dropped), `validation` (a body → the pointers a service that advertises the
extension rejects) and `receiver` (accepted reports → the pooled leaderboard of REPORTING-EXTENSIONS 9). The expected
values were written by hand; both apps run `capability`, `assembly` and `ledger` through their own code. The example
bodies are `report-examples/report-perfscore.json` (HTTP) and `report-perfscore-websocket.json`; the legacy bodies are
`report-taskscore.json` and `report-taskscore-websocket.json`; the model sums are checked by the `modelWindows` cases of
`perf-score-cases.json`.

## 12. System usage

The whole computer's CPU load and physical memory in use, shown beside the network rates (DESIGN 15; issue #95,
PR #96). Only the kernel's machine-wide counters are read — nothing per process — and nothing leaves the computer.
`spec/tools/system_usage.py` implements 12.2–12.4 and checks `spec/fixtures/system-usage-cases.json`; the three apps
run the same cases through their own code.

### 12.1 Sampling

- The sampler runs only while something shows its values: the bar block is shown (DESIGN 15: its switch on, the
  display mode not glyph only, on Windows also `settings.bar.show` on) or the dashboard is open. Otherwise no timer
  runs and nothing is read.
- On start it reads at once — the CPU baseline (no CPU value yet) and memory, which shows at once — then once per
  second. The CPU percent of a read is over the interval since the previous read.
- **History**: the samples of the last 60 s (time, CPU percent, memory percent), in memory only, never stored. It is
  dropped when the sampler stops, so a later start begins empty instead of drawing a line across the time nobody was
  sampling (the systems' own monitors start their graphs the same way).
- **Gaps**: a read more than 3 s after the previous one (the computer slept, the process was suspended) starts over:
  the history is dropped and the read is a new CPU baseline.
- **Failures**: a read that fails, or a counter that went backwards, gives an unknown value for that second (`–`, a
  break in the chart line, never a 0); the next read tries again. A failed CPU read leaves the previous good read as
  the baseline.

### 12.2 CPU

The share of time the logical processors were busy during the interval, averaged over all of them: 0 when all were
idle, 100 when every one was busy for the whole interval. Clamped to 0–100 and rounded half-up to an integer.

- **Windows**: PDH, `\Processor Information(_Total)\% Processor Time`, added with `PdhAddEnglishCounterW` (counter
  names are localized with the display language), collected with `PdhCollectQueryData` and read with
  `PdhGetFormattedCounterValue(PDH_FMT_DOUBLE)`. Status `PDH_CSTATUS_VALID_DATA` (0) or `PDH_CSTATUS_NEW_DATA` (1)
  with a finite value is a value; anything else is unknown. Not `% Processor Utility`, which follows the clock
  frequency and passes 100 under turbo; Task Manager moved to `% Processor Time` in Windows 11 24H2 (KB5053656).
- **macOS**: `host_statistics(mach_host_self(), HOST_CPU_LOAD_INFO)`, cumulative ticks summed over all processors.
  busy = `user` + `system` + `nice`, total = busy + `idle`. The counters are 32-bit and wrap: each difference is taken
  modulo 2³².
- **Linux**: the first line of `/proc/stat`, `cpu  user nice system idle iowait irq softirq steal guest guest_nice`
  (ticks summed over all processors). idle = `idle` + `iowait`; total = `user` + `nice` + `system` + `idle` +
  `iowait` + `irq` + `softirq` + `steal` (`guest` and `guest_nice` are already inside `user` and `nice` and are not
  added again); busy = total − idle. A missing trailing field counts 0. A field that went backwards is unknown.
- percent = Δbusy ÷ Δtotal × 100; Δtotal = 0 is unknown.

### 12.3 Memory

Physical memory in use and in total; percent = used ÷ total × 100, rounded half-up. A total of 0 or used above total is
unknown.

- **Windows**: `GlobalMemoryStatusEx`: total = `ullTotalPhys`, used = `ullTotalPhys` − `ullAvailPhys` (Task Manager's
  in-use share; `dwMemoryLoad`, Windows' own rounding of it, is not used, so the percent follows the same rounding on
  every platform).
- **macOS**: total = `sysctl hw.memsize`; `host_statistics64(HOST_VM_INFO64)`: used = (`internal_page_count` −
  `purgeable_count` + `wire_count` + `compressor_page_count`) × the page size (`host_page_size`) — Activity Monitor's
  Memory Used (App Memory + Wired Memory + Compressed).
- **Linux**: `/proc/meminfo`, `MemTotal` and `MemAvailable` (kB = 1024 B); used = `MemTotal` − `MemAvailable`. Without
  `MemAvailable` (kernels before 3.14) memory is unknown.
- **Logical processors** (the dashboard's caption): Windows `GetActiveProcessorCount(ALL_PROCESSOR_GROUPS)`, macOS
  `sysctl hw.logicalcpu`, Linux `sysconf(_SC_NPROCESSORS_ONLN)`.

### 12.4 Formatting

- **Percent**: the integer and `%`, no space: `14%`, `100%`; unknown `–`.
- **Memory amounts**: binary units, as the systems' memory tools show them (1 GB = 1024³ B; traffic's decimal units,
  10.11, are for network speeds): `16.6 / 31.9 GB`, used then total, each with one decimal, or an integer once its
  one-decimal value reaches 100 (`118 / 128 GB`, `99.9 / 128 GB`); always GB, so a small computer reads
  `0.8 / 3.8 GB`. Rounding is half-up; the decimal point is `.` in every language and the unit is not translated.
- Cases: `system-usage-cases.json` `cpu`, `memory` and `format`.

## 13. Skydive commands (Windows)

With Skydive enabled in Data Sources, each configured Codex `sessions` folder has a possible sibling
`skydive/tasks/com.openai.skydive.*/*/primary.sqlite3`. Discover these local stores every 10 seconds,
count each resolved file once and read only `history_items.kind` and `history_items.created` (Unix seconds).
Poll the live tail read-only at most once a second and periodically refresh the retained history.
Hide the readout when no account is readable. The Skydive switch initially follows the existing Codex setting.

The rate in `cmd/s` is the number of `command` rows in `(now − 5 s, now]` divided by 5. The dashboard's daily
count covers the retained commands from local midnight through now. A `command`, `command_result` or `reasoning`
row in the last 10 seconds keeps the taskbar block active. The optional orb readout follows the orb's quiet fade.
These are issued commands. One command may have several result rows. The metadata provides no token counts.
The dashboard nests Skydive under Codex. Its history detail and CSV show commands, result and reasoning
events, estimated active time, mean rate during activity, peak five-second rate, credits and cost. Each occupied
Unix second counts once across local stores. Consecutive event seconds separated by at most five seconds
include the intervening seconds within that calendar day. Peak uses five consecutive whole seconds.
Local history keeps per-day maxima across overlapping scans so source expiry preserves earlier totals.

Usage History uses the native summary cards, chart, keyboard navigation and hover details. The daily
chart switches between commands (with the average command rate), active time and estimated cost.
Select a day for the local hourly or minute chart. A short session spanning at most two hours initially
uses minutes. Empty time slots have no rate. A rolling peak is assigned to the slot where it occurs,
and elapsed seconds are split at clock boundaries. A repeated local clock minute during a daylight
saving transition combines both occurrences. The detailed CSV follows the visible scale and sort order.
Only day totals persist. Hide the intraday controls if the available events no longer match the saved
day. The daily summary and export remain available.

The [Skydive rate card](https://help.openai.com/en/articles/12642688-chatgpt-rate-card-for-plus-pro-and-business)
gives 50 credits/min at Default or 500 at Fastest, billed per second. The default USD 40 per 1,000 credits
uses the [US store](https://apps.apple.com/us/app/chatgpt/id6448311069) price of USD 20 per 500 credits.
The selected speed and price apply to the entire displayed range. This is a credit equivalent. Events miss
silent listening and give no indication of the included allowance or actual credit purchases.

Include this cost once in the local Codex source, today's amount, taskbar money block, orb and board
costs, history charts, breakdown, CSV and share card costs. Apply the same host, source and subscription
rules as for other Codex usage on each surface. A zero credit price keeps the credit count available.
Use cumulative rounding for intraday amounts so the CSV adds up to the day at micro-USD precision.
For a single Skydive store, the local Codex weekly estimate uses the same time split
into UTC minutes alongside the usual spend ledger (QUOTAS 10). Skip minutes attributed to another known
account. Recompute the cap and live estimate from that combined spend. The vendor reading stays unchanged.
No command becomes a token, request, model performance sample or data in outgoing reports.
