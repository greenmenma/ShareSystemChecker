# 初回セットアップ手順書

ShareSystemChecker を本番環境に配置する手順です。上から順に進めてください。
文中の `<…>` は環境に合わせて置き換えます（公開リポジトリのため、実際のサーバー名・ドメイン・メールアドレスは書いていません）。

| 置き換える値 | 例 | 内容 |
|---|---|---|
| `<SQLサーバー名>` | `sql01` | 監視対象の SQL Server（2022 以降） |
| `<監視対象DB名>` | `PublicData` | 監視する DB（1 サーバー 1 DB） |
| `<IISサーバー名>` | `web01` | Web と Batch を置く Windows サーバー（同じサーバー） |
| `<DOMAIN\監視用アカウント>` | `CORP\svc-ssc` | Web（アプリケーションプール）と Batch（サービス）の両方の実行アカウント |
| `<ドメイン>` | `example.local` | 画面の URL に付けるドメイン |

全体の流れ：

1. 監視用アカウントを用意する
2. DBA に専用 DB の作成と権限の付与を依頼する
3. IIS を準備する
4. Web を発行する
5. Batch をインストールする
6. 画面で［監視を有効化］する
7. メール通知を確認する
8. （必要な場合だけ）自動切断を有効にする

---

## 1. 監視用アカウントを用意する

- ドメインアカウント（または gMSA）を 1 つ用意します。パスワードの有効期限切れでサービスが止まらないよう、期限なしか gMSA を推奨します。
- このアカウントで IIS のアプリケーションプールと Batch サービスの両方を動かします。SQL Server へは Windows 統合認証で接続します。
- `<IISサーバー名>` で「サービスとしてログオン」の権利が必要です（Batch のインストール時に自動で付与されることが多いですが、グループポリシーで制限されている場合は付与を依頼してください）。

> SQL 認証を使う場合は、接続文字列を `User ID=…;Password=…` に変えるだけで動きます。その場合もログインへの権限付与（次章）は同じです。

## 2. DBA に専用 DB の作成と権限の付与を依頼する

`db/create-checker-db.sql` の `<DOMAIN\監視用アカウント>` を置き換えて、DBA（sysadmin）に 1 回だけ実行してもらいます。スクリプトは次を行います。

- 履歴用の専用 DB `ShareSystemChecker` を作成する（監視対象 DB とは別。テーブルは Batch が起動時に自動で作成します）
- 監視用アカウントのログインを作成し、専用 DB の `db_owner` にする
- サーバー権限を付与する

### 依頼文の例

> 件名：SQL Server 監視ツール（ShareSystemChecker）用の権限付与のお願い
>
> 公開 DB の更新（DDL）を止めているブロッキングや長時間の参照を検出し、管理者に通知するツールを導入します。
> つきましては、`<SQLサーバー名>` で添付のスクリプト（create-checker-db.sql）の実行をお願いします。
>
> - 専用 DB `ShareSystemChecker` の作成（履歴の保存用。容量は小さく、180 日より古い行は自動で削除します）
> - ログイン `<DOMAIN\監視用アカウント>` の作成と、次のサーバー権限の付与
>
> | 権限 | 用途 |
> |---|---|
> | `ALTER SETTINGS` | `blocked process threshold` の変更（画面の［監視を有効化］［監視を無効化］のときだけ） |
> | `ALTER ANY EVENT SESSION` | 拡張イベント `ShareSystemChecker_Blocking` の作成・開始・停止・削除 |
> | `VIEW SERVER STATE` | セッション一覧（DMV）と拡張イベントのファイルの読み取り |
> | `ALTER ANY CONNECTION` | 管理者が画面から指示したセッションの切断（KILL） |
>
> サーバー全体の設定として変更するのは `blocked process threshold`（既定 0 → 10 秒）のみです。
> 変更前の値は記録しており、画面の［監視を無効化］で元に戻します。
> 拡張イベントのファイルは SQL Server のエラーログと同じフォルダーに作成します（最大 5 MB × 4 ファイル）。

