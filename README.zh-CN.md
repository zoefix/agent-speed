<div align="center">

<img src="assets/icon/icon-1024.png" width="128" alt="Agent Speed 图标">

# Agent Speed

**看见你的 AI agent 全速奔跑。** 为 Codex、Claude Code、Claude Desktop、DSH（DeepSeek Harness）、OpenCode、Gemini CLI、omp、Antigravity、WorkBuddy、WorkBuddy AI、ZCode、Kimi Code CLI、Grok Build 与 MiniMax Code 打造的原生实时 token 速度仪表——空闲时安静，冲到红线时全面燃烧。

[English](README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md)

<img src="docs/images/hero.png" width="760" alt="Agent Speed 悬浮窗与菜单栏">

</div>

## 安装

**macOS 14 及以上**（Apple Silicon 与 Intel）**与 Linux**（x86_64 与 arm64）——粘贴到终端：

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh
```

**Windows 10 / 11**（x64 与 ARM64）——粘贴到 PowerShell：

```powershell
irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1 | iex
```

就这样。安装程序会从 GitHub 下载最新版本、验证 SHA-256 校验码、安装并启动。之后重新运行同一行命令即可更新。

在 Linux 上，脚本会把 AppImage 装到 `~/.local/share/agent-speed`（之后可在 App 内更新），并加入应用程序菜单。x86_64 需要 glibc 2.35 以上（Ubuntu 22.04、Debian 12 起），arm64 需要 2.39 以上（Ubuntu 24.04、Debian 13 起）。托盘图标需要 StatusNotifierItem：KDE Plasma 已内置；GNOME 请启用 AppIndicator 扩展（Ubuntu 已内置）。偏好软件包安装的话，[最新版本](https://github.com/zoefix/agent-speed/releases/latest)也有 `.deb`（`sudo apt install ./agent-speed_*_amd64.deb`），可用 `SHA256SUMS-Linux-<arch>.txt` 核对。

<details>
<summary>卸载</summary>

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh -s -- --uninstall
```

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1))) -Uninstall
```

加上 `--purge` / `-Purge` 会同时删除设置。Windows 也可以在「设置 → 应用」中卸载。
</details>

## AI 娘

<p align="center"><img src="docs/images/characters.webp" width="900" alt="17 位 AI 娘的合照，每家模型一位"></p>

在悬浮窗上右键，选「**样式 → 角色**」，桌面上就会站着一位 AI 娘，跟着 agent 的速度起舞：越快动作越大。共 17 位，每家模型一位：Claude、DeepSeek、Gemini、GLM、GPT、Grok、混元、JEV、Kimi、Llama、MiniMax、Mistral、Perplexity、Qwen、RWKV、Seed、文心。悬浮窗会换成当前最快的模型那一位，也可以固定一位。速度、性能、网络速度、费用和今日用量化成卡片浮在她身旁，不会被她挡住。第一次切换时，角色会从本项目的 Releases 下载，每一位都先核对大小与 SHA-256 才安装。

<p align="center"><img src="docs/images/character-orbs.webp" width="900" alt="三个角色悬浮窗，身旁浮着速度、性能、网速、费用和今日卡片"></p>

<p align="center"><sub>画师：ZipZipPipe（经授权使用）。DeepSeek 娘原创角色：上善无形（CC BY-NC-SA 4.0）。</sub></p>

## 功能

- **悬浮窗**——烟熏玻璃质感的仪表，36 格 LED 表盘。速度一路攀升时，称号也跟着升级——从「步行」「自行车」到「高铁」「战斗机」，冲到红线就是「火箭」；表盘沿着热度光谱点亮、彗星绕圈疾驰、火花四溅、余烬升腾，每完成一次回应就释放一道冲击波；打破今日纪录还会庆祝。
- **六种悬浮窗样式，想开几个就开几个**——「LED 仪表」「指针转速表」「能量液球」「反应堆」「极简圆环」，以及「角色」：下载的 AI 娘会跟着最快模型的速度舞动。每个悬浮窗都能自由组合来源（全部、单个工具，或 Claude Code＋Codex），下方的玻璃名牌在任何壁纸上都清晰易读。
- **菜单栏／任务栏**——精简的仪表与数字，宽度固定不跳动；可显示 tok/s、金额，或 tok/s 加上实时花费与今日总额，也能加上网络速度。Windows 版直接嵌在任务栏里、时钟旁边，有三种大小可选。
- **面板**——圆形仪表里有一台跟着速度称号变化的发光线条载具：从步行、蹬着自行车出发，一路换到红线时的火箭；另有实时曲线、各来源速度、所有正在工作的 agent（含子 agent）及其状态、今日统计。点一下来源就能打开它的用量历史。
- **性能分数**——为每个 agent 当下的组合跑分：1000 是参考水平，没有上限，越高越快。综合输出吞吐、首段延迟、思考速度、工具节奏、工具耗时、工具成功率和缓存命中，并和同一个模型在你电脑上前 14 天的表现相比，告诉你现在比平常快还是慢。悬浮窗、排行看板、菜单栏／任务栏和面板都能看到（鼠标移上去就有完整分析），用量历史还有每个模型的每日趋势。
- **费用**——按各模型官方 API 标价估算 agent 的工作值多少钱：tok/s 旁的每秒实时花费、面板上的今日费用，以及用量历史里每天的费用。默认美元，也能选 38 种货币中的任意一种（每天更新汇率）；包月订阅的来源可以排除。价格表每天从本项目自动更新。
- **网络流量**——各 agent 或整台电脑的上传／下载速度，以两行小字显示在悬浮窗上，菜单栏／任务栏与面板也能看到，用量历史记录每天的流量。Windows 若要看各 agent 的流量，需要安装一次可选的小型辅助服务（需管理员同意）。
- **系统使用率**——整台电脑的 CPU 与内存使用率：面板以两栏显示百分比和最近一分钟的走势，菜单栏／任务栏也能在网络速度旁显示（Linux 仅在面板）。只在画面显示时才读取。
- **称号主题**——九套速度称号：「交通工具」「动物」「蒲福风级」「宇宙」「修真境界」「武学境界」「魔法位阶」「游戏段位」「工程师生涯」，也能自定义最多 8 组。选择交通工具以外的主题时，面板圆圈会显示发光的称号徽章。
- **用量历史**——从最早的记录开始，每天的输出、输入与总 token、请求数、平均速度与峰值、费用与网络流量，可按来源，以今天、昨天或任意日期区间绘成图表，并查看各模型的速度、导出 CSV。只保存每日汇总，即使工具删除了旧记录，历史也不会消失。
- **分享战绩**——一键将日报、周报、月报、年报或生涯记录生成 1080×1350 图片（也能往前翻看过往区间），附上可点「换个称号」重抽的 MVP 称号与座右铭，以及费用最高模型厂商的 AI 娘原图立绘。可取消勾选「显示费用」，通过「复制图片」、「保存…」为 PNG 或「分享…」（macOS 和 Windows 系统分享菜单）导出；全程本地计算与绘制，不含项目名称或对话内容。
- **远程主机（可选）**——在本机同时看见通过 SSH 在远程 Linux 服务器上工作的 agent：沿用你自己的 SSH 配置与密钥，自动在远程放置一个只读的小程序，只传回 token 数、时间和模型，从不传送对话内容；Windows 上的 WSL 发行版也可以添加；悬浮窗、看板、面板和用量历史都能按主机分开看或合并看。
- **局域网（可选）**——把实时速度显示在自制的桌面屏幕、智能家居或脚本上：局域网设备带上访问码，就能通过 HTTP、WebSocket 或 TCP 读取；也可以让应用通过 UDP（含广播）或 HTTP POST 主动发送到你添加的设备。只有速度数字，只在局域网内；详见[开发者文档](spec/LAN.md)。
- **实时上报（可选）**——默认关闭；想参与的话，可以用你取的用户名，把实时数字分享给你选择的 API，例如 [Codex Radar](https://codexradar.com/) 的速蹬天梯。从不发送对话内容、文件或项目名称，详见[隐私](#隐私)。
- **执行模式**——依据可靠记录显示 Standard／Fast／Ultrafast，以及各 agent 的加速卡、模型变体或路由选择，区分默认设置与未知；历史可单独导出模式 CSV，沿用既有测速公式。
- **头像与多设备（可选 API 扩展）**——预览、更换、移除头像，通过一次性配对码由原设备批准后合并身份；每台设备保留自己的密钥，解绑不影响已入账历史。接收端须支持[新版 API 结构](spec/report-schema.json)。
- **全原生**——macOS 使用 SwiftUI + AppKit，Windows 使用 WPF 与 Fluent／Mica，Linux 使用 Qt 6。浅色、深色、自动主题；繁體中文、简体中文、English、日本語。
- **人性化**——特效强度从「关闭」到「热血全开」，遵循「减弱动态效果」与高对比度设置，支持鼠标穿透、边缘磁吸、记住每块屏幕上的位置、登录时自动启动。
- **贴边收起**——开启「贴边时收起」后，停靠在屏幕边缘的悬浮窗或看板会收成一个细长的小把手，上面还能看到实时速度；指针移过去就展开。
- **永远最新**——后台检查 GitHub Releases，有新版一键更新，并以 SHA-256 验证。

<p align="center"><img src="docs/images/orb-styles.png" width="760" alt="五种悬浮窗样式：LED 仪表、指针转速表、能量液球、反应堆、极简圆环"></p>

<p align="center"><img src="docs/images/orbs.png" width="760" alt="多个悬浮窗，各自追踪不同来源并附玻璃名牌"></p>

<p align="center"><img src="docs/images/hero-vehicle.gif" width="480" alt="面板圆圈里的载具，从自行车到火箭"></p>

<p align="center"><img src="docs/images/dashboards.png" width="560" alt="深色（tok/s）与浅色（每秒花费）面板，含今日费用与网络流量"></p>

<p align="center"><img src="docs/images/history.png" width="760" alt="用量历史窗口，含每日输出与费用"></p>

## 速度怎么算

Agent Speed 只读取 agent 本来就写在你电脑上的记录：

| 来源 | 文件夹 |
| --- | --- |
| Codex（CLI、IDE、桌面版） | `~/.codex/sessions` 与 `archived_sessions`，含压缩记录（或 `$CODEX_HOME`），以及你在 Orca 里添加的每个 Codex 账号 |
| Claude Code（CLI、IDE） | `~/.claude/projects`（或 `$CLAUDE_CONFIG_DIR/projects`） |
| Claude Desktop（Code 与 agent 会话） | `~/.claude/projects`，自动区分 |
| DSH（`dsh`，桌面版与命令行） | `~/.dsh/sessions`（或 `$DSH_HOME/sessions`） |
| OpenCode（命令行与桌面版） | `~/.local/share/opencode/opencode.db`（或 `$XDG_DATA_HOME/opencode`） |
| Gemini CLI | `~/.gemini/tmp`（或 `$GEMINI_CLI_HOME/.gemini/tmp`） |
| omp（oh-my-pi） | `~/.omp/agent/sessions`，以及 `~/.omp/profiles` 里的每个配置文件（或 `$PI_CODING_AGENT_DIR/sessions`） |
| Antigravity（`agy` 命令行、桌面版、IDE 与扩展） | `~/.gemini/antigravity-cli`、`~/.gemini/antigravity`、`~/.gemini/antigravity-ide`（其中的 `conversations` 文件夹），T3 Code 的存储目录 `~/.t3/userdata/providers/antigravity/*/antigravity-acp`（或 `$T3CODE_HOME/userdata/providers/antigravity/*/antigravity-acp`），以及 Orca 的会话文件夹，每个对话一个子文件夹（`~/Library/Application Support/orca/agy-sessions`、`%APPDATA%\orca\agy-sessions`、`${XDG_CONFIG_HOME:-~/.config}/orca/agy-sessions`；Windows 另有 `~/.gemini/sessions`） |
| WorkBuddy（腾讯，国内版） | `~/.workbuddy/projects` |
| WorkBuddy AI（国际版） | `~/.workbuddy-ai/projects` |
| ZCode | `~/.zcode/cli/db/db.sqlite`（或 `$ZCODE_DATA_BASE_DIR/.zcode/cli/db`） |
| Kimi Code CLI（TypeScript v2） | `~/.kimi-code/sessions`（或 `$KIMI_CODE_HOME/sessions`） |
| Grok Build | `~/.grok/sessions`（或 `$GROK_HOME/sessions`） |
| Pi（Pi Coding Agent、PI-Desktop） | `~/.pi/agent/sessions`（或 `$PI_CODING_AGENT_DIR/sessions`），以及 Pi 自定义的会话文件夹；PI-Desktop 的 `~/.pi-desktop/sessions`（或 `$PI_DESKTOP_DATA_DIR/sessions`），数据移到别处时也能找到 |
| OpenClaw（在这台电脑上的 Gateway） | 代理数据库 `~/.openclaw/agents/*/agent/openclaw-agent.sqlite`，每个配置文件夹 `~/.openclaw-<配置>` 也包含在内（或 `$OPENCLAW_STATE_DIR`） |
| Hermes Agent | `~/.hermes/logs` 与每个配置的 `logs`（Windows 为 `%LOCALAPPDATA%\hermes`；或 `$HERMES_HOME`） |
| Factory Droid（`droid`、Factory Desktop） | `~/.factory/sessions` |
| Devin CLI | `~/.local/share/devin/cli/sessions.db`（Windows 为 `%APPDATA%\devin\cli\sessions.db`；或 `$XDG_DATA_HOME`、`$CHISEL_SESSION_DB`） |
| Qoder IDE（国际版与中国版） | `Qoder` 与 `QoderCN` 应用数据文件夹里的 `SharedClientCache/cache/db/local.db`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`） |
| Qoder CLI（`qodercli`、`qoderclicn`）与 Qoder 桌面 App | `~/.qoder/projects` 与 `~/.qoder-cn/projects`（或 `$QODER_CONFIG_DIR`、`$QODERCN_CONFIG_DIR`） |
| CodeBuddy Code（`codebuddy`、`cbc`） | `~/.codebuddy/projects`（或 `$CODEBUDDY_CONFIG_DIR/projects`） |
| OpenBitFun（桌面版与 `openbitfun`） | 应用数据文件夹里的账本 `openbitfun/data/token_usage/records`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`；或 `$OPENBITFUN_USER_ROOT`），以及 `~/.openbitfun`（或 `$OPENBITFUN_HOME`） |
| Command Code（`cmd`、`cmdc`；CLI 与 VS Code 扩展） | `~/.commandcode/projects`（设置了 `HOME` 时为 `$HOME/.commandcode/projects`，Windows 也一样） |
| 千问 Go!（桌面版的本地任务，Windows 与 macOS） | 应用数据目录中的 `qwen-agent`（Windows `%LOCALAPPDATA%\Qianwen\User Data`，macOS `~/Library/Application Support/Qianwen`），也可选择单个账号的 `projects` 目录 |
| MiniMax Code（`mcode` 命令行与桌面版的本地模式） | `~/.minimax/v2/sqlite/runtime-state.sqlite`（Windows 为 `%USERPROFILE%\.minimax`；或 `$MINIMAX_DATA_DIR`、`$MAVIS_DATA_DIR`），以及每个配置文件夹 `~/.minimax-<配置>` |
| Alma（桌面版与 `alma-server`） | `~/Library/Application Support/alma/chat_threads.db`（Windows 为 `%APPDATA%\alma`；Linux 为 `~/.config/alma`，单独运行的 `alma-server` 为 `~/.local/share/alma`；或 `$ALMA_DATA_DIR`） |

**OpenAI Skydive（Windows）** 在「来源 → Codex」下显示今日指令数和最近 5 秒的平均速度。点击 Skydive 可切换指令、活跃时长和费用图表。点一天的柱子可按小时或分钟查看、排序和导出 CSV。本机明细到期后保留每日汇总。按[本地记录](spec/METRICS.md#13-skydive-commands-windows)估算的费用计入 Codex 的今日费用、用量历史和本机周额度估算。任务栏、悬浮球、看板和分享卡的费用也包括这部分用量。可在「设置 → 数据来源 → Codex · Skydive」调整速度档位和积分单价。静默监听可能没有记录，实际扣费以账单为准。

千问 Go! 每次模型调用结束时写入用量。生成时沿用近期速度估算，工具并行执行时等最后一个结果返回再计时。积分、5 小时和 7 天额度取自千问桌面版最近一次缓存，和会话目录分开。打开千问 Go! 的额度面板可刷新缓存，在 Agent Speed 的「设置 → 数据来源」中可以单独关闭读取。云端任务和普通聊天不计入。千问没有 Linux 版，因此 Linux 版没有千问 Go! 来源。

「思考速度」优先使用单独记录的推理 token 数。缺少计数时，按同一次调用中推理、回复和工具调用的加权长度占比估算，显示 `≈`。推理 token 已包含在总输出中。性能卡取近 30 分钟内最新的 20 次有效响应，至少 3 次有推理记录才显示数值。

Grok Build 提供每回合、每模型的原生批次记录：Token、API 耗时与实际调用数交给同一套速度引擎计算。子 agent 用量已合并在父会话中，因此只计算一次，仍会显示子 agent 的活动状态；上游未保存每次调用的独立时间线，无法重建批次内的并行速度。

**速度＝输出 token ÷ 模型实际花在这些 token 上的时间**——从发出请求到回应完成，含等待第一个字。多个 agent 并行时会加总。回应仍在进行时，先以该 agent 近期的实测速度估算，完成的瞬间立即以实测值校正。也可以切换成「总吞吐量」（输入＋输出）。

完整且可测试的规格见 [`spec/METRICS.md`](spec/METRICS.md)。三个平台的程序都以同一份测试数据，以及一份独立的[参考实现](spec/tools/reference.py)交叉验证。

Claude Desktop 普通聊天对话不会保存在本机，因此无法统计；WorkBuddy 在云端运行的对话，以及 MiniMax Code 桌面版的云端任务与网页版也不计入。Alma 交给 Claude Code、Codex 等其他 agent 处理的聊天，会算在对应 agent 下。

Qoder CLI 与 Qoder 桌面 App 使用 Qoder 自家的模型时，Qoder 不会把 token 用量存到本机（记录里的数字都是 0），只能看到会话和状态。以 `QODER_EXPOSE_TOKEN_USAGE=1`（国内版 `QODERCN_EXPOSE_TOKEN_USAGE=1`）启动 `qodercli` 就会有 token 和速度；桌面 App 要把这个环境变量设给 App 本身再重新打开：Mac 在终端执行 `launchctl setenv QODER_EXPOSE_TOKEN_USAGE 1`（注销或重启后要再执行一次），Windows 新建同名的用户环境变量。

## 隐私

只读、只在本机运行，没有遥测、无需账号。Agent Speed 只会自动发出三种网络请求，而且都不会发送任何关于你的数据：向 GitHub Releases 检查更新、每天从本项目下载公开的模型价格表（GitHub，以 jsDelivr 为备用），以及仅在你选择以美元以外的货币显示费用时，每天下载公开汇率（open.er-api.com，以 fawazahmed0 currency API 和 Frankfurter 为备用）。每位用户下载的都是同一份文件，因此服务器无从得知你的货币、模型或用量。设置里的一个开关即可关闭所有网络连接，此时费用改用应用内置的价格表和汇率。Agent Speed 从不保存或显示对话内容，只显示 token 数量、模型名称、项目文件夹名称等信息。用量历史只保存每日汇总（含每日的 API 等值费用）和各模型每天的性能统计，存放在你电脑上的一个小型数据库（`~/Library/Application Support/AgentSpeed`、`%LOCALAPPDATA%\AgentSpeed`），可在设置中清除。更新在安装前会用该版本发布的 SHA-256 校验和验证；校验和与版本一同发布，因此能拦截损坏或被篡改的下载文件，但无法防范仓库本身被入侵。价格表是按严格规则校验的纯数据，没有数字签名。

网络流量：Agent Speed 只在本机计算各程序收发的字节数，从不读取内容、网址或连接对象；只有在你开启实时上报（见下文）时，才会把 agent 的字节数发送给你选择的服务。在 Windows 上，要显示各 agent 的流量需要安装可选的辅助服务；它以权限受限的“本地服务”账户运行，只统计每个程序的字节数，安装和卸载各需要一次管理员确认（[详细说明](spec/WINDOWS-SERVICE.md)）。

远程主机（可选）：对你在设置中添加的每台 Linux 主机，Agent Speed 会用系统自带的 `ssh` 和你自己的 SSH 配置连接（从不保存或询问密码），首次连接时把与本版本一致的只读小程序放到远程的 `~/.cache/agent-speed`，以 SHA-256 核对后运行。它用与本机相同的规则读取那台主机上的记录，只传回 token 数、时间、模型、项目文件夹名称与每日汇总，从不传送对话内容；它不建立任何网络连接，只写入自己的文件夹（用量历史缓存与时区文件）。网络总开关关闭时不会连接。在 Windows 上也能把 WSL 发行版添加为主机：Agent Speed 改用 `wsl.exe` 在发行版里启动同一个小程序，WSL 中的 agent 就能显示实时速度。它从不启动已停止的发行版；因为不经过网络，网络总开关关闭时仍会继续（小程序的额度查询仍遵守总开关）。

在 Mac 上，「设置 → 远程主机 → 共享这台 Mac」默认关闭。开启后，另一台正在运行 Agent Speed 的 Mac 可以用你已有的 SSH 读取这台 Mac 的实时速度、用量历史和额度。这台 Mac 不会连出去，也不会把程序拷到这台 Mac 上。关掉共享，或关掉网络总开关，其他 Mac 就读不到了。Linux 主机保持原样。

局域网（可选）：只在你于“设置 → API → 局域网”开启后运行。局域网内带上访问码的设备可以从一个端口读取实时速度（Bonjour 名称 `_agentspeed._tcp`），应用也会把速度发送到你添加的地址；仅限局域网地址，从不经过代理服务器。发送的只有输出速度、估算比例、工作中的 session 数、一分钟的速度曲线和这台电脑的名称，从不包含对话内容、模型、项目、路径或费用；数据在局域网内以明文传输。网络总开关关闭时，端口会关闭，也不会发送任何数据。

推理强度与加速：大多数 agent 会把这两项写进上面的记录。其他情况下，Agent Speed 会以只读方式多读几个字段，绝不读取对话内容。四个数据库：OpenClaw 的 `trajectory_runtime_events`（只取 `trace.metadata` 行，由查询条件筛选，其中也只保留 think level 与 fast mode；压缩的行只在内存中解开，用完即丢）、WorkBuddy 的 `workbuddy.db`（只读 `sessions.id` 与 `sessions.thought_level`）、PI-Desktop 的 `pi.sqlite`（只读会话的 `thinking_level` 与所属项目的文件夹位置）、Hermes Agent 的 `state.db`（只读该会话的 `model_config.reasoning_config`）。打开这些文件时不会创建 `-wal` 或 `-shm`，Hermes 的数据库也只会短暂打开。配置文件各读一项：Codex `config.toml`（`service_tier`）、Gemini CLI `~/.gemini/settings.json`（匹配该 agent 模型的 override 中的 `thinkingLevel` 或 `thinkingBudget`）、Antigravity `~/.gemini/config/config.json`（`vertexServiceTier`）、WorkBuddy `settings.json`（`reasoningEffort`）、Hermes Agent `config.yaml`（`agent.reasoning_effort`、`agent.service_tier`）。只存在于配置文件的值会加上“配置值”标记，因为 agent 不一定实际使用它；这类值不会计入历史或统计，也不会上报。哪里都没有记录的值就保持未知，绝不猜测。

性能分数：Agent Speed 依响应的时间与 token 数，以及工具调用的开始与结束时间、是否出错，计算每个 agent 的性能分数，从不依据提示词、命令或文件的内容；用量历史只保存各模型每天的汇总数字。只有在你开启实时上报、保留模型分享，而且服务支持时，才会把当前的分数和各模型的性能统计（输出与耗时总和、首段延迟分布、思考、缓存、工具调用的次数、耗时与失败数，以及活跃时间）发送给该服务，供排名与统计分析；从不发送单个请求或工具调用的数据，也不含提示词、命令、路径或时间点。

实时上报（可选，默认关闭；面板会询问一次）：为某个 API（例如公开排行榜服务，像是内置的 Codex Radar 速蹬天梯 `deng.codexradar.com`）开启后，Agent Speed 会把你的实时速度、最近几秒用掉的 token 数，以及你保留的项目——以美元计的 API 等值费用、agent 的网络流量、使用中的模型（服务支持时，含各模型的性能分数、性能统计和思考速度）、各工具的明细——连同你选择的用户名（默认是电脑名称，一键即可换成随机名称）发送给该服务。agent 工作时每隔几秒上报一次，空闲时停止。它从不发送对话内容、提示词、命令或命令输出、文件／文件夹／项目名称或用量历史，上报失败的数据也不会补发。每条上报都用只保存在你电脑上的密钥签名；服务能确认数据来自同一台设备，但无法确认数字是否准确。可以在设置中暂停、关闭，或要求服务忘记你的设备。

可选 API 扩展会在模型分享开启、且服务支持时，额外发送每模型的 Harness 请求明细、执行模式（Fast／Ultrafast 等服务档位与推理强度），以及上述性能相关的数字。头像上传与一次性设备配对仅由你明确操作，且接收端必须支持[扩展 API](spec/report-schema.json)；图片不会放入周期报文。配对不共享私钥，网络总开关也会停用个人资料请求。

Agent Speed 可能连接的所有主机与时机，都列在 [`spec/NETWORK.md`](spec/NETWORK.md)。

## 从源码构建

<details>
<summary>macOS（Xcode 26 及以上）</summary>

```sh
cd macos
swift test
./scripts/build-app.sh          # → dist/AgentSpeed-macOS.zip
```
</details>

<details>
<summary>Windows（.NET 10 SDK；也能在 macOS／Linux 交叉构建）</summary>

```sh
dotnet test windows/tests/AgentSpeed.Core.Tests
dotnet test windows/tests/AgentSpeed.Presentation.Tests
./windows/scripts/publish.sh    # → dist/AgentSpeed-Windows-{x64,arm64}.zip
```
</details>

<details>
<summary>Linux（CMake、g++ 12 以上；App 需要含 Qt WebSockets 的 Qt 6.8）</summary>

```sh
cmake -S linux -B build -G Ninja -DAGENTSPEED_BUILD_TESTS=ON -DAGENTSPEED_BUILD_APP=ON
cmake --build build && ctest --test-dir build
linux/packaging/package.sh build dist 1.10.0   # → AppImage 与 .deb
```
</details>

## 友情链接

[Codex Radar](https://codexradar.com/)

## 许可证

[MIT](LICENSE) © 2026 zoefix
