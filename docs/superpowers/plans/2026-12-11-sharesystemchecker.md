# ShareSystemChecker 実装計画

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 公開 DB のブロッキング・長時間実行を検出してメール通知し、画面から安全に切断できる監視アプリ（Web + Windows サービス）を作る。

**Architecture:** Batch（Worker Service）が拡張イベントのファイルを 15 秒ごと、DMV を 60 秒ごとに読み、インシデントにまとめて専用 DB（ShareSystemChecker）へ記録し、MailKit で通知する。Web.Server（ASP.NET Core、Windows 認証）は DMV を直接読んでセッション一覧・切断・監視の有効化／無効化を行い、専用 DB の履歴を表示する。Web.Client（React）は発行時に wwwroot へ配置される。

**Tech Stack:** .NET 10（net10.0）、ASP.NET Core Minimal API、Microsoft.Data.SqlClient 7.1.1、MailKit、Microsoft.Extensions.Hosting.WindowsServices、Microsoft.AspNetCore.Authentication.Negotiate、React 19 + Vite 8 + TypeScript 5.9（esproj）、Aspire 13.6.5、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-11-sharesystemchecker-design.md`（必読。本計画は設計書の値を前提とする）

## Global Constraints

- ルート：`/Users/aokishouei/Workspace/Dse/Works/ShareSystemChecker`、ソリューション `ShareSystemChecker.slnx`
- プロジェクト名：`ShareSystemChecker.Web.AppHost` / `ShareSystemChecker.Web.Server` / `ShareSystemChecker.Web.Client` / `ShareSystemChecker.Batch`（＋テスト `ShareSystemChecker.Tests`）
- 共有クラスライブラリは作らない（Web と Batch で小さな重複を許容）
- コード内コメント・Markdown・画面文言・メール本文は日本語。識別子は英語
- HTTPS のみ、`HostRedirect:DefaultDomain` によるドメイン付与、IIS サブフォルダ（相対パス・PathBase）対応。仕組みは `../ShareSystemAlterViewCheck` から流用する
- 発行時だけ React の dist が wwwroot に出る（esproj ProjectReference、`ReferenceOutputAssembly=false`）
- 公開リポジトリ `greenmenma/ShareSystemChecker`。本番のサーバー名・ドメイン・メールアドレスはコミットしない（プレースホルダー）。`CLAUDE.md`・`.claude/` は .gitignore
- 変更のたびに main へ確認なしでコミット・プッシュ（各タスクの最後）
- SQL Server 2022 以降、監視対象は 1 サーバー 1 DB（その DB の全テーブル）
- 「監視対象 DB を使っている」＝ `session.database_id = 対象` または `sys.dm_tran_locks.resource_database_id = 対象` のロックを持つ
- 拡張イベントセッション名 `ShareSystemChecker_Blocking`、event_file は絶対パス、`max_file_size=5`、`max_rollover_files=4`、`MAX_DISPATCH_LATENCY=5 SECONDS`、`STARTUP_STATE=ON`
- 既定値：XePollSeconds=15、LongRunningPollSeconds=60、LongRunningMinutes=10、IncidentCloseMinutes=5、Mail:SuppressMinutes=30、BlockedProcessThresholdSeconds=10、AutoKill:Enabled=false、AutoKill:MinBlockedSeconds=60、Retention:Days=180
- 統合テストは環境変数 `SSC_TEST_SQL`（接続文字列、sysadmin 相当）がなければスキップする。Mac では `sharesystemalterviewcheck-sql`（ポート 14330）を起動して使う

## Review Focus

1. **spid の再利用・状態変化後の切断**：画面表示から切断ボタンまでの間にセッションが入れ替わっていたら、切断せず「状態が変わりました」と返すこと（Task 9 の `KillGuardTests`）
2. **書き込み中セッションの切断**：確認フラグなしの切断要求はサーバー側で拒否すること（画面を経由しない API 直叩きでも）（Task 9）
3. **拡張イベントファイルのロールオーバー・欠落**：保存済みのファイルが消えていたら、先頭から読み直して例外で止まらないこと（Task 5 の `XeFileReaderIntegrationTests`）
4. **メール送信失敗**：SMTP が落ちていても検出・記録は続き、次周期で再送されること（Task 6 の `NotificationDispatcherTests`）
5. **権限不足**：GRANT が足りないとき、有効化ボタンや切断が「どの権限が足りないか」を日本語で返すこと（Task 9 の `SqlPermissionMessageTests`）

---

### Task 1: ソリューションの土台と GitHub リポジトリ

**Files:**
- Create: `nuget.config`, `.editorconfig`, `.gitattributes`, `.gitignore`（ShareSystemAlterViewCheck からコピー。.gitignore の「検証ログ」節は残す）
- Create: `README.md`（概要・構成・ビルド方法・セットアップ手順書へのリンク）
- Create: `ShareSystemChecker.slnx`（Solution Items にルートファイルと docs/、db/ を含める）
- Create: 各プロジェクトの空の雛形（`dotnet new worker` / `web` / `aspire-apphost` 相当 + esproj は AlterViewCheck からコピーして名前置換）、`ShareSystemChecker.Tests`（xunit.v3、Batch と Web.Server を参照）
- Create: `CLAUDE.md`（目的・構成ルール・Git 運用・ビルドコマンド。AlterViewCheck の CLAUDE.md の書き方に倣う）、`.claude/skills/git-publish/SKILL.md`（ソリューション名を置換したもの）

- [ ] **Step 1:** フォルダは作成済み（docs/ あり）。`git init -b main` し、上のファイルを作る。Server の csproj は AlterViewCheck の Server.csproj と同じ構成（SpaRoot、SpaProxy、esproj 参照、DebugEnsureNodeEnv、App_Data 除外）で名前を置換。SpaProxyServerUrl のポートは `https://localhost:52741`、Server の https ポートは `7241`
- [ ] **Step 2:** `dotnet build ShareSystemChecker.slnx` → 成功。`cd ShareSystemChecker.Web.Client && npm install && npm run build` → 成功
- [ ] **Step 3:** `dotnet test` → テスト 0 件で成功
- [ ] **Step 4:** `gh repo create greenmenma/ShareSystemChecker --public --source . --remote origin`、初回コミット（設計書・計画書を含む）、`git push -u origin main`。`git ls-files | grep -E 'CLAUDE|\.claude'` が空であること

