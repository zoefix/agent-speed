<div align="center">

<img src="assets/icon/icon-1024.png" width="128" alt="Agent Speed アイコン">

# Agent Speed

**AI agent が全力で走る瞬間を、目で感じる。** Codex・Claude Code・Claude Desktop・DSH（DeepSeek Harness）・OpenCode・Gemini CLI・omp・Antigravity・WorkBuddy・WorkBuddy AI・ZCode・Kimi Code CLI・Grok Build・MiniMax Code のトークン速度をリアルタイムに映し出すネイティブ計器。待機中は静かに、レッドラインでは燃え上がる。

[English](README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md)

<img src="docs/images/hero.png" width="760" alt="Agent Speed のフローティングオーブとメニューバー">

</div>

## インストール

**macOS 14 以降**（Apple Silicon・Intel）**と Linux**（x86_64・arm64）——ターミナルに貼り付け：

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh
```

**Windows 10 / 11**（x64・ARM64）——PowerShell に貼り付け：

```powershell
irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1 | iex
```

これだけです。インストーラーが GitHub から最新版をダウンロードし、SHA-256 チェックサムを検証してインストール・起動します。同じコマンドを再実行すると更新できます。

Linux ではスクリプトが AppImage を `~/.local/share/agent-speed` にインストールし（以後はアプリ内から更新できます）、アプリケーションメニューに追加します。x86_64 は glibc 2.35 以降（Ubuntu 22.04、Debian 12 以降）、arm64 は 2.39 以降（Ubuntu 24.04、Debian 13 以降）が必要です。トレイアイコンには StatusNotifierItem が必要です。KDE Plasma は標準対応、GNOME では AppIndicator 拡張を有効にしてください（Ubuntu は標準搭載）。パッケージで入れたい場合は、[最新リリース](https://github.com/zoefix/agent-speed/releases/latest)の `.deb`（`sudo apt install ./agent-speed_*_amd64.deb`）を使い、`SHA256SUMS-Linux-<arch>.txt` で確認してください。

<details>
<summary>アンインストール</summary>

```sh
curl -fsSL https://raw.githubusercontent.com/zoefix/agent-speed/main/install.sh | sh -s -- --uninstall
```

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/zoefix/agent-speed/main/install.ps1))) -Uninstall
```

`--purge` / `-Purge` を付けると設定も削除します。Windows では「設定 → アプリ」からも削除できます。
</details>

## AI キャラクター

<p align="center"><img src="docs/images/characters.webp" width="900" alt="モデルの開発元ごとに 1 人、17 人の AI キャラクターの集合写真"></p>

オーブを右クリックして「**スタイル → キャラクター**」を選ぶと、デスクトップに AI キャラクターが立ち、agent の速度に合わせて踊ります。速いほど動きが大きくなります。全 17 人、モデルの開発元ごとに 1 人：Claude、DeepSeek、Gemini、GLM、GPT、Grok、混元、JEV、Kimi、Llama、MiniMax、Mistral、Perplexity、Qwen、RWKV、Seed、文心。オーブにはいちばん速いモデルのキャラクターが表示され、1 人に固定することもできます。速度、性能、ネットワーク速度、費用、今日の使用量はカードになって彼女のそばに浮かび、彼女に隠れることはありません。初めて切り替えたときに、このリポジトリの Releases からダウンロードされ、それぞれサイズと SHA-256 を確認してからインストールされます。

<p align="center"><img src="docs/images/character-orbs.webp" width="900" alt="速度、性能、ネットワーク、費用、今日のカードを浮かべた 3 つのキャラクターオーブ"></p>

<p align="center"><sub>イラスト：ZipZipPipe（許可を得て使用）。DeepSeek ちゃんの原作キャラクター：上善无形（CC BY-NC-SA 4.0）。</sub></p>

## 特長

