<div align="center">

<img src="assets/icon/icon-1024.png" width="128" alt="Agent Speed 圖示">

# Agent Speed

**看見你的 AI agent 全速奔跑。** 為 Codex、Claude Code、Claude Desktop、DSH（DeepSeek Harness）、OpenCode、Gemini CLI、omp、Antigravity、WorkBuddy、WorkBuddy AI、ZCode、Kimi Code CLI、Grok Build 與 MiniMax Code 打造的原生即時 token 速度儀表——閒置時安靜，衝到紅線時全面燃燒。

[English](README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md)

<img src="docs/images/hero.png" width="760" alt="Agent Speed 懸浮窗與選單列">

</div>

## 安裝

**macOS 14 以上**（Apple Silicon 與 Intel）**與 Linux**（x86_64 與 arm64）——貼到終端機：

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh
```

**Windows 10 / 11**（x64 與 ARM64）——貼到 PowerShell：

```powershell
irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1 | iex
```

就這樣。安裝程式會從 GitHub 下載最新版本、驗證 SHA-256 校驗碼、安裝並啟動。之後重新執行同一行指令即可更新。

在 Linux 上，腳本會把 AppImage 裝到 `~/.local/share/agent-speed`（之後可在 App 內更新），並加進應用程式選單。x86_64 需要 glibc 2.35 以上（Ubuntu 22.04、Debian 12 起），arm64 需要 2.39 以上（Ubuntu 24.04、Debian 13 起）。托盤圖示需要 StatusNotifierItem：KDE Plasma 已內建；GNOME 請開啟 AppIndicator 擴充（Ubuntu 已內建）。偏好套件安裝的話，[最新版本](https://github.com/zoefix/agent-speed/releases/latest)也有 `.deb`（`sudo apt install ./agent-speed_*_amd64.deb`），可用 `SHA256SUMS-Linux-<arch>.txt` 核對。

<details>
<summary>解除安裝</summary>

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh -s -- --uninstall
```

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1))) -Uninstall
```

加上 `--purge` / `-Purge` 會一併刪除設定。Windows 也可以從「設定 → 應用程式」移除。
</details>

## AI 娘

<p align="center"><img src="docs/images/characters.webp" width="900" alt="17 位 AI 娘的合照，每家模型一位"></p>

在懸浮窗按右鍵，選「**樣式 → 角色**」，桌面上就會站著一位 AI 娘，跟著 agent 的速度起舞：越快動作越大。共 17 位，每家模型一位：Claude、DeepSeek、Gemini、GLM、GPT、Grok、混元、JEV、Kimi、Llama、MiniMax、Mistral、Perplexity、Qwen、RWKV、Seed、文心。懸浮窗會換成目前最快的模型那一位，也可以固定一位。速度、性能、網路速度、費用和今日用量化成卡片浮在她身旁，不會被她擋住。第一次切換時，角色會從本專案的 Releases 下載，每一位都先核對大小與 SHA-256 才安裝。

<p align="center"><img src="docs/images/character-orbs.webp" width="900" alt="三個角色懸浮窗，身旁浮著速度、性能、網速、費用和今日卡片"></p>

<p align="center"><sub>繪師：ZipZipPipe（經授權使用）。DeepSeek 娘原創角色：上善无形（CC BY-NC-SA 4.0）。</sub></p>

## 功能

- **懸浮窗**——煙燻玻璃質感的儀表，36 格 LED 錶盤。速度一路攀升時，稱號也跟著升級——從「步行」「自行車」到「高鐵」「戰鬥機」，衝到紅線就是「火箭」；錶盤沿著熱度光譜點亮、彗星繞圈疾馳、火花四濺、餘燼升騰，每完成一次回應就釋放一道衝擊波；打破今日紀錄還會慶祝。
- **六種懸浮窗樣式，想開幾個就開幾個**——「LED 儀表」「指針轉速錶」「能量液球」「反應爐」「極簡圓環」，以及「角色」：下載的 AI 娘會跟著最快模型的速度舞動。每個懸浮窗都能自由組合來源（全部、單一工具，或 Claude Code＋Codex），下方的玻璃名牌在任何桌布上都清楚好讀。
- **選單列／工作列**——精簡的儀表與數字，寬度固定不跳動；可顯示 tok/s、金額，或 tok/s 加上即時花費與今日總額，也能加上網路速度。Windows 版直接嵌在工作列裡、時鐘旁邊，有三種大小可選。
- **面板**——圓形儀表裡有一台跟著速度稱號變化的發光線條載具：從步行、蹬著自行車出發，一路換到紅線時的火箭；另有即時曲線、各來源速度、所有正在工作的 agent（含子 agent）與其狀態、今日統計。點一下來源就能打開它的用量歷史。
- **性能分數**——為每個 agent 當下的組合跑分：1000 是參考水準，沒有上限，越高越快。綜合輸出吞吐、首段延遲、思考速度、工具節奏、工具耗時、工具成功率和快取命中，並和同一個模型在你電腦上前 14 天的表現相比，告訴你現在比平常快還是慢。懸浮窗、排行看板、選單列／工作列和面板都看得到（滑鼠移上去就有完整分析），用量歷史還有每個模型的每日趨勢。
- **費用**——以各模型官方 API 牌價估算 agent 的工作值多少錢：tok/s 旁的每秒即時花費、面板上的今日費用，以及用量歷史裡每天的費用。預設美元，也能選 38 種貨幣中的任一種（每天更新匯率）；月費訂閱的來源可以排除。價格表每天從本專案自動更新。
- **網路流量**——各 agent 或整台電腦的上傳／下載速度，以兩行小字顯示在懸浮窗上，選單列／工作列與面板也看得到，用量歷史記錄每天的流量。Windows 若要看各 agent 的流量，需要安裝一次選用的小型輔助服務（需系統管理員同意）。
- **系統使用率**——整台電腦的 CPU 與記憶體使用率：面板以兩欄顯示百分比和最近一分鐘的走勢，選單列／工作列也能在網路速度旁顯示（Linux 只在面板）。只在畫面顯示時才讀取。
- **稱號主題**——九套速度稱號：「交通工具」「動物」「蒲福風級」「宇宙」「修真境界」「武學境界」「魔法位階」「遊戲段位」「工程師職涯」，也能自訂最多 8 組。選交通工具以外的主題時，面板圓圈會顯示發光的稱號徽章。
- **用量歷史**——從最早的紀錄開始，每天的輸出、輸入與總 token、請求數、平均速度與峰值、費用與網路流量，可依來源，以今天、昨天或任意日期區間繪成圖表，並看各模型的速度、匯出 CSV。只保存每日彙總，即使工具刪除了舊紀錄，歷史也不會消失。
- **分享戰績**——一鍵將日報、週報、月報、年報或生涯紀錄做成 1080×1350 圖片（也能往前翻看過去區間），附上可按「換個稱號」重抽的 MVP 稱號與座右銘，以及費用最高模型廠商的 AI 娘原圖立繪。可勾掉「顯示費用」，以「複製圖片」、「儲存…」成 PNG 或「分享…」（macOS 與 Windows 系統分享選單）輸出；全程本機計算與繪製，不含專案名稱或對話內容。
- **遠端主機（選用）**——在本機同時看見透過 SSH 在遠端 Linux 伺服器上工作的 agent：沿用你自己的 SSH 設定與金鑰，自動在遠端放一個唯讀的小程式，只傳回 token 數、時間和模型，從不傳送對話內容；Windows 上的 WSL 發行版也可以加入；懸浮窗、看板、面板和用量歷史都能依主機分開看或合併看。
- **區域網路（選用）**——把即時速度顯示在自製的桌面螢幕、智慧家庭或腳本上：區網裝置帶上存取碼，就能用 HTTP、WebSocket 或 TCP 讀取；也可以讓 app 用 UDP（含廣播）或 HTTP POST 主動送到你加入的裝置。只有速度數字，只在區網內；詳見[開發者說明](spec/LAN.md)。
- **即時上報（選用）**——預設關閉；想參與的話，可以用你取的使用者名稱，把即時數字分享給你選的 API，例如 [Codex Radar](https://codexradar.com/) 的速蹬天梯。從不傳送對話內容、檔案或專案名稱，詳見[隱私](#隱私)。
- **執行模式**——依可靠紀錄顯示 Standard／Fast／Ultrafast，以及各 agent 的加速卡、模型變體或路由選擇，分清設定預設與未知；歷史可另行匯出模式 CSV，沿用既有測速公式。
- **頭像與多設備（選用 API 擴充）**——預覽、更換、移除頭像，以一次性配對碼經原設備核准後合併身分；每台設備保留自己的金鑰，解除不影響已入帳歷史。接收端須支援[新版 API 結構](spec/report-schema.json)。
- **全原生**——macOS 使用 SwiftUI + AppKit，Windows 使用 WPF 與 Fluent／Mica，Linux 使用 Qt 6。淺色、深色、自動主題；繁體中文、简体中文、English、日本語。
- **人性化**——特效強度從「關閉」到「熱血全開」，遵循「減少動態效果」與高對比設定，支援滑鼠穿透、邊緣磁吸、記住每個螢幕上的位置、登入時自動啟動。
- **貼邊收起**——開啟「貼邊時收起」後，停靠在螢幕邊緣的懸浮窗或看板會收成一個細長的小把手，上面仍看得到即時速度；指標移過去就展開。
- **永遠最新**——背景檢查 GitHub Releases，有新版一鍵更新，並以 SHA-256 驗證。

<p align="center"><img src="docs/images/orb-styles.png" width="760" alt="五種懸浮窗樣式：LED 儀表、指針轉速錶、能量液球、反應爐、極簡圓環"></p>

<p align="center"><img src="docs/images/orbs.png" width="760" alt="多個懸浮窗，各自追蹤不同來源並附玻璃名牌"></p>

<p align="center"><img src="docs/images/hero-vehicle.gif" width="480" alt="面板圓圈裡的載具，從自行車到火箭"></p>

<p align="center"><img src="docs/images/dashboards.png" width="560" alt="深色（tok/s）與淺色（每秒花費）面板，含今日費用與網路流量"></p>

<p align="center"><img src="docs/images/history.png" width="760" alt="用量歷史視窗，含每日輸出與費用"></p>

## 速度怎麼算

Agent Speed 只讀取 agent 本來就寫在你電腦上的紀錄：

| 來源 | 資料夾 |
| --- | --- |
| Codex（CLI、IDE、桌面版） | `~/.codex/sessions` 與 `archived_sessions`，含壓縮紀錄（或 `$CODEX_HOME`），以及你在 Orca 加入的每個 Codex 帳號 |
| Claude Code（CLI、IDE） | `~/.claude/projects`（或 `$CLAUDE_CONFIG_DIR/projects`） |
| Claude Desktop（Code 與 agent 工作階段） | `~/.claude/projects`，自動區分 |
| DSH（`dsh`，桌面版與命令列） | `~/.dsh/sessions`（或 `$DSH_HOME/sessions`） |
| OpenCode（命令列與桌面版） | `~/.local/share/opencode/opencode.db`（或 `$XDG_DATA_HOME/opencode`） |
| Gemini CLI | `~/.gemini/tmp`（或 `$GEMINI_CLI_HOME/.gemini/tmp`） |
| omp（oh-my-pi） | `~/.omp/agent/sessions`，以及 `~/.omp/profiles` 裡的每個設定檔（或 `$PI_CODING_AGENT_DIR/sessions`） |
| Antigravity（`agy` 命令列、桌面版、IDE 與擴充功能） | `~/.gemini/antigravity-cli`、`~/.gemini/antigravity`、`~/.gemini/antigravity-ide`（其中的 `conversations` 資料夾），T3 Code 的儲存目錄 `~/.t3/userdata/providers/antigravity/*/antigravity-acp`（或 `$T3CODE_HOME/userdata/providers/antigravity/*/antigravity-acp`），以及 Orca 的工作階段資料夾，每個對話一個子資料夾（`~/Library/Application Support/orca/agy-sessions`、`%APPDATA%\orca\agy-sessions`、`${XDG_CONFIG_HOME:-~/.config}/orca/agy-sessions`；Windows 另有 `~/.gemini/sessions`） |
| WorkBuddy（騰訊，中國版） | `~/.workbuddy/projects` |
| WorkBuddy AI（國際版） | `~/.workbuddy-ai/projects` |
| ZCode | `~/.zcode/cli/db/db.sqlite`（或 `$ZCODE_DATA_BASE_DIR/.zcode/cli/db`） |
| Kimi Code CLI（TypeScript v2） | `~/.kimi-code/sessions`（或 `$KIMI_CODE_HOME/sessions`） |
| Grok Build | `~/.grok/sessions`（或 `$GROK_HOME/sessions`） |
| Pi（Pi Coding Agent、PI-Desktop） | `~/.pi/agent/sessions`（或 `$PI_CODING_AGENT_DIR/sessions`），以及 Pi 自訂的工作階段資料夾；PI-Desktop 的 `~/.pi-desktop/sessions`（或 `$PI_DESKTOP_DATA_DIR/sessions`），資料搬到別處時也會跟著找到 |
| OpenClaw（在這台電腦上的 Gateway） | 代理資料庫 `~/.openclaw/agents/*/agent/openclaw-agent.sqlite`，每個設定檔資料夾 `~/.openclaw-<設定檔>` 也包含在內（或 `$OPENCLAW_STATE_DIR`） |
| Hermes Agent | `~/.hermes/logs` 與每個設定檔的 `logs`（Windows 為 `%LOCALAPPDATA%\hermes`；或 `$HERMES_HOME`） |
| Factory Droid（`droid`、Factory Desktop） | `~/.factory/sessions` |
| Devin CLI | `~/.local/share/devin/cli/sessions.db`（Windows 為 `%APPDATA%\devin\cli\sessions.db`；或 `$XDG_DATA_HOME`、`$CHISEL_SESSION_DB`） |
| Qoder IDE（國際版與中國版） | `Qoder` 與 `QoderCN` 應用程式資料夾裡的 `SharedClientCache/cache/db/local.db`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`） |
| Qoder CLI（`qodercli`、`qoderclicn`）與 Qoder 桌面 App | `~/.qoder/projects` 與 `~/.qoder-cn/projects`（或 `$QODER_CONFIG_DIR`、`$QODERCN_CONFIG_DIR`） |
| CodeBuddy Code（`codebuddy`、`cbc`） | `~/.codebuddy/projects`（或 `$CODEBUDDY_CONFIG_DIR/projects`） |
| OpenBitFun（桌面版與 `openbitfun`） | 應用程式資料夾裡的帳本 `openbitfun/data/token_usage/records`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`；或 `$OPENBITFUN_USER_ROOT`），以及 `~/.openbitfun`（或 `$OPENBITFUN_HOME`） |
| Command Code（`cmd`、`cmdc`；CLI 與 VS Code 擴充功能） | `~/.commandcode/projects`（有設定 `HOME` 時為 `$HOME/.commandcode/projects`，Windows 也一樣） |
| 千問 Go!（桌面版的本機任務，Windows 與 macOS） | 應用程式資料夾中的 `qwen-agent`（Windows `%LOCALAPPDATA%\Qianwen\User Data`，macOS `~/Library/Application Support/Qianwen`），也可以選擇單一帳號的 `projects` 資料夾 |
| MiniMax Code（`mcode` 命令列與桌面版的本機模式） | `~/.minimax/v2/sqlite/runtime-state.sqlite`（Windows 為 `%USERPROFILE%\.minimax`；或 `$MINIMAX_DATA_DIR`、`$MAVIS_DATA_DIR`），以及每個設定檔資料夾 `~/.minimax-<設定檔>` |
| Alma（桌面版與 `alma-server`） | `~/Library/Application Support/alma/chat_threads.db`（Windows 為 `%APPDATA%\alma`；Linux 為 `~/.config/alma`，單獨執行的 `alma-server` 為 `~/.local/share/alma`；或 `$ALMA_DATA_DIR`） |

**OpenAI Skydive（Windows）** 在「來源 → Codex」下顯示今日指令數與最近 5 秒的平均速度。點選 Skydive 可切換指令、活動時間和費用圖表。點選日期長條可按小時或分鐘檢視、排序並匯出 CSV。本機明細到期後保留每日彙總。依[本機紀錄](spec/METRICS.md#13-skydive-commands-windows)估算的費用計入 Codex 的今日費用、用量歷史與本機每週額度估算。工作列、懸浮球、看板和分享卡的費用也包含這部分用量。可在「設定 → 資料來源 → Codex · Skydive」調整速度與積分單價。靜默聆聽可能沒有紀錄，實際扣款以帳單為準。

千問 Go! 每次模型呼叫完成時寫入用量，生成時以近期速度估算。並行工具的最後一筆結果回來後才重新計時。積分、5 小時和 7 天額度來自千問桌面版最近一次的快取，與工作階段資料夾分開。開啟千問 Go! 的額度面板可更新快取，也能在 Agent Speed「設定 → 資料來源」單獨關閉讀取。雲端任務與一般聊天不計入。千問沒有 Linux 版，因此 Linux 版沒有千問 Go! 來源。

「思考速度」優先採用單獨記錄的推理 token 數。缺少計數時，依同一次呼叫中推理、回覆與工具呼叫的加權長度占比估算，顯示 `≈`。推理 token 已包含在總輸出中。分析卡會取近 30 分鐘內最新的 20 筆有效回應，至少 3 筆有推理紀錄才顯示數值。

Grok Build 提供每回合、每模型的原生批次紀錄：Token、API 耗時與實際呼叫數交給同一套速度引擎計算。子 agent 用量已合併在父工作階段中，因此只計算一次，仍會顯示子 agent 的活動狀態；上游未保存每次呼叫的獨立時間線，無法重建批次內的並行速度。

**速度＝輸出 token ÷ 模型實際花在這些 token 上的時間**——從送出請求到回應完成，含等待第一個字。多個 agent 平行時會加總。回應還在進行中時，先以該 agent 近期的實測速度估算，完成的瞬間立即以實測值校正。也可以切換成「總吞吐量」（輸入＋輸出）。

完整且可測試的規格見 [`spec/METRICS.md`](spec/METRICS.md)。三個平台的程式都以同一份測試資料，以及一份獨立的[參考實作](spec/tools/reference.py)交叉驗證。

Claude Desktop 一般聊天對話不會存在本機，因此無法統計；WorkBuddy 在雲端執行的對話，以及 MiniMax Code 桌面版的雲端任務與網頁版也不會計入。Alma 交給 Claude Code、Codex 等其他 agent 執行的聊天，會算在那個 agent 底下。

Qoder CLI 與 Qoder 桌面 App 使用 Qoder 自家的模型時，Qoder 不會把 token 用量存到本機（記錄裡的數字都是 0），只看得到工作階段和狀態。以 `QODER_EXPOSE_TOKEN_USAGE=1`（國內版 `QODERCN_EXPOSE_TOKEN_USAGE=1`）啟動 `qodercli` 就會有 token 和速度；桌面 App 要把這個環境變數設給 App 本身再重新開啟：Mac 在終端機執行 `launchctl setenv QODER_EXPOSE_TOKEN_USAGE 1`（登出或重新開機後要再執行一次），Windows 新增同名的使用者環境變數。

## 隱私

唯讀、只在本機運作，沒有遙測、不需帳號。Agent Speed 只會自動發出三種網路請求，而且都不會傳送任何關於你的資料：向 GitHub Releases 檢查更新、每天從本專案下載公開的模型價格表（GitHub，以 jsDelivr 為備援），以及只有在你選擇以美元以外的貨幣顯示費用時，每天下載公開匯率（open.er-api.com，以 fawazahmed0 currency API 和 Frankfurter 為備援）。每位使用者下載的都是同一份檔案，所以伺服器無從得知你的貨幣、模型或用量。設定裡的一個開關就能關閉所有網路連線，此時費用改用 App 內建的價格表與匯率。Agent Speed 從不儲存或顯示對話內容，只顯示 token 數量、模型名稱、專案資料夾名稱等資訊。用量歷史只保存每日總計（含每日的 API 等值費用）和各模型每天的性能統計，存在你電腦上的一個小型資料庫（`~/Library/Application Support/AgentSpeed`、`%LOCALAPPDATA%\AgentSpeed`），可在設定中清除。更新在安裝前會以該版本發布的 SHA-256 校驗碼驗證；校驗碼與版本一起發布，因此能攔下損壞或遭竄改的下載檔，但無法防範儲存庫本身遭入侵。價格表是依嚴格規則檢查的純資料，沒有數位簽章。

網路流量：Agent Speed 只在本機計算各程式收發的位元組數，從不讀取內容、網址或連線對象；只有在你開啟即時上報（見下文）時，才會把 agent 的位元組數傳送給你選擇的服務。在 Windows 上，要顯示各 agent 的流量需要安裝選用的輔助服務；它以權限受限的「本機服務」帳戶執行，只統計每個程式的位元組數，安裝和移除各需要一次系統管理員確認（[詳細說明](spec/WINDOWS-SERVICE.md)）。

遠端主機（選用）：你在設定中加入的每台 Linux 主機，Agent Speed 會以系統內建的 `ssh` 和你自己的 SSH 設定連線（從不儲存或詢問密碼），第一次連線時把與本版相符的唯讀小程式放到遠端的 `~/.cache/agent-speed`，以 SHA-256 核對後執行。它用與本機相同的規則讀取那台主機上的紀錄，只傳回 token 數、時間、模型、專案資料夾名稱與每日彙總，從不傳送對話內容；它不開任何網路連線，只會寫入自己的資料夾（用量歷史快取與時區檔）。網路總開關關閉時不會連線。在 Windows 上也能把 WSL 發行版加入成主機：Agent Speed 改用 `wsl.exe` 在發行版裡啟動同一個小程式，WSL 中的 agent 就能顯示即時速度。它從不啟動已停止的發行版；因為不經過網路，網路總開關關閉時仍會繼續（小程式的額度查詢仍遵守總開關）。

在 Mac 上，「設定 → 遠端主機 → 共享這台 Mac」預設關閉。開啟後，另一台正在執行 Agent Speed 的 Mac 可以用你已有的 SSH 讀取這台 Mac 的即時速度、用量歷史和額度。這台 Mac 不會連出去，也不會把程式拷到這台 Mac 上。關掉共享，或關掉網路總開關，其他 Mac 就讀不到了。Linux 主機維持原樣。

區域網路（選用）：只在你於「設定 → API → 區域網路」開啟後運作。區網內帶上存取碼的裝置可以從一個連接埠讀取即時速度（Bonjour 名稱 `_agentspeed._tcp`），app 也會把速度送到你加入的位址；只限區網位址，從不經過代理伺服器。送出的只有輸出速度、估算比例、工作中的 session 數、一分鐘的速度曲線和這台電腦的名稱，從不包含對話內容、模型、專案、路徑或費用；資料在區網內以明文傳送。網路總開關關閉時，連接埠會關閉，也不會傳送任何資料。

推理強度與加速：大多數 agent 會把這兩項寫進上面的紀錄。其他情況下，Agent Speed 會以唯讀方式多讀幾個欄位，絕不讀對話內容。四個資料庫：OpenClaw 的 `trajectory_runtime_events`（只取 `trace.metadata` 列，由查詢條件篩選，其中也只留 think level 與 fast mode；壓縮的列只在記憶體中解開，用完即丟）、WorkBuddy 的 `workbuddy.db`（只讀 `sessions.id` 與 `sessions.thought_level`）、PI-Desktop 的 `pi.sqlite`（只讀工作階段的 `thinking_level` 與所屬專案的資料夾位置）、Hermes Agent 的 `state.db`（只讀該工作階段的 `model_config.reasoning_config`）。開啟這些檔案時不會建立 `-wal` 或 `-shm`，Hermes 的資料庫也只會短暫開啟。設定檔各讀一項：Codex `config.toml`（`service_tier`）、Gemini CLI `~/.gemini/settings.json`（符合該 agent 模型的 override 中的 `thinkingLevel` 或 `thinkingBudget`）、Antigravity `~/.gemini/config/config.json`（`vertexServiceTier`）、WorkBuddy `settings.json`（`reasoningEffort`）、Hermes Agent `config.yaml`（`agent.reasoning_effort`、`agent.service_tier`）。只存在於設定檔的值會加上「設定值」標記，因為 agent 不一定實際使用它；這類值不會計入歷史或統計，也不會上報。哪裡都沒有記錄的值就維持未知，絕不猜測。

性能分數：Agent Speed 依回應的時間與 token 數，以及工具呼叫的開始與結束時間、是否出錯，計算每個 agent 的性能分數，從不依據提示詞、指令或檔案的內容；用量歷史只保存各模型每天的彙總數字。只有在你開啟即時上報、保留模型分享，而且服務支援時，才會把目前的分數和各模型的性能統計（輸出與耗時總和、首段延遲分布、思考、快取、工具呼叫的次數、耗時與失敗數，以及活躍時間）傳送給該服務，供排名與統計分析；從不傳送單一請求或工具呼叫的資料，也不含提示詞、指令、路徑或時間點。

即時上報（選用，預設關閉；面板會詢問一次）：為某個 API（例如公開排行榜服務，像是內建的 Codex Radar 速蹬天梯 `deng.codexradar.com`）開啟後，Agent Speed 會把你的即時速度、最近幾秒用掉的 token 數，以及你保留的項目——以美元計的 API 等值費用、agent 的網路流量、使用中的模型（服務支援時，含各模型的性能分數、性能統計和思考速度）、各工具的明細——連同你選擇的使用者名稱（預設是電腦名稱，一鍵就能換成隨機名稱）傳送給該服務。agent 工作時每隔幾秒上報一次，閒下來就停止。它從不傳送對話內容、提示詞、指令或指令輸出、檔案／資料夾／專案名稱或用量歷史，上報失敗的資料也不會補傳。每筆上報都以只存在你電腦上的金鑰簽章；服務能確認資料來自同一台裝置，但無法確認數字是否正確。可以在設定中暫停、關閉，或要求服務忘記你的裝置。

選用 API 擴充會在模型分享開啟、且服務支援時，額外傳送每模型的 Harness 請求明細、執行模式（Fast／Ultrafast 等服務檔位與推理強度），以及上述性能相關的數字。頭像上傳與一次性設備配對僅由你明確操作，且接收端必須支援[擴充 API](spec/report-schema.json)；圖片不會放進週期報文。配對不共用私鑰，網路總開關也會停用個人資料請求。

Agent Speed 可能連線的所有主機與時機，都列在 [`spec/NETWORK.md`](spec/NETWORK.md)。

## 從原始碼建置

<details>
<summary>macOS（Xcode 26 以上）</summary>

```sh
cd macos
swift test
./scripts/build-app.sh          # → dist/AgentSpeed-macOS.zip
```
</details>

<details>
<summary>Windows（.NET 10 SDK；也能在 macOS／Linux 交叉建置）</summary>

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
linux/packaging/package.sh build dist 1.10.0   # → AppImage 與 .deb
```
</details>

## 友情連結

[Codex Radar](https://codexradar.com/)

## 授權

[MIT](LICENSE) © 2026 zoefix