### Task 2: 専用 DB のスキーマ

**Files:**
- Create: `db/create-checker-db.sql`（CREATE DATABASE ShareSystemChecker、監視用ログインのユーザー作成と db_owner、サーバー権限 4 つの GRANT。ログイン名は `<DOMAIN\監視用アカウント>` プレースホルダー）
- Create: `ShareSystemChecker.Batch/Data/CheckerSchema.cs`
- Test: `ShareSystemChecker.Tests/Batch/CheckerSchemaIntegrationTests.cs`

**Interfaces:**
- Produces: `static Task CheckerSchema.EnsureAsync(SqlConnection conn, CancellationToken ct)`（スキーマ `chk` と 7 テーブルを、なければ作る。何度呼んでも同じ結果）
- テーブル列（Web もこの名前で読む）：
  - `chk.Incident(Id bigint identity PK, Kind tinyint /*0=LongRunning,1=Blocking,2=UpdateBlocked*/, IncidentKey nvarchar(200) , StartedAtUtc, LastSeenAtUtc, EndedAtUtc null, MaxDurationMs bigint, MaxBlockedCount int, Spid int, LoginName, HostName, ProgramName nvarchar(256), LoginTime datetime2 null, RequestStart datetime2 null, SqlText nvarchar(max), BlockedSqlText nvarchar(max) null, LastNotifiedAtUtc null, NotifiedKind tinyint null, NotifyCount int)`、`IncidentKey` に「EndedAtUtc IS NULL」のフィルター付き一意インデックス
  - `chk.BlockingEvent(Id, IncidentId null, EventTimeUtc, ReceivedAtUtc, MonitorLoop bigint, BlockedSpid, BlockingSpid, EventXml xml)`
  - `chk.OperationLog(Id, AtUtc, UserName, Action nvarchar(50) /*Kill, AutoKill, Enable, Disable*/, Spid null, TargetLogin, TargetHost, TargetSql, Reason, Succeeded bit, Detail nvarchar(max))`
  - `chk.MailLog(Id, AtUtc, IncidentId, ToAddresses, Subject, Succeeded, Error)`
  - `chk.XeReadState(Id tinyint PK=1, FileName nvarchar(400), FileOffset bigint)`
  - `chk.MonitorSetting(Id tinyint PK=1, OriginalThresholdSeconds int null, XeFilePath nvarchar(400), DatabaseId int, EnabledAtUtc, EnabledBy)`
  - `chk.BatchStatus(Id tinyint PK=1, HeartbeatAtUtc, HostName, Version, SettingsJson nvarchar(max))`

- [ ] **Step 1:** 失敗するテスト `EnsureAsync_creates_all_tables_and_is_idempotent`：一時 DB を作り、EnsureAsync を 2 回呼び、`sys.tables` の chk スキーマが 7 件であることを確認（`SSC_TEST_SQL` なしならスキップ）
- [ ] **Step 2:** `dotnet test --filter CheckerSchema` → FAIL
- [ ] **Step 3:** 実装（`IF OBJECT_ID(...) IS NULL CREATE TABLE ...` の連続）
- [ ] **Step 4:** テスト PASS
- [ ] **Step 5:** コミット・プッシュ

### Task 3: blocked_process_report の解析

