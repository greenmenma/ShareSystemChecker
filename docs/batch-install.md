# Batch のインストール手順（Windows サービス）

ShareSystemChecker.Batch は、拡張イベント（blocked_process_report）と DMV を定期的に読み、
ブロッキング・長時間実行クエリを専用 DB に記録してメール通知する Windows サービスです。

## 前提

- .NET 10 ランタイム（ASP.NET Core ランタイムは不要。`Microsoft.NETCore.App` があればよい）
- サービス実行アカウント（ドメインアカウントまたは gMSA）
- 専用 DB（`db/create-checker-db.sql` で作成）と、監視対象 SQL Server への権限（DBA への GRANT 依頼は設計書 4 章を参照）

## 手順

1. 管理者権限の PowerShell で、リポジトリのルートから実行する。

   ```powershell
   .\scripts\install-batch-service.ps1 -PublishDir D:\Apps\ShareSystemChecker.Batch -ServiceAccount 'DOMAIN\svc-sharesystemchecker'
   ```

   発行（`dotnet publish -c Release -r win-x64 --self-contained false`）、サービス登録
   （`sc.exe create ... start= delayed-auto`）、失敗時の再起動設定（`sc.exe failure`）まで行います。
   すでに発行済みなら `-SkipPublish` を付けます。

2. 発行先の `appsettings.json` を実値に書き換える（下の「設定」参照）。
3. サービスを開始する：`Start-Service ShareSystemChecker.Batch`
4. 専用 DB の `chk.BatchStatus` にハートビート（`HeartbeatAtUtc`）が入ることを確認する。
   Web の画面で［監視を有効化］するまで、Batch は何も検出しません（長時間実行の検出も含め、ハートビートのみ動きます）。

## 設定（appsettings.json）

| キー | 既定 | 内容 |
|---|---|---|
| `ConnectionStrings:MonitoredDb` | （要設定） | 監視対象 SQL Server への接続（拡張イベント・DMV・KILL に使う） |
| `ConnectionStrings:CheckerDb` | （要設定） | 専用 DB への接続 |
| `Monitor:DatabaseName` | （要設定） | 監視対象 DB 名（1 サーバー 1 DB） |
| `Monitor:XePollSeconds` | 15 | 拡張イベントファイルを読む周期（秒） |
| `Monitor:LongRunningPollSeconds` | 60 | DMV で長時間実行を探す周期（秒） |
| `Monitor:LongRunningMinutes` | 10 | 長時間実行とみなす分数 |
| `Monitor:IncidentCloseMinutes` | 5 | 見えなくなってからインシデントを終了するまでの分数 |
| `Monitor:BlockedProcessThresholdSeconds` | 10 | ブロッキング検出の閾値（Web が有効化時に設定する値。Batch は表示用） |
| `Mail:*` | プレースホルダー | SMTP・宛先・抑止分（`SuppressMinutes`=30）・通知する区分（`NotifyKinds`）・画面 URL |
| `AutoKill:Enabled` | false | 自動切断。既定は無効 |
| `AutoKill:MinBlockedSeconds` | 60 | 自動切断の対象にする待ち時間（秒） |
| `AutoKill:ExcludeLogins` | なし | 自動切断しないログイン名 |
| `Retention:Days` | 180 | 履歴の保持日数（1 日 1 回削除） |

- `Mail:Password` は空でコミットしてあります。認証が必要な場合のみ、発行先で設定してください。
- 環境変数でも上書きできます（例：`Mail__Password`、`ConnectionStrings__CheckerDb`）。
- 起動時に Batch が専用 DB のスキーマ（`chk.*`）を自動で作成・更新します（Web は行いません）。
  失敗した場合はログを出して 1 分後に再試行し、サービスは落ちません。

## ログ

- Windows イベントログ（ソース `ShareSystemChecker.Batch`、アプリケーションログ）に出力します。
  既定では警告以上のみがイベントログに出るため、情報レベルも見たい場合は `appsettings.json` に
  `"Logging": { "EventLog": { "LogLevel": { "Default": "Information" } } }` を追加してください。
- 開発時（コンソール実行）はコンソールに出力します。

## 更新・削除

- 更新：`Stop-Service ShareSystemChecker.Batch` → 発行物を上書き（`appsettings.json` は残す）→ `Start-Service`
- 削除：`Stop-Service ShareSystemChecker.Batch` → `sc.exe delete ShareSystemChecker.Batch`

## 開発時の起動

```
dotnet run --project ShareSystemChecker.Batch
```

接続文字列は環境変数（`ConnectionStrings__CheckerDb` など）か `appsettings.Development.json` で指定します。
