# ShareSystemChecker 設計書

作成日：2026-12-11

## 1. 目的と背景

データ公開システム（SQL Server）では、全件更新を「新テーブル作成 → BulkCopy → 公開テーブル DROP → リネーム」で行っている。
公開テーブルに対して長時間の全件参照（SELECT）が走っていると、DROP がスキーマ変更ロック（Sch-M）を待って止まる。そのうえ、待っている DROP の後ろに、後から来た SELECT まで並んでしまう。結果として、本番の公開データが更新されず、更新バッチがタイムアウトで失敗する。

根本対策（制御テーブル切替方式への再構築）は別フォルダ（ShareSystem）で進めている。それまでの運用対策として、次のことができるアプリを作る。

- 長時間の参照や、更新を止めているセッションを**検出して管理者にメールで通知**する
- 画面のセッション一覧から、管理者が**切断（KILL）**できる

これにより、検証環境の接続先を本番に戻せるようになる（別サーバー参照による擬似申請の手間をなくす）。

## 2. ゴール・やらないこと・失敗とみなすこと

### ゴール
- ブロッキング（誰かが N 秒以上待たされている状態）を検出し、メールで通知する
- 監視対象 DB で N 分以上実行中の処理（長時間参照）を、更新を止める前に検出し、メールで通知する
- 画面で現在のセッションを一覧表示し、切断できる
- 監視の仕組み（拡張イベント・blocked process threshold）を画面のボタンで有効化・無効化できる
- 検出履歴と操作ログ（誰が・いつ・何をしたか）を残し、画面で確認できる
- 自動切断の機能を持つ。ただし**既定は無効**で、設定で有効化する

### やらないこと（初版）
- 複数サーバー・複数 DB の監視（**1 サーバー・1 DB 固定**。対象テーブルはその DB の全テーブル）
- 監視設定（閾値など）の画面からの編集（設定ファイルで行う）
- 更新バッチ側の改修（DROP 前の事前切断など）

### 失敗とみなすこと（動いても NG）
- 監視そのものが本番サーバーの負荷になる（重い拡張イベント、頻繁で重い DMV クエリ）
- 関係ないセッションや、書き込み中のセッションを切断してしまう
- 同じ事象でメールが大量に届く
- 誰が切断したか分からない

## 3. 前提・制約

- SQL Server（本番）は 1 台、**SQL Server 2022 以降**、監視対象 DB は 1 つ。復旧モデル SIMPLE、RCSI ON
- 接続アカウントは**監視用の専用ドメインアカウント 1 つ**。IIS アプリケーションプールと Batch サービスの両方の実行アカウントにする
- Batch は **IIS と同じサーバー**で動かす
- 監視用ログインには、DBA に一度だけ次の権限を付与してもらう（付与可能な見込み。2022 以降では VIEW SERVER STATE が VIEW SERVER PERFORMANCE STATE 等を含む）

  ```sql
  GRANT ALTER SETTINGS          TO [監視用ログイン];  -- blocked process threshold の変更
  GRANT ALTER ANY EVENT SESSION TO [監視用ログイン];  -- 拡張イベントの作成・開始
  GRANT VIEW SERVER STATE       TO [監視用ログイン];  -- セッション一覧・イベントファイル読み取り
  GRANT ALTER ANY CONNECTION    TO [監視用ログイン];  -- KILL
  ```

- 履歴用に、同じ SQL Server 上に専用 DB（`ShareSystemChecker`）を作る。DB の作成は DBA 作業（スクリプトを用意する）。テーブルは Batch が起動時に自動作成する（存在しなければ作る）
- 接続は Windows 統合認証（上記の専用アカウント）。SQL 認証でも接続文字列の変更だけで動くようにする
- 読み取り側が別 DB から 3 部構成名で監視対象 DB を参照している可能性を考慮する（「現在の DB」だけで判定しない。5.2 参照）
- 開発・デバッグは Windows の Visual Studio で行う（AppHost を F5）。Docker は使わない。Mac 上の検証用 SQL Server（Colima）での動作確認は可
- ソースは GitHub の公開リポジトリ `greenmenma/ShareSystemChecker` に置き、変更のたびに main へ確認なしでコミット・プッシュする。**公開リポジトリなので、本番のサーバー名・ドメイン・メールアドレスは書かず、プレースホルダーにする**。CLAUDE.md・.claude/ は .gitignore で除外する