**Files:**
- Create: `ShareSystemChecker.Batch/Detection/BlockedProcessReport.cs`、`BlockedProcessReportParser.cs`
- Test: `ShareSystemChecker.Tests/Batch/BlockedProcessReportParserTests.cs`、サンプル `ShareSystemChecker.Tests/Batch/Samples/*.xml`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record ProcessInfo(int Spid, string? LoginName, string? HostName, string? ClientApp,
      DateTime? LastBatchStarted, long? XactId, string? LockMode, string? WaitResource,
      long WaitTimeMs, string? InputBuffer, int? CurrentDb);
  public sealed record BlockedProcessReport(DateTime EventTimeUtc, int DatabaseId, long MonitorLoop,
      ProcessInfo Blocked, ProcessInfo Blocking, string EventXml);
  public static class BlockedProcessReportParser {
      public static BlockedProcessReport? Parse(string eventXml); // 解析不能なら null
  }
  ```
- `IsSchemaModWait` 判定：`Blocked.LockMode == "Sch-M"`（大文字小文字無視）

- [ ] **Step 1:** サンプル XML を 3 つ作る：(a) SELECT が DROP（lockMode="Sch-M"）を待たせる、(b) SELECT が DROP の後ろで待つ（blocking 側が DROP）、(c) inputbuf がプロシージャ形式。`fn_xe_file_target_read_file` の event_data 形式（`<event name="blocked_process_report" timestamp=...><data name="database_id">…<data name="blocked_process"><value><blocked-process-report monitorLoop=...>`）
- [ ] **Step 2:** テスト `Parse_schema_mod_wait`（Spid・LockMode="Sch-M"・WaitTimeMs・LoginName・LastBatchStarted・MonitorLoop を検証）、`Parse_reader_blocked_behind_ddl`、`Parse_proc_inputbuf_keeps_text`、`Parse_broken_xml_returns_null` → FAIL
- [ ] **Step 3:** `System.Xml.Linq` で実装。timestamp は UTC
- [ ] **Step 4:** PASS → コミット・プッシュ

### Task 4: 連鎖の組み立てとインシデント管理（純粋ロジック）

**Files:**
- Create: `ShareSystemChecker.Batch/Detection/BlockingChainBuilder.cs`、`Incidents/Incident.cs`、`Incidents/Detection.cs`、`Incidents/IncidentTracker.cs`、`Options/MonitorOptions.cs`、`Options/MailOptions.cs`
- Test: `ShareSystemChecker.Tests/Batch/BlockingChainBuilderTests.cs`、`IncidentTrackerTests.cs`

**Interfaces:**
- Consumes: Task 3 の型
- Produces:
  ```csharp
  public enum IncidentKind : byte { LongRunning = 0, Blocking = 1, UpdateBlocked = 2 }
  public sealed record BlockingChain(DateTime EventTimeUtc, ProcessInfo Head, int BlockedCount,
      long MaxWaitMs, bool HasSchemaModWait, IReadOnlyList<BlockedProcessReport> Reports);
  public static class BlockingChainBuilder {
      public static IReadOnlyList<BlockingChain> Build(IReadOnlyList<BlockedProcessReport> reports);
  }
  public sealed record SessionSnapshot(int Spid, string? LoginName, string? HostName, string? ProgramName,
      DateTime? LoginTime, DateTime? RequestStart, string? SqlText);
  public sealed record Detection(IncidentKind Kind, string Key, DateTime DetectedAtUtc, long DurationMs,
      int BlockedCount, SessionSnapshot Subject, string? BlockedSqlText);
  public static class DetectionFactory {
      public static Detection FromChain(BlockingChain c);          // Key = $"B:{Head.Spid}:{Head.LastBatchStarted:O}"
      public static Detection FromLongRunning(SessionSnapshot s, long elapsedMs, DateTime nowUtc); // Key = $"L:{Spid}:{LoginTime:O}:{RequestStart:O}"
  }
  public sealed class Incident { /* chk.Incident の列と同名のプロパティ（Kind は IncidentKind、Key は IncidentKey） */ }
  public sealed record TrackerResult(IReadOnlyList<Incident> Upserts, IReadOnlyList<Incident> ToNotify, IReadOnlyList<Incident> Closed);
  public sealed class IncidentTracker(MonitorOptions monitor, MailOptions mail) {
      public TrackerResult Apply(IReadOnlyList<Incident> open, IReadOnlyList<Detection> detections, DateTime nowUtc);
  }
  ```
- `MonitorOptions`：DatabaseName, XePollSeconds, LongRunningPollSeconds, LongRunningMinutes, IncidentCloseMinutes。`MailOptions`：Host, Port, UseStartTls, UserName, Password, From, To(string[]), SuppressMinutes, NotifyKinds(IncidentKind[] 既定 全部), ScreenUrl

連鎖の組み立て：同じ MonitorLoop のレポートを 1 グループとし、辺 blocked→blocking を張る。グループ内で「blocked として現れない blocking spid」を head とし、head から辿れる blocked をその連鎖に含める。BlockedCount は連鎖内の blocked spid の重複なし件数、HasSchemaModWait は連鎖内に Sch-M 待ちがあるか。Kind は HasSchemaModWait なら UpdateBlocked、なければ Blocking。

インシデント規則：
- 同じ Key の open があれば LastSeenAtUtc・MaxDurationMs・MaxBlockedCount を更新、Kind は大きい方に昇格
- なければ新規（StartedAtUtc = DetectedAtUtc）
- 通知：Kind が NotifyKinds に含まれ、かつ（未通知、または now − LastNotifiedAtUtc ≥ SuppressMinutes、または NotifiedKind < 現在の Kind）
- 終了：今回検出されず、now − LastSeenAtUtc ≥ IncidentCloseMinutes なら EndedAtUtc = LastSeenAtUtc

- [ ] **Step 1:** テスト：
  - `Build_ddl_blocked_by_reader_and_readers_behind_ddl_is_one_chain`：SELECT(54)→DROP(60) 待ち、SELECT(61,62,63)→DROP(60) 待ち の 4 レポート（同 MonitorLoop）→ 連鎖 1 件、Head.Spid=54、BlockedCount=4、HasSchemaModWait=true
  - `Build_two_independent_heads_are_two_chains`
  - `Apply_same_key_updates_without_renotify_within_suppress`（30 分以内は ToNotify 空）
  - `Apply_renotifies_after_suppress_minutes`
  - `Apply_escalation_to_UpdateBlocked_notifies_immediately`
  - `Apply_closes_after_close_minutes_without_detection`
  - `Apply_kind_not_in_NotifyKinds_is_recorded_but_not_notified`
- [ ] **Step 2:** FAIL 確認 → **Step 3:** 実装 → **Step 4:** PASS → **Step 5:** コミット・プッシュ

### Task 5: Batch の DB アクセス・拡張イベント読み取り・長時間実行ポーリング

**Files:**
- Create: `ShareSystemChecker.Batch/Data/CheckerRepository.cs`、`Detection/XeFileReader.cs`、`Detection/LongRunningQuery.cs`、`Sql/LiveSessionQuery.cs`
- Test: `ShareSystemChecker.Tests/Batch/XeFileReaderIntegrationTests.cs`、`LongRunningQueryIntegrationTests.cs`

**Interfaces:**
- Consumes: Task 2〜4
- Produces:
  ```csharp
  public sealed class CheckerRepository(string checkerConnectionString) {
      Task<IReadOnlyList<Incident>> GetOpenIncidentsAsync(CancellationToken ct);
      Task SaveAsync(TrackerResult result, CancellationToken ct);              // Upserts/Closed を反映、Id を採番
      Task AddBlockingEventsAsync(IReadOnlyList<BlockedProcessReport> reports, IReadOnlyDictionary<string,long> incidentIdByKey, CancellationToken ct);
      Task<(string? FileName, long? Offset)> GetXeReadStateAsync(CancellationToken ct);
      Task SetXeReadStateAsync(string fileName, long offset, CancellationToken ct);
      Task<MonitorSettingRow?> GetMonitorSettingAsync(CancellationToken ct);   // XeFilePath, DatabaseId
      Task MarkNotifiedAsync(long incidentId, IncidentKind kind, DateTime atUtc, CancellationToken ct);
      Task AddMailLogAsync(long incidentId, string to, string subject, bool ok, string? error, CancellationToken ct);
      Task AddOperationAsync(string user, string action, SessionSnapshot? target, string? reason, bool ok, string? detail, CancellationToken ct);
      Task HeartbeatAsync(string hostName, string version, string settingsJson, CancellationToken ct);
      Task<int> PurgeAsync(int retentionDays, CancellationToken ct);
  }
  public sealed class XeFileReader(string monitoredConnectionString) {
      // xeFilePath の「拡張子前に * を付けたパターン」で fn_xe_file_target_read_file を呼び、続きから読む
      Task<XeReadResult> ReadAsync(string xeFilePath, string? lastFile, long? lastOffset, CancellationToken ct);
  }
  public sealed record XeReadResult(IReadOnlyList<string> EventXmls, string? LastFile, long? LastOffset);
  public sealed class LongRunningQuery(string monitoredConnectionString) {
      Task<IReadOnlyList<(SessionSnapshot Session, long ElapsedMs)>> FindAsync(string databaseName, int minMinutes, CancellationToken ct);
  }
  public sealed record LiveSessionState(int Spid, DateTime LoginTime, DateTime? LastRequestStart,
      bool HasWriteActivity, bool IsBlockingSchemaModWaiter);
  public sealed class LiveSessionQuery(string monitoredConnectionString) {
      Task<LiveSessionState?> GetAsync(int spid, string databaseName, CancellationToken ct);
  }
  ```
- `LongRunningQuery` の SQL は Global Constraints の「監視対象 DB を使っている」判定、`is_user_process=1`、`session_id <> @@SPID`、`program_name` が `ShareSystemChecker%` のものを除外
- `HasWriteActivity`：`sys.dm_tran_database_transactions.database_transaction_log_bytes_used > 0`（対象 DB）または対象 DB で X/IX/U/SIX/Sch-M ロックを保持（`request_status='GRANT'`）
- `IsBlockingSchemaModWaiter`：`dm_exec_requests` の blocking_session_id を辿った連鎖で、そのspid が `wait_type='LCK_M_SCH_M'` の要求の上流にいる（再帰 CTE）
- ファイル欠落時：保存済み lastFile が `fn_xe_file_target_read_file` でエラー（またはファイルなし）なら、lastFile=null で先頭から読み直す
- 接続文字列には `Application Name=ShareSystemChecker.Batch` を付ける（Web は `ShareSystemChecker.Web`）

- [ ] **Step 1:** 統合テスト：
  - `XeFileReader_reads_new_events_from_offset`：テスト用 XE セッション（event_file、短いパス）で長い SELECT（`HOLDLOCK` で S ロックを保持）中に別接続で `ALTER TABLE ... ` を発行してブロック（threshold は 5 秒に設定・終了時に元へ戻す）→ 1 回目で 1 件以上、2 回目（offset 指定）で新規分のみ
  - `XeFileReader_restarts_from_head_when_saved_file_missing`
  - `LongRunningQuery_finds_session_reading_target_db_via_three_part_name`：master に接続した接続から `WAITFOR` 付きで対象 DB を 3 部構成名で参照中 → 検出される（minMinutes=0）
  - `LiveSessionQuery_reports_write_activity_for_open_insert_transaction`
- [ ] **Step 2:** FAIL → **Step 3:** 実装 → **Step 4:** PASS → **Step 5:** コミット・プッシュ

### Task 6: メール通知

**Files:**
- Create: `ShareSystemChecker.Batch/Notification/MailComposer.cs`、`IMailSender.cs`、`SmtpMailSender.cs`（MailKit）、`NotificationDispatcher.cs`
- Test: `ShareSystemChecker.Tests/Batch/MailComposerTests.cs`、`NotificationDispatcherTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record MailMessageData(string Subject, string Body);
  public static class MailComposer { public static MailMessageData Compose(Incident i, MailOptions o, DateTime nowUtc); }
  public interface IMailSender { Task SendAsync(IReadOnlyList<string> to, MailMessageData msg, CancellationToken ct); }
  public sealed class NotificationDispatcher(IMailSender sender, CheckerRepository repo, MailOptions o, ILogger<NotificationDispatcher> log) {
      Task DispatchAsync(IReadOnlyList<Incident> toNotify, DateTime nowUtc, CancellationToken ct); // 成功時のみ MarkNotified。失敗は MailLog に記録して例外を投げない
  }
  ```
- 件名：`[ShareSystemChecker][{区分名}] spid {Spid} {LoginName} {継続分}分` 、継続中の再送は先頭に `[継続]`。区分名：LongRunning=注意（長時間実行）、Blocking=警告（ブロッキング）、UpdateBlocked=警告（更新停止）
- 本文：区分、検出開始（日本時間表示）、継続時間、待たされている数、対象セッション（spid・ログイン・ホスト・アプリ・ログイン時刻）、SQL 先頭 1000 文字、待たされている側の SQL 先頭 500 文字、画面 URL（`ScreenUrl`）
- 時刻表示は `TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time")`（失敗時 `"Asia/Tokyo"`）

