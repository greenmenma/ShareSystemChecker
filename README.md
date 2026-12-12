# ShareSystemChecker

データ公開用 SQL Server で、**更新を止めているブロッキング**や**長時間の参照**を検出して管理者にメールで通知し、
画面のセッション一覧から**切断（KILL）**できるようにする監視アプリです。

## 構成

| プロジェクト | 内容 |
| --- | --- |
| `ShareSystemChecker.Web.Client` | React + TypeScript + Vite（esproj） |
| `ShareSystemChecker.Web.Server` | ASP.NET Core (.NET 10)。API・セッション一覧・手動切断 |
| `ShareSystemChecker.Web.AppHost` | .NET Aspire AppHost（デバッグ専用・発行対象外） |
| `ShareSystemChecker.Batch` | Worker Service。検出・メール通知・履歴記録（Windows サービスとして稼働） |
| `ShareSystemChecker.Tests` | xunit.v3 のテスト |

- ソリューション：`ShareSystemChecker.slnx`（Visual Studio 2022 17.13 以降 / Visual Studio 2026）
- HTTPS のみで動作します（HTTP は HTTPS にリダイレクト、本番では HSTS）。
- ホスト名だけでアクセスされた場合は、設定したドメイン（`HostRedirect:DefaultDomain`）を付与した URL にリダイレクトします。
- Web は IIS の Default Web Site 配下のサブフォルダ（仮想アプリケーション）で動作します（画面・API とも相対パス）。

## ビルド

```bash
dotnet build ShareSystemChecker.slnx
cd ShareSystemChecker.Web.Client && npm install && npm run build
dotnet test
```

発行：`dotnet publish ShareSystemChecker.Web.Server -c Release -o <出力先>` → `<出力先>/wwwroot` に React が出力されます。

## デバッグ

- `ShareSystemChecker.Web.AppHost` を F5：Server・Client（Vite）・Batch を Aspire から同時起動
- `ShareSystemChecker.Web.Server` 単体を F5：SpaProxy が Vite を起動

## ドキュメント

- 設計書：[docs/superpowers/specs/2026-12-11-sharesystemchecker-design.md](docs/superpowers/specs/2026-12-11-sharesystemchecker-design.md)
- 実装計画：[docs/superpowers/plans/2026-12-11-sharesystemchecker.md](docs/superpowers/plans/2026-12-11-sharesystemchecker.md)
- 初回セットアップ手順書（DBA への権限付与の依頼・IIS・発行・Batch・監視の有効化・メール・自動切断）：[docs/setup-guide.md](docs/setup-guide.md)
- 運用ガイド（画面の見方・切断の判断基準）：[docs/operations.md](docs/operations.md)
- Batch のインストール：[docs/batch-install.md](docs/batch-install.md)