## 4. 構成

| プロジェクト | 種類 | 役割 | 配置 |
|---|---|---|---|
| ShareSystemChecker.Web.AppHost | Aspire | デバッグ用。Server・Client（Vite）・Batch を同時起動 | 発行しない |
| ShareSystemChecker.Web.Server | ASP.NET Core（net10.0） | API、Windows 認証、セッション一覧・切断、監視の有効化／無効化 | IIS（Default Web Site のサブフォルダ）に Web Deploy で発行 |
| ShareSystemChecker.Web.Client | React + Vite（esproj） | 画面 | Server の発行時にビルドされ、wwwroot に配置 |
| ShareSystemChecker.Batch | Worker Service（net10.0） | 検出・メール通知・履歴記録・（将来）自動切断 | Windows サービスとして稼働 |

ソリューションは `ShareSystemChecker.slnx`。ルートのファイルは Solution Items に含める（CLAUDE.md と .claude/ は除く）。

### ShareSystemAlterViewCheck から流用する仕組み
- HTTPS のみ、ホスト名だけのアクセスに既定ドメインを付与（`HostRedirectMiddleware`、`HostRedirect:DefaultDomain`）
- IIS サブフォルダ対応（相対パス、PathBase）
- esproj の ProjectReference（`ReferenceOutputAssembly=false`）で、発行時だけ React を wwwroot に出力
- Server 単体 F5 では SpaProxy で Vite を起動、AppHost からは SpaProxy を無効にして Vite を別リソースで起動
- ルートの `nuget.config`（nuget.org のみ）、`.editorconfig`、`.gitattributes`
- バージョン：net10.0、Aspire 13.6.5、Microsoft.Data.SqlClient 7.1.1（既存と同じ）

### 役割分担
- **Batch**：検出（拡張イベントの読み取り・長時間実行のポーリング）、メール、検出履歴の書き込み、ハートビート、（設定で有効なら）自動切断
- **Web**：現在のセッション一覧（開いたとき・更新時に DMV を直接読む）、手動切断、監視の有効化／無効化、履歴・操作ログ・Batch 状態の表示
- Batch と Web は直接通信しない。共有するのは専用 DB だけ

## 5. 検出の仕組み

### 5.1 ブロッキング検出（拡張イベント）

`blocked_process_report` だけを集める拡張イベントのセッションを使う。

```sql
CREATE EVENT SESSION [ShareSystemChecker_Blocking] ON SERVER
ADD EVENT sqlserver.blocked_process_report (
    WHERE ([database_id] = <有効化ボタン押下時に DB_ID() で取得した値>))
ADD TARGET package0.event_file (
    SET filename = N'<ログフォルダ>\ShareSystemChecker_Blocking.xel',
        max_file_size = (5),                         -- MB
        max_rollover_files = (4))                    -- 最大 約 20MB で古いものから上書き
WITH (MAX_DISPATCH_LATENCY = 5 SECONDS,
      EVENT_RETENTION_MODE = ALLOW_SINGLE_EVENT_LOSS,
      STARTUP_STATE = ON);
```

- database_id は固定値を持たず、**有効化ボタンを押すたびに取得**する（DB の復元・作り直しで ID が変わるため）。Batch 側でも XML の DB で再確認する
- ファイルは **絶対パスで指定**する。ログフォルダは `SERVERPROPERTY('ErrorLogFileName')` のフォルダから求め、パスを `chk.MonitorSetting` に保存する。セッションを削除するとパスが DMV から取れなくなるため、Batch はこの保存値を使う
- `blocked process threshold`（秒）を設定すると、ブロックが続く間、閾値秒ごとにイベントが出る
- **受信方式はファイル読み取り**とする。Batch が 15 秒ごとに `sys.fn_xe_file_target_read_file` で前回の続き（ファイル名＋オフセットを専用 DB に保存）から読む
  - 理由：Batch の停止中・再起動中のイベントも取りこぼさない。ディスク使用量は上限約 20MB に固定。通知の遅れは最大 15 秒程度で、閾値が秒〜分単位なので実害はない
  - ロールオーバーで前回のファイルが消えていた場合は、最初から読み直す（重複は 5.3 のまとめ処理で吸収する）
  - 無効化（DROP EVENT SESSION）しても .xel ファイルは残る。読み取り位置はそのまま引き継ぎ、再有効化後も続きから読む