- [ ] **Step 1:** テスト：`Compose_update_blocked_subject_and_body`、`Compose_resend_has_continuation_prefix`、`Dispatch_failure_does_not_mark_notified_and_logs`（失敗する IMailSender のフェイク。CheckerRepository は `SSC_TEST_SQL` がなければ、ディスパッチャのテストはリポジトリをインターフェイス `INotificationStore`（MarkNotifiedAsync, AddMailLogAsync）で差し替える形にする）
- [ ] **Step 2:** FAIL → **Step 3:** 実装（`CheckerRepository` に `INotificationStore` を実装させる）→ **Step 4:** PASS → **Step 5:** コミット・プッシュ

### Task 7: 自動切断（既定は無効）

**Files:**
- Create: `ShareSystemChecker.Batch/AutoKill/AutoKillOptions.cs`、`AutoKillPolicy.cs`、`AutoKillExecutor.cs`
- Test: `ShareSystemChecker.Tests/Batch/AutoKillPolicyTests.cs`

**Interfaces:**
- Consumes: `Incident`、`LiveSessionState`、`LiveSessionQuery`、`CheckerRepository.AddOperationAsync`
- Produces:
  ```csharp
  public sealed class AutoKillOptions { bool Enabled = false; int MinBlockedSeconds = 60; string[] ExcludeLogins = []; }
  public sealed record AutoKillDecision(bool Kill, string Reason);
  public static class AutoKillPolicy {
      public static AutoKillDecision Decide(Incident i, LiveSessionState? live, AutoKillOptions o, DateTime nowUtc);
  }
  public sealed class AutoKillExecutor(...) { Task RunAsync(IReadOnlyList<Incident> open, DateTime nowUtc, CancellationToken ct); }
  ```