権限が足りないと、画面に「監視用ログインに ○○ がありません（操作名）」と表示されます。

## 3. IIS を準備する（`<IISサーバー名>` で 1 回だけ）

1. **役割と機能**：IIS の「Windows 認証」（`Web-Windows-Auth`）と「管理サービス」（`Web-Mgmt-Service`。Web Deploy を使う場合）を追加します。

   ```powershell
   Install-WindowsFeature Web-Windows-Auth, Web-Mgmt-Service
   ```

2. **ランタイム**：「ASP.NET Core 10.0 Hosting Bundle」をインストールします（Batch 用の .NET ランタイムも含まれます）。インストール後に `iisreset` を実行します。
3. **Web Deploy**：「Web Deploy 4.0」をインストールし、管理サービス（WMSvc）を開始します。発行に使うアカウントに、サイトへの発行権限（IIS マネージャーの［IIS マネージャーのアクセス許可］）を付与します。
4. **認証の設定のロック解除**：web.config で Windows 認証の有効化・匿名認証の無効化を指定しているため、ロックを解除します。

   ```bat
   %windir%\system32\inetsrv\appcmd.exe unlock config -section:system.webServer/security/authentication/windowsAuthentication
   %windir%\system32\inetsrv\appcmd.exe unlock config -section:system.webServer/security/authentication/anonymousAuthentication
   ```

   解除しないと、画面を開いたときに 500.19（構成セクションがロックされている）になります。

5. **アプリケーションプール**：`ShareSystemChecker` という名前で作成します。
   - .NET CLR バージョン：マネージド コードなし
   - ID：`<DOMAIN\監視用アカウント>`（［詳細設定］→［ID］→［カスタム アカウント］）
6. **アプリケーション**：Default Web Site の下にアプリケーション `ShareSystemChecker` を作成し、上のアプリケーションプールを割り当てます（物理パスは例：`D:\Web\ShareSystemChecker`）。監視用アカウントに物理パスの読み取り権限を付与します。
7. **HTTPS**：Default Web Site に HTTPS のバインド（証明書）があることを確認します。このアプリは HTTP でのアクセスを HTTPS にリダイレクトします。
8. **Kerberos を使う場合（任意）**：アプリケーションプールをドメインアカウントで動かしているため、Kerberos 認証にするには SPN の登録が必要です（DBA ではなくドメイン管理者の作業）。登録しなくても NTLM で認証できます。

   ```bat
   setspn -S HTTP/<IISサーバー名> <DOMAIN\監視用アカウント>
   setspn -S HTTP/<IISサーバー名>.<ドメイン> <DOMAIN\監視用アカウント>
   ```

   SPN を登録した場合は、IIS の Windows 認証の［詳細設定］で「カーネル モード認証」を有効のまま `useAppPoolCredentials="true"` を設定します。

## 4. Web を発行する

### 4.1 発行プロファイル

`ShareSystemChecker.Web.Server/Properties/PublishProfiles/WebDeploy.pubxml` の `<IISサーバー名>` を実際のサーバー名に置き換えます（コミットしないでください。ローカルの変更のままにするか、別名のプロファイルにコピーします）。

Visual Studio で `ShareSystemChecker.Web.Server` を右クリック →［発行］→ プロファイル `WebDeploy` →［発行］。
初回はユーザー名・パスワードを聞かれます（`.pubxml.user` に保存され、コミットされません）。
発行すると React の画面も自動でビルドされ、`wwwroot` に配置されます。

> Web Deploy を使わない場合は、`dotnet publish ShareSystemChecker.Web.Server -c Release -o <出力先>` の出力をアプリケーションの物理パスにコピーします。

### 4.2 appsettings.json（発行先）

発行先の `appsettings.json` を実際の値に書き換えます。2 回目以降の発行で上書きされないよう、`appsettings.Production.json` を発行先に作って実値を書く方法を推奨します（`appsettings.json` より優先されます）。