- イベントの XML から、待たされている側・待たせている側の spid、ログイン、ホスト、アプリ名、lastbatchstarted、xactid、待機時間、待機リソース、lockMode、SQL（inputbuf）を取り出す
- **XML にはログイン時刻が含まれない**。セッションの同一性は（spid、lastbatchstarted）で判断する。Batch が読み取り時にそのセッションがまだ生きていれば `sys.dm_exec_sessions` から login_time を補うが、必須にはしない

### 5.1.1 更新停止（DDL 待ち）の判定
- 待たされている側の `lockMode="Sch-M"`（待機種別 LCK_M_SCH_M、待機リソースが OBJECT）で判定する。inputbuf の文字列は途中で切れたり `Proc [Database Id = ...]` の形になったりするので使わない

### 5.2 長時間実行の検出（DMV ポーリング）

Batch が 60 秒ごと（設定可）に次の条件で `sys.dm_exec_requests` を読む。数ミリ秒で終わる軽いクエリにする。

- 監視対象 DB を使っている：`database_id` が監視対象 DB、**または** `sys.dm_tran_locks` に `resource_database_id` が監視対象 DB のロック（Sch-S 含む）を持つ（別 DB から 3 部構成名で参照しているセッションも拾うため）
- `total_elapsed_time` が閾値（例：10 分、設定可）以上
- ユーザーセッション（`is_user_process = 1`）で、自分自身（Batch・Web の接続）は除く
- `sys.dm_exec_sessions` と結合して、ログイン・ホスト・アプリ名・ログイン時刻を取る。SQL 本文は `sys.dm_exec_sql_text` から取る

### 5.3 検出のまとめ方（インシデント）

同じ事象で何度も検出されるため、**インシデント単位**でまとめる。

- 長時間実行：キー＝（session_id、login_time、request の start_time）
- ブロッキング：**最上位のブロック元（head blocker）単位で 1 件**にまとめる。キー＝（head blocker の spid、lastbatchstarted）
  - DROP が Sch-M を待つと、後から来た SELECT はすべて DROP の後ろに並び、待たされているプロセスごとにイベントが出る。ペア単位でまとめるとメールが大量に届くため
  - 同じ時刻付近のイベントから待ちの連鎖（A が B を待ち、B が C を待つ…）を組み立て、自分は誰も待っていないブロック元を head blocker とする
  - インシデントには、連鎖に含まれる待たされているプロセスの数・最大待機時間・Sch-M 待ち（更新停止）の有無を持たせる
- 同じキーの検出は、既存インシデントの「最終検出時刻」「最大待機／実行時間」を更新するだけにする
- 一定時間（例：5 分）検出されなければ、そのインシデントは終了とみなす

### 5.4 区分

| 区分 | 条件 | 意味 |
|---|---|---|
| 注意 | 長時間実行 | まだ誰も止めていないが、DROP を止める予備軍 |
| 警告 | ブロッキング | 実際に誰かを待たせている |
| 警告（更新停止） | ブロッキングの連鎖に Sch-M 待ち（DROP / ALTER / TRUNCATE / SWITCH / sp_rename 等）を含む（5.1.1）| 公開データの更新が止まっている。自動切断の対象候補 |

## 6. メール通知

- SMTP（MailKit を使用）。サーバー・ポート・TLS・認証・差出人・宛先（複数）は Batch の設定ファイル
- 通知のタイミング：インシデントの開始時に 1 通。同じインシデントは抑止時間（例：30 分、設定可）の間は再送しない。抑止時間を過ぎて続いていれば「継続中」として再送する
- 本文（日本語）：区分、検出時刻、継続時間、待たせている側／長時間実行中のセッション情報（spid、ログイン、ホスト、アプリ名、SQL の先頭）、待たされている側の情報、画面の URL
- 送信の失敗はログに残し、次の周期で再試行する（検出処理は止めない）
- 区分ごとに通知の有無を設定できる（例：「注意」は通知しない）

## 7. 自動切断（初版は既定で無効）

設定 `AutoKill:Enabled = false` を既定とする。有効にしたときだけ、次の条件をすべて満たすセッションを Batch が切断する。