- Decide が Kill=true になる条件（全部）：Enabled、Kind=UpdateBlocked、`MaxDurationMs ≥ MinBlockedSeconds*1000`、live が非 null、`live.LoginTime`/`LastRequestStart` が incident の LoginTime（あれば）/RequestStart と一致、`!live.HasWriteActivity`、`live.IsBlockingSchemaModWaiter`、LoginName が ExcludeLogins にない（大文字小文字無視）。それ以外は理由文字列つきで Kill=false
- Executor：Kill なら `KILL {spid}`（spid は int を書式化、連結は数値のみ）→ OperationLog（UserName=`Batch(自動)`, Action=`AutoKill`）→ 結果をメール（MailComposer に「自動切断しました」通知を追加：`ComposeAutoKill(Incident, bool ok, string? error)`）

- [ ] **Step 1:** テスト：`Disabled_never_kills`、`Kills_reader_blocking_schema_mod_after_min_seconds`、`Does_not_kill_writer`、`Does_not_kill_when_spid_reused`（RequestStart 不一致）、`Does_not_kill_excluded_login`、`Does_not_kill_plain_blocking`
- [ ] **Step 2:** FAIL → **Step 3:** 実装 → **Step 4:** PASS → **Step 5:** コミット・プッシュ

### Task 8: Batch のホスト（Windows サービス）

