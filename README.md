<div align="center">

<img src="assets/icon/icon-1024.png" width="128" alt="Agent Speed icon">

# Agent Speed

**Feel your AI agents run.** A native racing instrument for the live token speed of Codex, Claude Code, Claude Desktop, DSH (DeepSeek Harness), OpenCode, Gemini CLI, omp, Antigravity, WorkBuddy, WorkBuddy AI, ZCode, Kimi Code CLI, Grok Build and MiniMax Code — calm when idle, on fire at the redline.

[English](README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md)

[![Release](https://img.shields.io/github/v/release/zoefix/agent-speed?style=flat-square)](https://github.com/zoefix/agent-speed/releases/latest)
![macOS 14+](https://img.shields.io/badge/macOS-14%2B-black?style=flat-square&logo=apple)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows)
[![License: MIT](https://img.shields.io/badge/license-MIT-green?style=flat-square)](LICENSE)

<img src="docs/images/hero.png" width="760" alt="Agent Speed floating orb and menu bar">

</div>

## Install

**macOS 14 or later** (Apple Silicon and Intel) **and Linux** (x86_64 and arm64) — paste into Terminal:

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh
```

**Windows 10 / 11** (x64 and ARM64) — paste into PowerShell:

```powershell
irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1 | iex
```

That's it. The installer downloads the latest release from GitHub, verifies its SHA-256 checksum, installs it and starts it. Run the same command again to update.

On Linux the script installs the AppImage into `~/.local/share/agent-speed`, where it updates itself from inside the app, and adds Agent Speed to the application menu. It needs glibc 2.35 or later on x86_64 (Ubuntu 22.04, Debian 12 and newer) and 2.39 on arm64 (Ubuntu 24.04, Debian 13 and newer). The tray icon needs a StatusNotifierItem host: KDE Plasma has one; on GNOME, enable the AppIndicator extension (built into Ubuntu). Prefer a package? The [latest release](https://github.com/zoefix/agent-speed/releases/latest) also has a `.deb` (`sudo apt install ./agent-speed_*_amd64.deb`), checked with `SHA256SUMS-Linux-<arch>.txt`.

<details>
<summary>Uninstall</summary>

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh -s -- --uninstall
```

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1))) -Uninstall
```

Add `--purge` / `-Purge` to remove settings as well. On Windows you can also uninstall from *Settings → Apps*.
</details>

## AI characters

<p align="center"><img src="docs/images/characters.webp" width="900" alt="The 17 AI characters standing together, one for each model maker"></p>

Right-click an orb and choose **Style → Character**: an AI character stands on your desktop and dances to your agents' speed — the faster they run, the bigger she moves. There are 17, one for each model maker: Claude, DeepSeek, Gemini, GLM, GPT, Grok, Hunyuan, JEV, Kimi, Llama, MiniMax, Mistral, Perplexity, Qwen, RWKV, Seed and Wenxin. The orb shows the one whose model is running fastest, or the one you choose. Speed, performance, network speed, cost and today's usage float beside her as cards, never hidden behind her. The characters download from this repository's releases the first time you switch, each checked against its size and SHA-256 before it is installed.

<p align="center"><img src="docs/images/character-orbs.webp" width="900" alt="Three character orbs with their speed, performance, network, cost and today cards"></p>

<p align="center"><sub>Art by ZipZipPipe, used with permission. DeepSeek-chan's original character by 上善无形 (CC BY-NC-SA 4.0).</sub></p>

## What you get

- **Floating orb** — a smoked-glass instrument with a 36-segment LED gauge. As speed climbs, so does its title — from *Walking* and *Bicycle* through *Bullet Train* and *Fighter Jet* to *Rocket* at the redline — while the gauge sweeps through the heat spectrum, a comet races around the ring, sparks fly, embers rise and every finished response sends out a shockwave. Beat your daily peak and it celebrates.
- **Six orb styles, as many orbs as you like** — *LED Gauge*, *Needle Tachometer*, *Liquid Energy*, *Reactor*, *Minimal Ring* and *Character*, where a downloadable AI character dances to the speed of the fastest model. Give each orb its own mix of sources (all of them, one tool, or Claude Code + Codex) and a glass name plate that stays legible on any wallpaper.
- **Menu bar / taskbar** — a compact gauge and number that never jitters, right where you look: tok/s, money, or tok/s with the live money rate over today's total, plus optional network speed. On Windows it lives inside the taskbar, next to the clock, in three sizes.
- **Dashboard** — a glowing line drawing of your current speed title's vehicle moves inside its orb — a walker, a bicycle pushing off, all the way to a rocket at the redline — plus a live chart, per-source speed, every active agent (including sub-agents) with its phase, and today's totals. Click a source to open its history.
- **Performance score** — a benchmark-style number for every agent's live setup, where 1000 is the reference and there is no upper limit: higher is faster. It combines output throughput, time to first content, thinking speed, tool pace, tool time, tool success and cache hits, and compares it with the same model's usual on your computer (the 14 days before today). It shows on the orbs, the leaderboard boards, the menu bar / taskbar and the dashboard (hover for the breakdown), and the usage history charts each model's daily trend.
- **Cost** — what your agents' work would cost at each model's API list prices: live money per second next to tok/s, today's cost in the dashboard and each day's cost in the history. US dollars by default, or any of 38 currencies with daily exchange rates; sources on a flat-rate subscription can be left out. The price table updates daily from this repository.
- **Network traffic** — upload and download speed per agent or for the whole computer, as two small lines on the orbs, in the menu bar / taskbar and in the dashboard, with each day's traffic in the history. On Windows, per-agent traffic needs a small optional helper service, installed once with administrator approval.
- **System usage** — the whole computer's CPU and memory usage: two columns in the dashboard with the percent and the last minute's chart, and optionally beside the network speed in the menu bar / taskbar (Linux: the dashboard only). Read only while shown.
- **Title themes** — nine ladders of speed titles: *Vehicles*, *Animals*, *Beaufort Scale*, *Cosmos*, *Cultivation*, *Martial Arts*, *Arcane Ranks*, *Game Ranks* and *Engineer Career* — or up to eight sets of your own. Outside *Vehicles*, the dashboard orb shows a glowing title badge.
- **Usage history** — every day since your oldest log: output, input and total tokens, requests, average speed and peak, cost and network traffic, charted by source over today, yesterday or any date range, with per-model speed and CSV export. Only daily totals are kept, so your history survives even after your tools delete old logs.
- **Share Your Stats** — turn a daily, weekly, monthly, yearly or Career summary (including past periods) into a 1080×1350 image with one click, with an MVP title and motto you can reroll via *Shuffle Title* plus the top-spending model maker's AI character from full-size art. Uncheck *Show cost* if you like, then use *Copy Image*, *Save…* as PNG or *Share…* (macOS and Windows system share menu); everything is computed and rendered locally, with no project names or conversation content.
- **Remote hosts (optional)** — watch agents working on your Linux servers over SSH right next to local ones: your own SSH config and keys, a small read-only helper placed on the host automatically, only token counts, times and models sent back, never conversation content; on Windows, WSL distros too; orbs, boards, the dashboard and the usage history can show each host on its own or all together.
- **Local network (optional)** — show your live speed on a homemade desk display, a smart home hub or a script: devices on your network read it over HTTP, WebSocket or TCP with an access key, or the app sends it to the devices you add by UDP (also as a broadcast) or HTTP POST. Only speed numbers, only on your local network; see the [developer guide](spec/LAN.md).
- **Live reporting (opt-in)** — off by default; if you like, share your live numbers with an API you pick, such as the [Codex Radar](https://codexradar.com/) speed ladder, under a username you choose. Never conversation content, files or project names — see [Privacy](#privacy).
- **Execution modes** — show confirmed Standard / Fast / Ultrafast modes and native accelerator, model-variant or routing choices across supported agents, with defaults and unknown values kept distinct. History has a separate mode CSV; measurement formulas stay the same.
- **Profile and devices (optional API extension)** — preview, change or remove an avatar, and link devices through an approved one-time code. Your receiver must support the [new API schema](spec/report-schema.json); each device keeps its own key and unlinking preserves accounted history.
- **Native everywhere** — SwiftUI + AppKit on macOS, WPF with Fluent/Mica on Windows, Qt 6 on Linux. Light, dark or automatic theme. English, 繁體中文, 简体中文, 日本語.
- **Humane** — effects intensity from *Off* to *Max*, respects Reduce Motion and high contrast, click-through mode, magnetic edges, remembers its place on every display, launches at login.
- **Out of the way** — with *Tuck away at screen edges* on, an orb or board docked at an edge folds into a slim handle that still shows its live speed; point at it to bring it back.
- **Always current** — checks GitHub Releases in the background and updates with one click, verified by SHA-256.

<p align="center"><img src="docs/images/orb-styles.png" width="760" alt="The five orb styles: LED Gauge, Needle Tachometer, Liquid Energy, Reactor and Minimal Ring"></p>

<p align="center"><img src="docs/images/orbs.png" width="760" alt="Several orbs, each with its own sources and a glass name plate"></p>

<p align="center"><img src="docs/images/hero-vehicle.gif" width="480" alt="The vehicle inside the dashboard orb, from bicycle to rocket"></p>

<p align="center"><img src="docs/images/dashboards.png" width="560" alt="Dashboard in dark (tok/s) and light (cost per second), with today's cost and network traffic"></p>

<p align="center"><img src="docs/images/history.png" width="760" alt="Usage history window with daily output and cost"></p>

## How speed is measured

Agent Speed reads the transcripts your agents already write on your disk:

| Source | Folder |
| --- | --- |
| Codex (CLI, IDE, desktop) | `~/.codex/sessions` and `archived_sessions`, compressed logs included (or `$CODEX_HOME`), plus every Codex account you added in Orca |
| Claude Code (CLI, IDE) | `~/.claude/projects` (or `$CLAUDE_CONFIG_DIR/projects`) |
| Claude Desktop (Code and agent sessions) | `~/.claude/projects`, told apart automatically |
| DSH (`dsh`, desktop and CLI) | `~/.dsh/sessions` (or `$DSH_HOME/sessions`) |
| OpenCode (CLI and desktop) | `~/.local/share/opencode/opencode.db` (or `$XDG_DATA_HOME/opencode`) |
| Gemini CLI | `~/.gemini/tmp` (or `$GEMINI_CLI_HOME/.gemini/tmp`) |
| omp (oh-my-pi) | `~/.omp/agent/sessions` and every profile in `~/.omp/profiles` (or `$PI_CODING_AGENT_DIR/sessions`) |
| Antigravity (`agy` CLI, desktop app, IDE and extensions) | `~/.gemini/antigravity-cli`, `~/.gemini/antigravity` and `~/.gemini/antigravity-ide` (their `conversations` folders), T3 Code's stores `~/.t3/userdata/providers/antigravity/*/antigravity-acp` (or `$T3CODE_HOME/userdata/providers/antigravity/*/antigravity-acp`), and Orca's session folder, one subfolder per chat (`~/Library/Application Support/orca/agy-sessions`, `%APPDATA%\orca\agy-sessions` or `${XDG_CONFIG_HOME:-~/.config}/orca/agy-sessions`; on Windows also `~/.gemini/sessions`) |
| WorkBuddy (Tencent, China edition) | `~/.workbuddy/projects` |
| WorkBuddy AI (international edition) | `~/.workbuddy-ai/projects` |
| ZCode | `~/.zcode/cli/db/db.sqlite` (or `$ZCODE_DATA_BASE_DIR/.zcode/cli/db`) |
| Kimi Code CLI (TypeScript v2) | `~/.kimi-code/sessions` (or `$KIMI_CODE_HOME/sessions`) |
| Grok Build | `~/.grok/sessions` (or `$GROK_HOME/sessions`) |
| Pi (Pi Coding Agent, PI-Desktop) | `~/.pi/agent/sessions` (or `$PI_CODING_AGENT_DIR/sessions`), plus Pi's own custom session folder when one is set; PI-Desktop's `~/.pi-desktop/sessions` (or `$PI_DESKTOP_DATA_DIR/sessions`), or wherever you moved its data |
| OpenClaw (a Gateway on this computer) | the agent databases `~/.openclaw/agents/*/agent/openclaw-agent.sqlite`, in every profile folder `~/.openclaw-<profile>` too (or `$OPENCLAW_STATE_DIR`) |
| Hermes Agent | `~/.hermes/logs` and each profile's `logs` (Windows `%LOCALAPPDATA%\hermes`; or `$HERMES_HOME`) |
| Factory Droid (`droid`, Factory Desktop) | `~/.factory/sessions` |
| Devin CLI | `~/.local/share/devin/cli/sessions.db` (Windows `%APPDATA%\devin\cli\sessions.db`; or `$XDG_DATA_HOME`, `$CHISEL_SESSION_DB`) |
| Qoder IDE (international and China editions) | `SharedClientCache/cache/db/local.db` in the `Qoder` and `QoderCN` app data folders (macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux `~/.config`) |
| Qoder CLI (`qodercli`, `qoderclicn`) and the Qoder desktop app | `~/.qoder/projects` and `~/.qoder-cn/projects` (or `$QODER_CONFIG_DIR`, `$QODERCN_CONFIG_DIR`) |
| CodeBuddy Code (`codebuddy`, `cbc`) | `~/.codebuddy/projects` (or `$CODEBUDDY_CONFIG_DIR/projects`) |
| OpenBitFun (desktop app and `openbitfun`) | the ledger `openbitfun/data/token_usage/records` in the app data folder (macOS `~/Library/Application Support`, Windows `%APPDATA%`, Linux `~/.config`; or `$OPENBITFUN_USER_ROOT`) and `~/.openbitfun` (or `$OPENBITFUN_HOME`) |
| Command Code (`cmd`, `cmdc`; CLI and VS Code extension) | `~/.commandcode/projects` (`$HOME/.commandcode/projects` when `HOME` is set, also on Windows) |
| Qianwen Go (千问 Go!, the desktop app's local tasks; Windows and macOS) | `qwen-agent` in the app's data folder (Windows `%LOCALAPPDATA%\Qianwen\User Data`, macOS `~/Library/Application Support/Qianwen`), or one account's `projects` folder |
| MiniMax Code (`mcode` CLI and the desktop app's local mode) | `~/.minimax/v2/sqlite/runtime-state.sqlite` (Windows `%USERPROFILE%\.minimax`; or `$MINIMAX_DATA_DIR`, `$MAVIS_DATA_DIR`) and every profile folder `~/.minimax-<profile>` |
| Alma (desktop app and `alma-server`) | `~/Library/Application Support/alma/chat_threads.db` (Windows `%APPDATA%\alma`; Linux `~/.config/alma` and, for `alma-server` on its own, `~/.local/share/alma`; or `$ALMA_DATA_DIR`) |

**OpenAI Skydive on Windows** appears under Codex in Sources. Select Skydive to chart commands, active time and estimated cost. Choose a day to view, sort and export hourly or minute details as CSV. Daily totals remain after the local events expire. Estimates from [local events](spec/METRICS.md#13-skydive-commands-windows) contribute to Codex costs today, in Usage History and in the local weekly quota estimate. The taskbar, orbs, boards and share cards also include these costs. Choose the speed and price per 1,000 credits in **Settings → Data Sources → Codex · Skydive**. Silent listening may be missing. Actual charges depend on your plan and credits.

Qianwen Go records usage when each model call completes. The live estimate uses recent calls. Timing resumes after the last parallel tool result. The points balance and the 5-hour and 7-day limits come from the desktop app's latest local cache, separate from session folders. Open the quota panel in Qianwen Go to refresh the cache. Its reader has a separate switch in Settings → Data Sources. Cloud tasks and ordinary chats are excluded. Qianwen has no Linux app, so the Linux version has no Qianwen Go source.

Thinking speed uses the provider's reasoning count when available. Otherwise, `≈` marks an estimate based on the relative weighted lengths of reasoning, replies and tool calls within the same response. Reasoning is part of total output. The score card requires three responses with reasoning among the latest 20 timed responses in 30 minutes.

Grok Build supplies native per-turn model batches: token counts, API duration and the actual number of model calls enter the same speed engine. Child usage is already included in its parent and is counted once; child activity remains visible. Its individual-call timeline is not stored, so intra-batch concurrency cannot be reconstructed.

**Speed = output tokens ÷ the real time the model spent on them** — from the moment the request was sent until the response finished, including time to first token. Parallel agents add up. While a response is still streaming, it is estimated from that agent's recent measured speed and corrected with the measured value the instant it completes. Optionally you can switch to *total throughput* (input + output).

The full, testable specification lives in [`spec/METRICS.md`](spec/METRICS.md). All three apps are verified against the same fixtures and an independent [reference implementation](spec/tools/reference.py).

Ordinary Claude Desktop chat conversations are not stored on your computer, so they cannot be measured; WorkBuddy conversations that run in the cloud, as well as MiniMax Code's desktop cloud tasks and web version, are not counted either. A chat that Alma hands to another agent, such as Claude Code or Codex, counts under that agent.

With Qoder's own models, Qoder CLI and the Qoder desktop app keep no token usage on your computer (every count in their records is 0), so only sessions and status show. Start `qodercli` with `QODER_EXPOSE_TOKEN_USAGE=1` (China edition: `QODERCN_EXPOSE_TOKEN_USAGE=1`) to get tokens and speed; for the desktop app, set the variable for the app itself and reopen it: on a Mac run `launchctl setenv QODER_EXPOSE_TOKEN_USAGE 1` in Terminal (again after each logout or restart), on Windows add a user environment variable of that name.

## Privacy

Read-only. Local-only. No telemetry, no accounts. Agent Speed makes only three kinds of automatic network requests, and each one sends nothing about you: the update check against GitHub Releases, a daily download of the public model price table from this repository (GitHub, with jsDelivr as a mirror), and — only when you show costs in a currency other than US dollars — a daily download of public exchange rates (open.er-api.com, with the fawazahmed0 currency API and Frankfurter as fallbacks). Every user requests the same files, so no server learns your currency, models or usage. One switch in Settings turns all network access off; costs then use the price table and rates shipped with the app. Agent Speed never stores or displays conversation content — only token counts, model names and project folder names. The usage history keeps only daily totals (including each day's API-equivalent cost) and each model's daily performance figures, in a small database on your computer (`~/Library/Application Support/AgentSpeed`, `%LOCALAPPDATA%\AgentSpeed`), and can be cleared in Settings. Updates are verified against the release's SHA-256 checksums before they are installed; the checksums are published with the release, so they catch corrupted or tampered downloads, not a compromised repository. The price table is plain data checked against strict rules; it is not signed.

Network traffic: Agent Speed counts how many bytes programs send and receive, on this computer only. It never reads content, addresses or destinations; only live reporting (below), if you turn it on, sends your agents' byte counts to the service you chose. On Windows, per-agent traffic needs an optional helper service that runs as the restricted Local Service account and only counts bytes per process; it is installed and removed with one administrator prompt each ([details](spec/WINDOWS-SERVICE.md)).

Remote hosts (optional): for every Linux host you add in Settings, Agent Speed connects with the system `ssh` and your own SSH configuration (it never stores or asks for a password). On the first connection it places a read-only helper matching this version in `~/.cache/agent-speed` on the host and checks its SHA-256 before running it. The helper reads that host's logs with the same rules as on your computer and sends back only token counts, times, models, project folder names and daily totals, never conversation content; it opens no network connection and writes only into its own folder (a usage-history cache and a time zone file). With the network master switch off, nothing connects. On Windows a WSL distro can be added as a host as well: Agent Speed starts the same helper inside it with `wsl.exe` instead of `ssh`, so agents running in WSL show their live speed. It never starts a stopped distro, and as it goes over no network it keeps running with the master switch off (the helper's quota requests still follow the switch).

On a Mac, Settings → Remote Hosts → Share This Mac is off by default. Once you turn it on, another Mac running Agent Speed can read this Mac’s live speed, usage history and quotas over SSH you already use. This Mac does not connect out, and nothing is copied onto it. Turn sharing off, or turn the network switch off, and other Macs can no longer read it. Linux hosts are unchanged.

Local network (optional): only while you turn it on in Settings → API → Local Network. Devices on your network that present the access key can read the live speed from one port (Bonjour name `_agentspeed._tcp`), and the app sends it to the addresses you add — only local network addresses, never through a proxy. It sends output speed, its estimated share, working session counts, a one-minute history and this computer's name; never conversation content, models, projects, paths or costs. It travels as plain text on your network. With the network master switch off, the port is closed and nothing is sent.

Reasoning effort and speed: most agents write these into the logs above. For the rest, Agent Speed reads a few extra fields, read-only, and never conversation text. Four databases: OpenClaw's `trajectory_runtime_events` (only `trace.metadata` rows, selected in the query, and from them only the think level and fast mode; compressed rows are unpacked in memory and discarded), WorkBuddy's `workbuddy.db` (only `sessions.id` and `sessions.thought_level`), PI-Desktop's `pi.sqlite` (only a session's `thinking_level` and the folder of its project) and Hermes Agent's `state.db` (only the session's `model_config.reasoning_config`). These files are opened without creating any `-wal` or `-shm` file, and Hermes's only briefly. Config files, one setting each: Codex `config.toml` (`service_tier`), Gemini CLI `~/.gemini/settings.json` (`thinkingLevel` or `thinkingBudget` of an override for the agent's model), Antigravity `~/.gemini/config/config.json` (`vertexServiceTier`), WorkBuddy `settings.json` (`reasoningEffort`) and Hermes Agent `config.yaml` (`agent.reasoning_effort`, `agent.service_tier`). A value found only in a config file is shown with a 設定值 (config) mark, because the agent may not be using it, and is never counted in your history or statistics or sent in reports. A value that isn't recorded anywhere stays unknown; it is never guessed.

Performance score: Agent Speed computes each agent's performance score from the timing and token counts of its responses and from when its tool calls start and finish and whether they fail — never from what the prompts, commands or files say. The usage history keeps only per-model daily totals of these figures. Only live reporting sends anything of it, and only if you turn it on, leave model sharing on and the service supports it: the current score and per-model performance statistics (sums of output and duration, the first-content latency distribution, thinking, cache, tool-call counts, time and failures, and active time), for ranking and statistical analysis. It never sends anything about a single request or tool call, and no prompts, commands, paths or timestamps.

Live reporting (optional, off by default; the dashboard offers it once): if you turn it on for an API — for example a public leaderboard service such as the built-in Codex Radar speed ladder (`deng.codexradar.com`) — Agent Speed sends that service your live speed, the tokens used in the last few seconds and, if you leave them on, the API-equivalent cost in US dollars, your agents' network traffic, models in use (with, where the service supports it, each model's performance score, performance statistics and thinking speed) and a per-tool breakdown, together with the username you choose (it starts as your computer's name; one click picks a random one). It reports every few seconds while your agents work and stops when they rest. It never sends conversation content, prompts, commands or their output, file, folder or project names, or your usage history, and failed reports are never resent. Each report is signed with a key that stays on your computer; the service can tell that reports come from the same device, not whether the numbers are true. You can pause, turn it off, or ask the service to forget your device in Settings.

Optional API extensions also share per-model Harness counts, execution-mode metadata (service tiers such as Fast and Ultrafast, and the reasoning effort) and the performance figures above when model sharing is enabled and the service supports them. Avatar uploads and one-time device pairing happen only through explicit profile actions, with a receiver that supports the [extension schema](spec/report-schema.json); images never go into periodic reports. Paired devices retain independent private keys, and the network master switch also disables profile requests.

Every host Agent Speed may contact, and when, is listed in [`spec/NETWORK.md`](spec/NETWORK.md).

## Build from source

<details>
<summary>macOS (Xcode 26 or later)</summary>

```sh
cd macos
swift test
./scripts/build-app.sh          # → dist/AgentSpeed-macOS.zip
```
</details>

<details>
<summary>Windows (.NET 10 SDK; also cross-builds from macOS/Linux)</summary>

```sh
dotnet test windows/tests/AgentSpeed.Core.Tests
dotnet test windows/tests/AgentSpeed.Presentation.Tests
./windows/scripts/publish.sh    # → dist/AgentSpeed-Windows-{x64,arm64}.zip
```
</details>

<details>
<summary>Linux (CMake, g++ 12+; the app needs Qt 6.8 with Qt WebSockets)</summary>

```sh
cmake -S linux -B build -G Ninja -DAGENTSPEED_BUILD_TESTS=ON -DAGENTSPEED_BUILD_APP=ON
cmake --build build && ctest --test-dir build
linux/packaging/package.sh build dist 1.10.0   # → AppImage and .deb
```
</details>

## Project layout

```
spec/       measurement + design specification, shared fixtures, reference implementation
macos/      Swift package: AgentSpeedCore (engine) and AgentSpeed (SwiftUI app)
windows/    .NET solution: AgentSpeed.Core (engine), AgentSpeed.Presentation, AgentSpeed (WPF app)
linux/      C++ core and Qt 6 (QML) app, AppImage and .deb packaging
assets/     icon artwork
install.sh  install.ps1
```

## Friends

[Codex Radar](https://codexradar.com/)

## License

[MIT](LICENSE) © 2026 zoefix