- 区分が「警告（更新停止）」で、Sch-M 待ちが `AutoKill:MinBlockedSeconds`（例：60 秒）以上続いている
- 切断対象は **head blocker** で、**読み取りのみ**である（書き込みトランザクションを持たない。`sys.dm_tran_database_transactions` のログ使用量が 0、X/IX/U ロックを持たない）
- head blocker のログインが除外リスト（`AutoKill:ExcludeLogins`）に含まれない
- 切断の直前に **DMV で現在の状態を再確認**する：その spid が今も Sch-M 待ちのセッションを（直接または連鎖で）待たせていること、最終リクエスト開始時刻が lastbatchstarted と一致すること（spid の再利用やファイル読み取りの遅れによる誤切断を防ぐ）

切断したら操作ログに記録し（操作者は `Batch(自動)`）、メールで知らせる。

## 8. 画面（Web）

Windows 認証（IIS の Windows 認証＋ASP.NET の Negotiate）。ドメインユーザーなら誰でも操作できる。操作者名は操作ログに残す。

### 8.1 ダッシュボード
- Batch の状態（最終ハートビート時刻。2 分以上途絶えたら赤表示）
- 監視の状態（blocked process threshold の値、拡張イベントのセッションの有無・稼働状態）
- 進行中のインシデント（区分で色分け）

### 8.2 セッション一覧
- 監視対象 DB を使っているユーザーセッション（5.2 と同じ判定：現在の DB またはロックの DB）を表示する（spid、ログイン、ホスト、アプリ名、状態、実行時間、待機種別、ブロック元 spid、オープントランザクション数、SQL）
- 閾値を超えたもの、他を待たせているものを強調表示する
- 自動更新（10 秒ごと、一時停止できる）
- **［切断］**：確認ダイアログで対象の SQL を表示し、理由（任意）を入力して実行する。サーバー側では次を確認してから KILL する
  - 自分自身・システムセッションではない
  - 監視対象 DB を使っている（5.2 と同じ判定）
  - spid とログイン時刻が、画面に表示したものと同じ（再利用されていない）
- **書き込み中・DDL のセッション**（書き込みトランザクションを持つ、X/IX/U ロックを持つ、Sch-M を要求中）は、一覧で印を付け、切断時に赤い警告を出して**もう一度確認**してから切断する（更新バッチを誤って止めないため。緊急時に止める余地は残す）。サーバー側でも、確認済みフラグがなければ拒否する
- 一覧では head blocker を最も目立たせ、更新バッチ（Sch-M 待ち）は「待たされている更新処理」として区別して表示する
- 結果は操作ログに記録する

### 8.3 検出履歴
- インシデントの一覧（期間・区分で絞り込み）。詳細では、待たせている側・待たされている側の SQL、拡張イベントの生 XML、通知の送信履歴を表示する

### 8.4 操作ログ
- 切断（手動・自動）、監視の有効化／無効化を、日時・操作者・対象・結果つきで一覧表示する

### 8.5 監視設定
- **［監視を有効化］**：現在の `blocked process threshold` を記録 → `show advanced options` を一時的に 1 にして閾値を設定 → 元に戻す → 拡張イベントのセッションを作成・開始。何度押しても同じ結果になるようにする（既にあれば作り直さない）
- **［監視を無効化］**：セッションを停止・削除し、閾値を記録しておいた元の値に戻す
- 権限不足のエラーは「どの権限が足りないか」を画面に分かるように表示する
- Batch の主な設定値（閾値、通知の有無、自動切断の有無）を表示する（Batch がハートビートで書いた値を表示。編集はできない）

## 9. 専用 DB（ShareSystemChecker）

スキーマ `chk`。

| テーブル | 内容 |
|---|---|
| `chk.Incident` | インシデント（区分、キー、開始・最終検出・終了時刻、最大待機／実行時間、待たせている側・待たされている側のセッション情報と SQL、通知済み時刻） |
| `chk.BlockingEvent` | 拡張イベントの生データ（受信時刻、イベント時刻、XML、Incident への参照） |
| `chk.OperationLog` | 操作ログ（日時、操作者、操作種別、対象 spid・ログイン・ホスト・SQL、理由、結果、エラー内容） |
| `chk.MailLog` | メール送信履歴（日時、Incident、宛先、件名、結果） |
| `chk.XeReadState` | 拡張イベントファイルの読み取り位置（ファイル名、オフセット） |
| `chk.MonitorSetting` | 有効化時に記録した元の blocked process threshold、拡張イベントファイルの絶対パス、監視対象 database_id |
| `chk.BatchStatus` | ハートビート（最終時刻、ホスト名、バージョン、有効な設定値の JSON） |