**Files:**
- Create/Modify: `ShareSystemChecker.Batch/Program.cs`、`Workers/BlockingWorker.cs`、`Workers/LongRunningWorker.cs`、`Workers/HousekeepingWorker.cs`、`appsettings.json`、`appsettings.Development.json`
- Create: `scripts/install-batch-service.ps1`、`docs/batch-install.md`
- Test: `ShareSystemChecker.Tests/Batch/BatchHostTests.cs`

**Interfaces:**
- Consumes: Task 2〜7
- 設定キーは設計書 10 章どおり（`ConnectionStrings:MonitoredDb`、`ConnectionStrings:CheckerDb`、`Monitor:*`、`Mail:*`、`AutoKill:*`、`Retention:Days`）
- 起動時：`CheckerSchema.EnsureAsync`。失敗時はログを出して 1 分後に再試行（サービスは落とさない）
- BlockingWorker（XePollSeconds 周期）：MonitorSetting がなければ何もしない → XeFileReader → Parse → DB が対象のものだけ → Chain → Detection → open と一緒に Tracker.Apply → Save → BlockingEvent 保存 → Dispatcher → AutoKillExecutor
- LongRunningWorker（LongRunningPollSeconds 周期）：LongRunningQuery → Detection → Apply → Save → Dispatcher。**長時間と連鎖のインシデントは Kind が違うので別 Key**。両 Worker の Apply/Save は `SemaphoreSlim` で直列化
- HousekeepingWorker：1 分ごとに Heartbeat（SettingsJson は Monitor・Mail（Password 除く）・AutoKill の有効値）、1 日 1 回 Purge
- 各周期の例外はログに出して次周期へ（ワーカーを止めない）
- `builder.Services.AddWindowsService(o => o.ServiceName = "ShareSystemChecker.Batch")`、ログはイベントログ（`AddEventLog`、Windows のみ）とコンソール
- インストールスクリプト：`dotnet publish -c Release -r win-x64 --self-contained false -o <dir>` の後、`sc.exe create ShareSystemChecker.Batch binPath= ... obj= <DOMAIN\account> start= delayed-auto`、失敗時の再起動設定（`sc.exe failure`）

- [ ] **Step 1:** テスト `Host_builds_with_default_settings`（Host を Build だけして、オプションの既定値が Global Constraints どおりか確認）→ FAIL
- [ ] **Step 2:** 実装 → PASS
- [ ] **Step 3:** 手動確認：`SSC_TEST_SQL` の DB を対象に `dotnet run --project ShareSystemChecker.Batch` で起動し、BatchStatus にハートビートが入る
- [ ] **Step 4:** コミット・プッシュ

### Task 9: Web.Server（API・認証・切断・監視設定）

**Files:**
- Create/Modify: `ShareSystemChecker.Web.Server/Program.cs`、`Infrastructure/HostRedirectMiddleware.cs`（AlterViewCheck から流用）、`Infrastructure/DevUserAuthenticationHandler.cs`、`Sessions/SessionRow.cs`、`Sessions/SessionQuery.cs`、`Sessions/SessionGraph.cs`、`Sessions/KillGuard.cs`、`Sessions/KillService.cs`、`Monitoring/MonitorSetupService.cs`、`Monitoring/SqlPermissionMessage.cs`、`History/HistoryQuery.cs`、`Endpoints/ApiEndpoints.cs`、`web.config`、`appsettings.json`、`Properties/PublishProfiles/WebDeploy.pubxml`
- Test: `ShareSystemChecker.Tests/Web/SessionGraphTests.cs`、`KillGuardTests.cs`、`SqlPermissionMessageTests.cs`、`MonitorSetupIntegrationTests.cs`