```json
{
  "ConnectionStrings": {
    "MonitoredDb": "Server=<SQLサーバー名>;Database=<監視対象DB名>;Integrated Security=True;TrustServerCertificate=True",
    "CheckerDb": "Server=<SQLサーバー名>;Database=ShareSystemChecker;Integrated Security=True;TrustServerCertificate=True"
  },
  "Monitor": {
    "DatabaseName": "<監視対象DB名>",
    "BlockedProcessThresholdSeconds": 10,
    "LongRunningMinutes": 10
  },
  "HostRedirect": {
    "Enabled": true,
    "DefaultDomain": "<ドメイン>",
    "HttpsPort": 443
  }
}
```

| キー | 内容 |
|---|---|
| `ConnectionStrings:MonitoredDb` | 監視対象 SQL Server（セッション一覧・切断・監視の有効化） |
| `ConnectionStrings:CheckerDb` | 専用 DB（履歴・操作ログ・Batch の状態） |
| `Monitor:DatabaseName` | 監視対象 DB 名。Batch と同じ値にする |
| `Monitor:BlockedProcessThresholdSeconds` | ［監視を有効化］で設定する `blocked process threshold`（秒） |
| `Monitor:LongRunningMinutes` | セッション一覧で「長時間実行」として強調する分数。Batch と同じ値を推奨 |
| `HostRedirect:DefaultDomain` | `https://<IISサーバー名>/…` のようにホスト名だけでアクセスされたとき、`https://<IISサーバー名>.<ドメイン>/…` にリダイレクトする |

### 4.3 確認

ブラウザーで `https://<IISサーバー名>.<ドメイン>/ShareSystemChecker/` を開き、右上に自分のユーザー名が出ることを確認します。

- ユーザー名入力のダイアログが出る場合：ブラウザーの「ローカル イントラネット」ゾーンにサイトを追加すると、自動でログインします。
- 「Batch がまだ起動していません（専用 DB に chk のテーブルがありません）」と出る場合：次章で Batch を起動すれば解消します。

## 5. Batch をインストールする

[Batch のインストール手順](batch-install.md) に従います。要点：

1. 管理者の PowerShell で `.\scripts\install-batch-service.ps1 -PublishDir <発行先> -ServiceAccount '<DOMAIN\監視用アカウント>'`
2. 発行先の `appsettings.json` に、Web と同じ接続文字列・`Monitor:DatabaseName`、メール設定（次々章）を書く
3. `Start-Service ShareSystemChecker.Batch`
4. 画面のダッシュボードで Batch が「稼働中」になることを確認する（初回は専用 DB のテーブルを自動作成します）

## 6. 画面で［監視を有効化］する

画面の［監視設定］→［監視を有効化］を押します。次の処理を行います（何度押しても同じ結果になります）。

1. 現在の `blocked process threshold` を専用 DB に記録する
2. `show advanced options` を一時的に 1 にして、`blocked process threshold` を 10 秒に設定し、`show advanced options` を元に戻す
3. 拡張イベント `ShareSystemChecker_Blocking`（`blocked_process_report`、SQL Server の再起動後も自動で開始）を作成・開始する

ダッシュボードの「ブロッキング監視」が「有効」になれば完了です。
権限が足りない場合は、足りない権限名が表示されます（2 章の依頼を確認してください）。

> 長時間実行の検出は［監視を有効化］とは関係なく、Batch が起動していれば動きます。

## 7. メール通知を確認する

Batch の `appsettings.json` の `Mail` を設定します。

```json
"Mail": {
  "Host": "<SMTPサーバー名>",
  "Port": 25,
  "UseStartTls": false,
  "UserName": "",
  "Password": "",
  "From": "sharesystemchecker@<ドメイン>",
  "To": [ "<管理者のメールアドレス>" ],
  "SuppressMinutes": 30,
  "NotifyKinds": [ "LongRunning", "Blocking", "UpdateBlocked" ],
  "ScreenUrl": "https://<IISサーバー名>.<ドメイン>/ShareSystemChecker/"
}
```