- 保持期間：既定 180 日。Batch が 1 日 1 回、古い行を削除する（設定可）
- `create-checker-db.sql`（DB 作成と権限付与）を `db/` に置く

## 10. 設定（appsettings.json）

- Web.Server：`ConnectionStrings:MonitoredDb`、`ConnectionStrings:CheckerDb`、`Monitor:DatabaseName`、`Monitor:BlockedProcessThresholdSeconds`（有効化ボタンで設定する値、既定 10）、`Monitor:LongRunningMinutes`（一覧の強調表示用）、`HostRedirect:*`
- Batch：上の接続文字列と DB 名に加えて、`Monitor:XePollSeconds`（15）、`Monitor:LongRunningPollSeconds`（60）、`Monitor:LongRunningMinutes`（10）、`Monitor:IncidentCloseMinutes`（5）、`Mail:*`（SMTP、宛先、抑止分、区分ごとの通知有無、画面 URL）、`AutoKill:*`（Enabled=false、MinBlockedSeconds、ExcludeLogins）、`Retention:Days`（180）
- 本番の値はプレースホルダーでコミットし、実値は発行先で設定する

## 11. 配置

- **Web**：Server の `Properties/PublishProfiles` に Web Deploy 用の発行プロファイル（サーバー名等はプレースホルダー）を置く。IIS 側で Windows 認証を有効化・匿名認証を無効化する（web.config で指定）
- **Batch**：`dotnet publish -c Release -r win-x64` で発行し、`sc.exe create` でサービス登録する。手順とスクリプトを docs に書く。ログは Windows イベントログとファイルに出す
- **初回セットアップ手順書**：DBA への GRANT 依頼、専用 DB 作成、Web・Batch の配置、画面で［監視を有効化］

## 12. テスト

- 単体テスト（xUnit）：blocked_process_report の XML 解析、インシデントのまとめ方、通知の抑止、自動切断の判定、切断前の安全確認
- 結合確認：Mac の検証用 SQL Server（Colima）で、長時間 SELECT 中に DROP を実行してブロッキングを起こし、検出・通知（ローカルの SMTP 受信ツール等）・画面からの切断を確認する

## 13. 作り方の比較（検討した案）

### 拡張イベントの受け取り方
- **ファイル読み取り（採用）**：取りこぼしがなく、仕組みが単純。ディスクは約 20MB 上限。通知が最大 15 秒遅れる
- リアルタイム受信（XELite）：遅れはないが、Batch の停止中・再起動中のイベントは失われる
- ユーザーの希望は「容量を圧迫しないなら良い方」。上限を設ければ容量は問題にならないので、取りこぼさないファイル読み取りを選んだ

### 長時間参照の検出
- 拡張イベントでは実行中のクエリの経過時間が取れない（終了時にしかイベントが出ない）ため、DMV の軽いポーリングを併用する

### 履歴の保存先
- **専用 DB（採用）**：Batch と IIS が別サーバーでも共有でき、検索しやすい
- JSON ファイル：同じサーバーか共有フォルダが必要になる

### 自動切断
- 初版は通知だけ。後から設定で自動切断を有効化できるようにしておく（ユーザー指定）

## 14. 実装者に任せること（Claude の判断で決めた点を含む）

- ブロッキングを head blocker 単位でまとめる（大量メール防止。レビュー指摘を受けた Claude の判断）
- 「監視対象 DB を使っている」の判定に、ロックの DB（`sys.dm_tran_locks`）も含める（3 部構成名での参照対策。Claude の判断）
- 共有コード用のクラスライブラリは作らない。ユーザー指定の 4 プロジェクト構成を守るため。Web と Batch の重複（DB アクセス・モデル）は小さい範囲に留める
- 画面のデザイン、API の形、DB アクセスの方式（Dapper か ADO.NET 直書きか）
- 閾値などの既定値の細かい調整