**Interfaces:**
- Produces（Client が使う JSON はこの名前の camelCase）:
  ```csharp
  public sealed record SessionRow(int Spid, string? LoginName, string? HostName, string? ProgramName, DateTime LoginTime,
      string Status, DateTime? RequestStart, long? ElapsedMs, string? WaitType, string? WaitResource, int? BlockingSpid,
      int OpenTranCount, string? CurrentDb, bool HasWriteActivity, bool RequestsSchemaMod, string? SqlText)
  { public int BlockedCount { get; init; } public bool IsHeadBlocker { get; init; } public bool OverLongRunning { get; init; } }
  public static class SessionGraph { public static IReadOnlyList<SessionRow> Annotate(IReadOnlyList<SessionRow> rows, int longRunningMinutes); }
  public sealed record KillRequest(DateTime LoginTime, bool ConfirmWriter, string? Reason);
  public enum KillCheck { Ok, NotFound, Reused, SystemOrSelf, NotTargetDb, NeedsWriterConfirm }
  public static class KillGuard { public static KillCheck Check(int spid, KillRequest req, SessionRow? live, int ownSpid); }
  public sealed record MonitorStatus(int? ThresholdSeconds, bool SessionExists, bool SessionRunning, string? XeFilePath, DateTime? EnabledAtUtc, string? EnabledBy);
  public static class SqlPermissionMessage { public static string? FromSqlException(SqlException ex, string operation); }
  ```
- API（すべて認証必須。PathBase 下の相対 `api/...`）：
  - `GET api/status` → `{ user, batch: { heartbeatAtUtc, hostName, version, settings(JSON) , alive(bool: 2 分以内) }, monitor: MonitorStatus, openIncidents: [...] }`
  - `GET api/sessions` → `SessionRow[]`（Annotate 済み。対象 DB 判定は Global Constraints どおり）
  - `POST api/sessions/{spid}/kill` body `KillRequest` → `{ result: KillCheck, message }`。Ok 以外は 409、Ok なら KILL 実行、OperationLog（UserName=`HttpContext.User.Identity.Name`、Action=`Kill`）に成否とも記録
  - `POST api/monitor/enable` / `POST api/monitor/disable` → `MonitorStatus`、OperationLog に記録
  - `GET api/incidents?fromUtc&toUtc&kind` / `GET api/incidents/{id}`（BlockingEvent の XML と MailLog を含む）
  - `GET api/operations?fromUtc&toUtc`
- KillGuard 規則：live null→NotFound、`live.LoginTime != req.LoginTime`→Reused、`spid <= 50 || spid == ownSpid`→SystemOrSelf、対象 DB を使っていない→NotTargetDb（SessionQuery が対象 DB のセッションだけ返すので live null で表現してよい）、`(HasWriteActivity || RequestsSchemaMod) && !ConfirmWriter`→NeedsWriterConfirm
- MonitorSetupService.EnableAsync(user)：設計書 8.5 の手順。`sp_configure 'show advanced options'` の元の値を戻す。XE ファイルパス＝`SERVERPROPERTY('ErrorLogFileName')` のフォルダ＋`\ShareSystemChecker_Blocking.xel`。database_id は `DB_ID(@name)`。セッションが既にあれば作り直さない。DisableAsync：セッションを STOP・DROP、threshold を `OriginalThresholdSeconds` に戻す（XE ファイルと XeReadState は残す）
- SqlPermissionMessage：エラー番号 15247 / 297 / 300 / 6102 / 15151 等で「監視用ログインに {必要な権限} がありません（{操作}）」を返す。操作→権限：threshold 変更=ALTER SETTINGS、XE=ALTER ANY EVENT SESSION、一覧=VIEW SERVER STATE、KILL=ALTER ANY CONNECTION
- 認証：`AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate()`、FallbackPolicy=認証必須。`Development` かつ `Auth:DevUser` が設定されているときだけ `DevUserAuthenticationHandler`（その名前で認証済みにする。Mac での動作確認用）
- web.config：`<security><authentication><windowsAuthentication enabled="true"/><anonymousAuthentication enabled="false"/>`（IIS 側でロック解除が必要な旨を docs に書く）
- 発行プロファイル：`MSDeploy`、`MSDeployServiceURL=<IISサーバー名>`、`DeployIisAppPath=Default Web Site/ShareSystemChecker`、`AllowUntrustedCertificate=true`