- **フローティングオーブ**——スモークガラスの計器と 36 セグメントの LED ゲージ。速度が上がるにつれて称号もランクアップ——「徒歩」「自転車」から「新幹線」「戦闘機」へ、レッドラインに達すれば「ロケット」。ゲージは熱のスペクトルに沿って点灯し、彗星がリングを駆け、火花が散り、残り火が舞い上がり、応答が完了するたびに衝撃波が広がります。今日のピークを更新するとお祝いします。
- **6 つのオーブスタイル、オーブはいくつでも**——「LED ゲージ」「針式タコメーター」「リキッドエナジー」「リアクター」「ミニマルリング」、そして「キャラクター」：ダウンロードした AI キャラクターが、いちばん速いモデルの速度に合わせて踊ります。オーブごとにソースを自由に組み合わせられ（すべて、ひとつのツール、Claude Code＋Codex など）、どんな壁紙の上でも読みやすいガラスのネームプレートが付きます。
- **メニューバー／タスクバー**——幅が揺れないコンパクトなゲージと数値。tok/s、金額、または tok/s に現在の金額と今日の合計を添えた表示から選べ、ネットワーク速度も追加できます。Windows ではタスクバーの時計の隣に組み込まれ、大きさは 3 種類から選べます。
- **ダッシュボード**——円形メーターの中で、スピード称号に合わせた光る線画の乗り物が走ります。徒歩から自転車で走り出し、レッドラインではロケットへ。さらにライブグラフ、ソース別の速度、作業中のすべての agent（サブ agent を含む）とその状態、今日の集計。ソースをクリックすると使用履歴が開きます。
- **性能スコア**——各 agent のいまの組み合わせを測るベンチマーク的なスコア。1000 が基準で上限はなく、高いほど速いことを表します。出力スループット、最初の出力までの時間、思考速度、ツールのペース、ツールの所要時間、ツール成功率、キャッシュヒットをまとめ、このコンピューターでの同じモデルの過去 14 日間と比べて、いまが普段より速いか遅いかも示します。オーブ、ランキングボード、メニューバー／タスクバー、ダッシュボードに表示され（ポインターを重ねると内訳）、使用履歴ではモデルごとの日々の推移を確認できます。
- **費用**——agent の作業を各モデルの公式 API 定価で見積もった金額：tok/s の横に 1 秒あたりの金額をリアルタイムに、ダッシュボードに今日の費用、使用履歴に日ごとの費用を表示します。初期設定は米ドルで、全 38 通貨から選べます（為替レートは毎日更新）。定額プランで使うソースは除外できます。価格表はこのリポジトリから毎日自動で更新されます。
- **通信量**——agent ごと、またはコンピューター全体のアップロード／ダウンロード速度を、オーブに小さな 2 行で表示。メニューバー／タスクバーとダッシュボードにも表示でき、使用履歴に日ごとの通信量を記録します。Windows で agent ごとの通信量を見るには、任意の小さなヘルパーサービスを一度だけインストールします（管理者の承認が必要）。
- **システム使用率**——コンピューター全体の CPU とメモリの使用率。ダッシュボードに 2 列で割合と直近 1 分間の推移を表示し、メニューバー／タスクバーでも通信速度の横に表示できます（Linux はダッシュボードのみ）。表示している間だけ読み取ります。
- **称号テーマ**——9 種類のスピード称号：「乗り物」「動物」「風力階級」「宇宙」「仙道修行」「武芸の道」「魔法の位階」「ゲームランク」「エンジニアの道」。自分だけの称号も最大 8 個まで作れます。乗り物以外のテーマでは、ダッシュボードのメーターに光る称号バッジが表示されます。
- **使用履歴**——最も古い記録から毎日の出力・入力・合計トークン、リクエスト数、平均速度とピーク、費用と通信量を、ソース別に今日・昨日・任意の期間でグラフ表示。モデルごとの速度も確認でき、CSV に書き出せます。保存するのは日ごとの集計だけなので、ツールが古い記録を削除しても履歴は残ります。
- **実績をシェア**——日報・週報・月報・年報・通算記録（過去の期間を含む）をワンクリックで 1080×1350 の画像にし、「称号を引き直す」に対応した MVP の称号・座右の銘と、費用が最も高いモデルの開発元の AI キャラクターの立ち絵を元画像から合成して添えます。「費用を表示」をオフにできるほか、「画像をコピー」、「保存…」での PNG 保存、「共有…」（macOS／Windows のシステム共有）に対応し、集計と描画はすべてローカルで完結するため、プロジェクト名や会話の内容は含まれません。
- **リモートホスト（任意）**——SSH でつないだ Linux サーバー上で働く agent も、手元の agent と並べて表示。自分の SSH 設定と鍵をそのまま使い、読み取り専用の小さなプログラムをホストへ自動で配置します。送り返すのは token 数・時刻・モデルだけで、会話の内容は一切送りません。Windows では WSL ディストリビューションも追加できます。フローティングメーター、ボード、パネル、使用履歴でホストごとにも合計でも見られます。
- **ローカルネットワーク（任意）**——ライブ速度を自作のデスクディスプレイやスマートホーム、スクリプトに表示。ネットワーク内のデバイスはアクセスキーを付けて HTTP・WebSocket・TCP で読み取れ、追加したデバイスへはアプリが UDP（ブロードキャスト可）または HTTP POST で送信します。速度の数値だけを、ローカルネットワーク内だけで。詳しくは[開発者向けガイド](spec/LAN.md)へ。
- **ライブ送信（任意）**——初期設定はオフ。参加したいときは、選んだユーザー名で、[Codex Radar](https://codexradar.com/) のスピードランキングなど好きな API にライブの数値を共有できます。会話の内容、ファイル、プロジェクト名は一切送りません。詳しくは[プライバシー](#プライバシー)へ。
- **実行モード**——信頼できる記録から Standard／Fast／Ultrafast や各 agent のアクセラレーター、モデルバリアント、ルーティングを表示。既定値と不明を区別し、履歴は専用 CSV に出力できます。速度の計算式は変わりません。
- **アバターと複数デバイス（任意の API 拡張）**——アバターのプレビュー・変更・削除と、既存デバイスの承認が必要なワンタイムコードによる連携。各デバイスの鍵は独立し、連携解除後も計上済みの履歴は残ります。受信サービスには[拡張 API のスキーマ](spec/report-schema.json)の対応が必要です。
- **完全ネイティブ**——macOS は SwiftUI + AppKit、Windows は WPF と Fluent／Mica、Linux は Qt 6。ライト・ダーク・自動テーマ。English、繁體中文、简体中文、日本語。
- **人にやさしい**——エフェクトの強さは「オフ」から「全開」まで。「視差効果を減らす」やハイコントラストに対応し、クリック透過、画面端へのスナップ、ディスプレイごとの位置記憶、ログイン時の自動起動を備えています。
- **画面の端で折りたたみ**——「画面の端で折りたたむ」をオンにすると、画面の端に寄せたオーブやボードが細長いつまみになり、リアルタイムの速度はそのまま見えます。ポインタを合わせると元に戻ります。
- **常に最新**——バックグラウンドで GitHub Releases を確認し、ワンクリックでアップデート。SHA-256 で検証します。

<p align="center"><img src="docs/images/orb-styles.png" width="760" alt="5 つのオーブスタイル：LED ゲージ、針式タコメーター、リキッドエナジー、リアクター、ミニマルリング"></p>

<p align="center"><img src="docs/images/orbs.png" width="760" alt="それぞれ別のソースを表示し、ガラスのネームプレートが付いた複数のオーブ"></p>

<p align="center"><img src="docs/images/hero-vehicle.gif" width="480" alt="ダッシュボードのメーター内の乗り物（自転車からロケットまで）"></p>

<p align="center"><img src="docs/images/dashboards.png" width="560" alt="ダーク（tok/s）とライト（1 秒あたりの金額）のダッシュボード。今日の費用と通信量を表示"></p>

<p align="center"><img src="docs/images/history.png" width="760" alt="日ごとの出力と費用を表示した使用履歴ウィンドウ"></p>

## 速度の測り方

Agent Speed は、agent がすでにローカルに書き出している記録だけを読み取ります。

| ソース | フォルダ |
| --- | --- |
| Codex（CLI・IDE・デスクトップ） | `~/.codex/sessions` と `archived_sessions`、圧縮された記録を含む（または `$CODEX_HOME`）、さらに Orca に追加したすべての Codex アカウント |
| Claude Code（CLI・IDE） | `~/.claude/projects`（または `$CLAUDE_CONFIG_DIR/projects`） |
| Claude Desktop（Code と agent セッション） | `~/.claude/projects`（自動で区別） |
| DSH（`dsh`、デスクトップと CLI） | `~/.dsh/sessions`（または `$DSH_HOME/sessions`） |
| OpenCode（CLI とデスクトップ） | `~/.local/share/opencode/opencode.db`（または `$XDG_DATA_HOME/opencode`） |
| Gemini CLI | `~/.gemini/tmp`（または `$GEMINI_CLI_HOME/.gemini/tmp`） |
| omp（oh-my-pi） | `~/.omp/agent/sessions` と `~/.omp/profiles` 内の各プロファイル（または `$PI_CODING_AGENT_DIR/sessions`） |
| Antigravity（`agy` CLI・デスクトップアプリ・IDE・拡張機能） | `~/.gemini/antigravity-cli`、`~/.gemini/antigravity`、`~/.gemini/antigravity-ide`（それぞれの `conversations` フォルダ）。T3 Code のストア `~/.t3/userdata/providers/antigravity/*/antigravity-acp`（または `$T3CODE_HOME/userdata/providers/antigravity/*/antigravity-acp`）と Orca のセッションフォルダー（チャットごとにサブフォルダー。`~/Library/Application Support/orca/agy-sessions`、`%APPDATA%\orca\agy-sessions`、`${XDG_CONFIG_HOME:-~/.config}/orca/agy-sessions`、Windows では `~/.gemini/sessions` も）も検出 |
| WorkBuddy（Tencent、中国版） | `~/.workbuddy/projects` |
| WorkBuddy AI（国際版） | `~/.workbuddy-ai/projects` |
| ZCode | `~/.zcode/cli/db/db.sqlite`（または `$ZCODE_DATA_BASE_DIR/.zcode/cli/db`） |
| Kimi Code CLI（TypeScript v2） | `~/.kimi-code/sessions`（または `$KIMI_CODE_HOME/sessions`） |
| Grok Build | `~/.grok/sessions`（または `$GROK_HOME/sessions`） |
| Pi（Pi Coding Agent・PI-Desktop） | `~/.pi/agent/sessions`（または `$PI_CODING_AGENT_DIR/sessions`）と、設定されていれば Pi 独自のセッションフォルダー、さらに PI-Desktop の `~/.pi-desktop/sessions`（または `$PI_DESKTOP_DATA_DIR/sessions`、データを別の場所に移していればその場所） |
| OpenClaw（このコンピューター上の Gateway） | エージェントのデータベース `~/.openclaw/agents/*/agent/openclaw-agent.sqlite`。各プロファイルフォルダー `~/.openclaw-<プロファイル>` も含む（または `$OPENCLAW_STATE_DIR`） |
| Hermes Agent | `~/.hermes/logs` と各プロファイルの `logs`（Windows は `%LOCALAPPDATA%\hermes`。または `$HERMES_HOME`） |
| Factory Droid（`droid`・Factory Desktop） | `~/.factory/sessions` |
| Devin CLI | `~/.local/share/devin/cli/sessions.db`（Windows は `%APPDATA%\devin\cli\sessions.db`。または `$XDG_DATA_HOME`・`$CHISEL_SESSION_DB`） |
| Qoder IDE（国際版・中国版） | `Qoder` と `QoderCN` のアプリデータフォルダー内の `SharedClientCache/cache/db/local.db`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`） |
| Qoder CLI（`qodercli`・`qoderclicn`）と Qoder デスクトップアプリ | `~/.qoder/projects` と `~/.qoder-cn/projects`（または `$QODER_CONFIG_DIR`・`$QODERCN_CONFIG_DIR`） |
| CodeBuddy Code（`codebuddy`・`cbc`） | `~/.codebuddy/projects`（または `$CODEBUDDY_CONFIG_DIR/projects`） |
| OpenBitFun（デスクトップアプリと `openbitfun`） | アプリデータフォルダー内の台帳 `openbitfun/data/token_usage/records`（macOS `~/Library/Application Support`、Windows `%APPDATA%`、Linux `~/.config`。または `$OPENBITFUN_USER_ROOT`）と `~/.openbitfun`（または `$OPENBITFUN_HOME`） |
| Command Code（`cmd`・`cmdc`、CLI と VS Code 拡張機能） | `~/.commandcode/projects`（`HOME` が設定されているときは `$HOME/.commandcode/projects`。Windows でも同じ） |
| 千問 Go!（デスクトップ版のローカルタスク、Windows と macOS） | アプリのデータフォルダ内の `qwen-agent`（Windows `%LOCALAPPDATA%\Qianwen\User Data`、macOS `~/Library/Application Support/Qianwen`）または単一アカウントの `projects` フォルダ |
| MiniMax Code（`mcode` CLI とデスクトップ版のローカルモード） | `~/.minimax/v2/sqlite/runtime-state.sqlite`（Windows は `%USERPROFILE%\.minimax`。または `$MINIMAX_DATA_DIR`・`$MAVIS_DATA_DIR`）と各プロファイルフォルダー `~/.minimax-<プロファイル>` |
| Alma（デスクトップアプリと `alma-server`） | `~/Library/Application Support/alma/chat_threads.db`（Windows は `%APPDATA%\alma`、Linux は `~/.config/alma`、`alma-server` 単体では `~/.local/share/alma`。または `$ALMA_DATA_DIR`） |

**OpenAI Skydive（Windows）** はソースの Codex の下に表示されます。Skydive を選ぶと、コマンド数、稼働時間、推定費用のグラフを切り替えられます。日付を選んで時間別または分ごとの明細を並べ替え、CSV に出力できます。ローカルの記録が期限切れになっても日別の合計は残ります。[ローカル履歴](spec/METRICS.md#13-skydive-commands-windows)からの推定費用は Codex の今日の費用、利用履歴、ローカルの週間利用枠の推定に反映されます。タスクバー、オーブ、ボード、共有カードの費用にも含まれます。「設定 → データソース → Codex · Skydive」で速度とクレジット単価を変更できます。無操作での聴取時間が記録されず、請求額と異なる場合があります。

千問 Go! はモデルの呼び出しが完了するたびに使用量を記録します。生成中は直近の速度から推定し、並列ツールの最後の結果が返ると計測を再開します。ポイント残高、5 時間枠、7 日間枠はセッションとは別のローカルキャッシュから読み取ります。千問 Go! の利用枠パネルを開くと更新されます。「設定 → データソース」で読み取りを個別に無効にできます。クラウドタスクや通常のチャットは対象外です。千問には Linux 版がないため、Linux 版に千問 Go! のソースはありません。

思考速度には記録された推論トークン数を優先して使用します。記録がない場合は、同じ応答内の推論・回答・ツール呼び出しの長さを重み付けして割合を推定し、`≈` を付けて表示します。推論トークンは出力の合計に含まれます。スコアカードには直近 30 分間に計測した最新 20 件のうち、推論を含む応答が 3 件以上ある場合に表示されます。

Grok Build のターン別・モデル別バッチに保存されたトークン数、API 所要時間、実際の呼び出し回数を、既存の速度エンジンで計算します。サブエージェントの使用量は親に集約されるため一度だけ計上し、子の動作状態も表示します。個々の呼び出しのタイムラインは保存されないため、バッチ内の並列実行速度は復元できません。

**速度＝出力トークン ÷ モデルが実際にそれらに費やした時間**——リクエスト送信から応答完了まで、最初のトークンを待つ時間を含みます。複数の agent は合算されます。ストリーミング中の応答はその agent の最近の実測速度で推定し、完了した瞬間に実測値で補正します。「総スループット」（入力＋出力）にも切り替えられます。

テスト可能な完全な仕様は [`spec/METRICS.md`](spec/METRICS.md) にあります。3 つのプラットフォームのアプリはすべて同じテストデータと独立した[リファレンス実装](spec/tools/reference.py)で相互検証されています。

Claude Desktop の通常のチャット会話はローカルに保存されないため、計測できません。WorkBuddy でクラウド実行された会話や、MiniMax Code デスクトップ版のクラウドタスク・Web 版も集計されません。Alma が Claude Code や Codex など別の agent に任せたチャットは、その agent 側の集計に入ります。

Qoder CLI と Qoder デスクトップアプリは、Qoder 独自のモデルではトークン使用量をローカルに保存しません（記録の数値はすべて 0）。そのためセッションと状態だけが表示されます。`QODER_EXPOSE_TOKEN_USAGE=1`（中国版は `QODERCN_EXPOSE_TOKEN_USAGE=1`）を付けて `qodercli` を起動すると、トークンと速度が表示されます。デスクトップアプリでは、この環境変数をアプリ自体に設定してから開き直してください。Mac はターミナルで `launchctl setenv QODER_EXPOSE_TOKEN_USAGE 1` を実行（ログアウトや再起動のたびに再実行）、Windows は同じ名前のユーザー環境変数を追加します。

## プライバシー

読み取り専用・ローカルのみで動作し、テレメトリもアカウントもありません。Agent Speed が自動で行うネットワーク通信は次の 3 種類だけで、どれもあなたに関する情報を送りません：GitHub Releases でのアップデート確認、このリポジトリで公開しているモデル価格表の 1 日 1 回のダウンロード（GitHub、予備に jsDelivr）、そして米ドル以外の通貨で費用を表示するときだけ行う公開為替レートの 1 日 1 回のダウンロード（open.er-api.com、予備に fawazahmed0 currency API と Frankfurter）。全員が同じファイルを取得するため、サーバーがあなたの通貨・モデル・使用量を知ることはありません。設定のスイッチ 1 つですべての通信をオフにでき、その場合はアプリ内蔵の価格表とレートで費用を計算します。Agent Speed は会話の内容を保存・表示せず、表示するのはトークン数・モデル名・プロジェクトフォルダー名などだけです。使用履歴は日別の集計（各日の API 換算費用を含む）とモデルごとの日別の性能統計だけを、お使いのコンピューター上の小さなデータベース（`~/Library/Application Support/AgentSpeed`、`%LOCALAPPDATA%\AgentSpeed`）に保存し、設定から消去できます。アップデートはインストール前にリリースの SHA-256 チェックサムで検証します。チェックサムはリリースと一緒に公開されるため、破損や改ざんされたダウンロードは検出できますが、リポジトリ自体の侵害は防げません。価格表は厳格なルールで検証される単なるデータで、署名はされていません。

通信量：Agent Speed はこのコンピューター上で、プログラムが送受信したバイト数だけを数えます。内容・アドレス・接続先は一切読みません。このうち agent のバイト数を送信するのは、オンにしたライブ送信（下記）だけで、送信先は選んだサービスです。Windows で agent ごとの通信量を表示するには、任意のヘルパーサービスが必要です。権限の少ない「ローカル サービス」アカウントで動作し、プロセスごとのバイト数だけを数えます。インストールと削除のときに、それぞれ一度だけ管理者の承認が必要です（[詳細](spec/WINDOWS-SERVICE.md)）。

リモートホスト（任意）：設定で追加した各 Linux ホストに、Agent Speed はシステム標準の `ssh` とあなた自身の SSH 設定で接続します（パスワードを保存したり尋ねたりすることはありません）。初回接続時に、このバージョンと一致する読み取り専用の小さなプログラムをホストの `~/.cache/agent-speed` に置き、SHA-256 を確認してから実行します。それはこのコンピューターと同じルールでホスト上の記録を読み、token 数・時刻・モデル・プロジェクトフォルダ名・日ごとの集計だけを返し、会話の内容は一切送りません。ネットワーク接続は一切開かず、書き込むのは自分のフォルダ（使用履歴のキャッシュとタイムゾーンファイル）だけです。ネットワークのマスタースイッチがオフのときは接続しません。Windows では WSL ディストリビューションもホストとして追加できます。Agent Speed は `ssh` の代わりに `wsl.exe` で同じプログラムをその中で起動するので、WSL で動く agent のリアルタイム速度が表示されます。停止中のディストリビューションを起動することはなく、ネットワークを通らないためマスタースイッチがオフでも動き続けます（プログラムによる利用枠の問い合わせはスイッチに従います）。

Mac では「設定 → リモートホスト → この Mac を共有」が既定でオフです。オンにすると、Agent Speed が動いている別の Mac は、いつもの SSH でこの Mac のリアルタイム速度、使用履歴、利用枠を読み取れます。この Mac から接続することはなく、プログラムがコピーされることもありません。共有をオフにするか、ネットワークのマスタースイッチをオフにすると、他の Mac は読み取れなくなります。Linux ホストはそのままです。

ローカルネットワーク（任意）：「設定 → API → ローカルネットワーク」でオンにしたときだけ動作します。アクセスキーを持つネットワーク内のデバイスは 1 つのポートからライブ速度を読み取れ（Bonjour 名 `_agentspeed._tcp`）、アプリは追加されたアドレスへ速度を送信します。送信先はローカルネットワークのアドレスに限られ、プロキシは使いません。送るのは出力速度、推定の割合、作業中のセッション数、1 分間の速度の推移、このコンピュータの名前だけで、会話の内容・モデル・プロジェクト・パス・費用は含みません。データはネットワーク内を平文で流れます。ネットワークのマスタースイッチがオフのときはポートを閉じ、何も送信しません。

推論の強さと高速化：ほとんどの agent は、この 2 つを上記の記録に書き込みます。それ以外の場合、Agent Speed は読み取り専用でいくつかの項目を追加で読みますが、会話の内容は決して読みません。データベースは 4 つです：OpenClaw の `trajectory_runtime_events`（クエリで絞り込んだ `trace.metadata` 行のみ。そこから残すのも think level と fast mode だけで、圧縮された行はメモリ上で展開して破棄します）、WorkBuddy の `workbuddy.db`（`sessions.id` と `sessions.thought_level` のみ）、PI-Desktop の `pi.sqlite`（セッションの `thinking_level` とプロジェクトのフォルダーのみ）、Hermes Agent の `state.db`（そのセッションの `model_config.reasoning_config` のみ）。これらを開くときに `-wal` や `-shm` は作成せず、Hermes のデータベースは短時間だけ開きます。設定ファイルはそれぞれ 1 項目だけ読みます：Codex `config.toml`（`service_tier`）、Gemini CLI `~/.gemini/settings.json`（その agent のモデルに一致する override の `thinkingLevel` または `thinkingBudget`）、Antigravity `~/.gemini/config/config.json`（`vertexServiceTier`）、WorkBuddy `settings.json`（`reasoningEffort`）、Hermes Agent `config.yaml`（`agent.reasoning_effort`、`agent.service_tier`）。設定ファイルにしかない値は、agent が実際に使っているとは限らないため「設定値」の印を付けて表示し、履歴や統計には含めず、送信もしません。どこにも記録されていない値は不明のままで、推測はしません。

性能スコア：Agent Speed は、応答の時間と token 数、ツール呼び出しの開始・終了の時刻とエラーの有無から各 agent の性能スコアを計算します。プロンプト、コマンド、ファイルの内容は使いません。使用履歴にはモデルごとの日別の合計だけを保存します。送信するのは、ライブ送信をオンにしてモデルの共有もオンのままにし、サービスが対応している場合だけで、内容は現在のスコアとモデルごとの性能統計（出力量と所要時間の合計、最初の出力までの時間の分布、思考、キャッシュ、ツール呼び出しの回数・所要時間・失敗数、アクティブ時間）です。これらはランキングと統計分析に使われます。個々のリクエストやツール呼び出しのデータ、プロンプト、コマンド、パス、時刻は送信しません。

ライブ送信（任意・初期設定はオフ。ダッシュボードで一度だけ案内します）：API（公開ランキングサービスなど。組み込みの選択肢は Codex Radar のスピードランキング `deng.codexradar.com`）に対してオンにすると、Agent Speed は現在の速度、直近数秒に使った token 数、そしてオンのままにした項目——米ドル建ての API 換算費用、agent の通信量、使用中のモデル（サービスが対応していれば、モデルごとの性能スコア、性能統計、思考の速度を含む）、ツールごとの内訳——を、選んだユーザー名（初期値はコンピューター名。ワンクリックでランダムな名前にできます）と一緒にそのサービスへ送信します。agent が作業している間は数秒ごとに送信し、休んでいる間は止まります。会話の内容、プロンプト、コマンドやその出力、ファイル・フォルダー・プロジェクトの名前、使用履歴は一切送信せず、送信に失敗したデータを後から送り直すこともありません。各送信はこのコンピューターから出ない鍵で署名されます。サービスは同じデバイスからの送信であることは確認できますが、数値が正しいかどうかは確認できません。設定から一時停止・オフにしたり、サービスにデバイスの削除を依頼したりできます。

モデル共有を有効にし、サービスが対応している場合、任意の API 拡張でモデル別の Harness リクエスト数、実行モード（Fast／Ultrafast などのサービス階層と推論の強度）、上記の性能に関する数値も送信します。アバターのアップロードとワンタイムコードによるデバイス連携は明示的な操作のみで、受信側の[拡張 API のスキーマ](spec/report-schema.json)対応が必要です。定期レポートに画像は含めず、秘密鍵はデバイスごとに独立しています。ネットワーク全体のスイッチを切ると、プロフィール関連の通信も停止します。

Agent Speed が接続する可能性のあるホストとそのタイミングは、すべて [`spec/NETWORK.md`](spec/NETWORK.md) に記載しています。

## ソースからビルド

<details>
<summary>macOS（Xcode 26 以降）</summary>

```sh
cd macos
swift test
./scripts/build-app.sh          # → dist/AgentSpeed-macOS.zip
```
</details>

<details>
<summary>Windows（.NET 10 SDK。macOS／Linux からのクロスビルドも可）</summary>

```sh
dotnet test windows/tests/AgentSpeed.Core.Tests
dotnet test windows/tests/AgentSpeed.Presentation.Tests
./windows/scripts/publish.sh    # → dist/AgentSpeed-Windows-{x64,arm64}.zip
```
</details>

<details>
<summary>Linux（CMake、g++ 12 以降。アプリには Qt WebSockets を含む Qt 6.8 が必要）</summary>

```sh
cmake -S linux -B build -G Ninja -DAGENTSPEED_BUILD_TESTS=ON -DAGENTSPEED_BUILD_APP=ON
cmake --build build && ctest --test-dir build
linux/packaging/package.sh build dist 1.10.0   # → AppImage と .deb
```
</details>

## リンク

[Codex Radar](https://codexradar.com/)

## ライセンス

[MIT](LICENSE) © 2026 zoefix