- `NotifyKinds`：通知する区分（`LongRunning`＝注意（長時間実行）、`Blocking`＝警告、`UpdateBlocked`＝警告（更新停止））。例えば注意を通知しない場合は `LongRunning` を外します。
- `SuppressMinutes`：同じインシデントを再送しない時間（分）。過ぎても続いていれば「継続中」として再送します。
- 認証が必要な SMTP の場合だけ `UserName`・`Password` を設定します。パスワードはファイルに書かず、サービスの環境変数 `Mail__Password` で渡すこともできます。
- 送信に失敗しても検出・記録は止まりません。失敗は検出履歴の詳細の「通知の送信履歴」と Batch のログに残り、次の周期で再送します。

変更後は `Restart-Service ShareSystemChecker.Batch` で反映します。設定値は画面の［監視設定］の「Batch の設定」で確認できます（パスワードは表示されません）。

### 動作確認（任意・業務時間外に）

監視対象 DB にテスト用テーブルを作り、2 つの接続で次を実行すると「警告（更新停止）」のインシデントとメールが発生します。確認後は画面から 1 つ目の接続（ブロック元）を切断し、テスト用テーブルを削除してください。

```sql
-- 接続 1：長い参照（ロックを保持し続ける）
BEGIN TRAN; SELECT COUNT(*) FROM dbo.SscTest WITH (HOLDLOCK, TABLOCK); WAITFOR DELAY '00:05:00'; COMMIT;
-- 接続 2：DROP（Sch-M を待つ）
DROP TABLE dbo.SscTest;
```

## 8. （必要な場合だけ）自動切断を有効にする

既定では無効です。有効にすると、Batch が次の条件をすべて満たすセッションを自動で切断します。

- 区分が「警告（更新停止）」で、Sch-M 待ち（DROP・ALTER・TRUNCATE など）が `AutoKill:MinBlockedSeconds`（既定 60 秒）以上続いている
- 切断するのはブロックの起点（head blocker）で、かつ **読み取りだけ** のセッション（書き込みトランザクションや X/IX/U ロックを持たない）
- ログインが `AutoKill:ExcludeLogins` に含まれない
- 切断の直前に、今もそのセッションが更新を止めていること、spid が再利用されていないことを DMV で確認できた

```json
"AutoKill": {
  "Enabled": true,
  "MinBlockedSeconds": 60,
  "ExcludeLogins": [ "<切断してはいけないログイン>" ]
}
```

注意：

- 切断されたクライアントにはエラーが返ります。利用者（参照側のシステム・担当者）に、更新を止める参照は自動で切断される運用になることを事前に周知してください。
- 定期バッチなど、切断されると困る参照のログインは `ExcludeLogins` に入れてください。
- まずは無効のまま運用し、検出履歴で「どのログイン・どの SQL が更新を止めているか」を把握してから有効にすることを推奨します。
- 自動切断は操作ログに操作者「Batch(自動)」で記録され、メールでも通知されます。

---

## アンインストール

**必ず先に画面の［監視を無効化］を押してください。** 拡張イベントのセッションが削除され、`blocked process threshold` が有効化前の値に戻ります。
押さずに削除すると、SQL Server に拡張イベントのセッションと変更した閾値が残ります（その場合は DBA に `DROP EVENT SESSION [ShareSystemChecker_Blocking] ON SERVER;` と閾値の戻しを依頼してください）。

1. 画面で［監視を無効化］
2. `Stop-Service ShareSystemChecker.Batch` → `sc.exe delete ShareSystemChecker.Batch`
3. IIS のアプリケーション `ShareSystemChecker` とアプリケーションプールを削除
4. （不要なら）DBA に専用 DB `ShareSystemChecker` の削除、ログインと権限の削除を依頼
5. （不要なら）SQL Server のエラーログのフォルダーにある `ShareSystemChecker_Blocking*.xel` を削除