- [ ] **Step 1:** テスト：
  - `Annotate_marks_head_blocker_and_counts`（54 が 60 を待たせ、60 が 61,62 を待たせる → 54 IsHeadBlocker、BlockedCount=3、60 は IsHeadBlocker=false）
  - `KillGuard_rejects_reused_spid`、`KillGuard_rejects_self_and_system`、`KillGuard_requires_confirm_for_writer`、`KillGuard_requires_confirm_for_schema_mod_requester`、`KillGuard_ok_for_reader`
  - `SqlPermissionMessage_maps_alter_settings_denied`（SqlException は `SqlExceptionFactory` テストヘルパーでリフレクション生成）
  - `MonitorSetup_enable_disable_roundtrip_restores_threshold`（統合：元の threshold=0 → enable で 10、XE 稼働 → 2 回目の enable でも 1 セッション → disable で 0・セッションなし）
- [ ] **Step 2:** FAIL → **Step 3:** 実装 → **Step 4:** PASS
- [ ] **Step 5:** `dotnet build` 警告なし → コミット・プッシュ

### Task 10: Web.Client（画面）

**Files:**
- Create: `ShareSystemChecker.Web.Client/src/{main.tsx,App.tsx,api.ts,types.ts,format.ts,styles.css}`、`src/pages/{DashboardPage,SessionsPage,IncidentsPage,OperationsPage,MonitorPage}.tsx`、`src/components/{KillDialog,SqlText,KindBadge}.tsx`、`vite.config.ts`（AlterViewCheck を流用、証明書名・ポート 52741 を変更）

**Interfaces:**
- Consumes: Task 9 の API と JSON（types.ts に同名で定義）
- API は相対パス `api/...`（`fetch('api/sessions')`）。PathBase 下で動くこと
- ルーターは使わずタブ切替（状態は `location.hash` に保持）
- セッション一覧：10 秒自動更新（一時停止ボタン）、head blocker は赤、Sch-M 待ちは「待たされている更新処理」バッジ、OverLongRunning は橙。対象 DB のセッションのみ
- KillDialog：spid・ログイン・ホスト・SQL を表示、理由入力。HasWriteActivity / RequestsSchemaMod のときは赤い警告と「書き込み中であることを理解して切断する」チェックが必須（ConfirmWriter=true）。409 の結果は message をそのまま表示
- 時刻は日本時間表示
- 文言はすべて日本語

- [ ] **Step 1:** 実装
- [ ] **Step 2:** `npm run build` 成功（tsc エラーなし）
- [ ] **Step 3:** 動作確認：`Auth:DevUser` を設定し、AppHost（または Server 単体）で起動してブラウザで 5 画面を確認。`SSC_TEST_SQL` の環境でブロッキングを起こし、一覧に head blocker が赤で出て、切断ダイアログ→切断→操作ログに記録されること
- [ ] **Step 4:** コミット・プッシュ

### Task 11: AppHost と発行確認

**Files:**
- Create/Modify: `ShareSystemChecker.Web.AppHost/{AppHost.cs,ShareSystemChecker.Web.AppHost.csproj,Properties/launchSettings.json,appsettings*.json}`

- [ ] **Step 1:** AppHost：Server（`ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=""` で SpaProxy 無効）、`AddViteApp("client", ...)` を https 52741 で、`AddProject<Projects.ShareSystemChecker_Batch>("batch")`。AlterViewCheck の AppHost と同じ書き方
- [ ] **Step 2:** `dotnet build ShareSystemChecker.slnx` 成功
- [ ] **Step 3:** `dotnet publish ShareSystemChecker.Web.Server -c Release -o /tmp/ssc-publish` → `/tmp/ssc-publish/wwwroot/index.html` が存在し、asset パスが相対（`./assets/`）。`web.config` に windowsAuthentication がある
- [ ] **Step 4:** `dotnet publish ShareSystemChecker.Batch -c Release -r win-x64 --self-contained false -o /tmp/ssc-batch` 成功
- [ ] **Step 5:** コミット・プッシュ

### Task 12: 手順書と最終確認

**Files:**
- Create: `docs/setup-guide.md`（DBA への GRANT 依頼文・`db/create-checker-db.sql` 実行・アプリプール／サービスを専用アカウントで動かす・IIS の Windows 認証有効化とロック解除・Web Deploy での発行・Batch のインストール・画面で［監視を有効化］・メール設定・自動切断を有効にする手順と注意）、`docs/operations.md`（画面の見方・切断の判断基準・アンインストール時は［監視を無効化］してから）
- Modify: `README.md`、`ShareSystemChecker.slnx`（docs を Solution Items に追加）

- [ ] **Step 1:** 手順書を書く
- [ ] **Step 2:** `dotnet test` 全件 PASS（`SSC_TEST_SQL` 設定時の統合テストも含む）、`npm run build` 成功
- [ ] **Step 3:** 通しの動作確認：テスト DB で「長い SELECT 中に DROP」を起こし、(1) 注意・警告（更新停止）のインシデントが 1 件ずつ記録される、(2) ローカル SMTP（`smtp4dev` 等のダミー。なければ `IMailSender` のログ出力実装で代替）にメールが届き、同一インシデントで 30 分以内に再送されない、(3) 画面から切断でき DROP が進む
- [ ] **Step 4:** コミット・プッシュ
