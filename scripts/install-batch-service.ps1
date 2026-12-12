<#
.SYNOPSIS
  ShareSystemChecker.Batch を発行し、Windows サービスとして登録する。

.DESCRIPTION
  管理者権限の PowerShell で実行する。
  1. dotnet publish（win-x64、フレームワーク依存）
  2. sc.exe create（遅延自動開始）
  3. sc.exe failure（失敗時の再起動）
  appsettings.json の接続文字列・メール設定は、発行先で実値に書き換えてからサービスを開始する。

.PARAMETER PublishDir
  発行先フォルダ（例：D:\Apps\ShareSystemChecker.Batch）

.PARAMETER ServiceAccount
  サービスの実行アカウント（例：DOMAIN\svc-sharesystemchecker）。
  SQL Server 側で、この Windows アカウントに権限（docs\batch-install.md 参照）を付与しておく。

.PARAMETER Password
  アカウントのパスワード。省略するとプロンプトで入力する（gMSA の場合は不要）。

.EXAMPLE
  .\scripts\install-batch-service.ps1 -PublishDir D:\Apps\ShareSystemChecker.Batch -ServiceAccount 'CONTOSO\svc-ssc'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $ServiceAccount,
    [SecureString] $Password,
    [string] $ServiceName = 'ShareSystemChecker.Batch',
    [switch] $SkipPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'ShareSystemChecker.Batch\ShareSystemChecker.Batch.csproj'
$exe = Join-Path $PublishDir 'ShareSystemChecker.Batch.exe'

if (-not $SkipPublish) {
    Write-Host "発行中: $PublishDir"
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish に失敗しました' }
}
if (-not (Test-Path $exe)) { throw "実行ファイルが見つかりません: $exe" }

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    throw "サービス '$ServiceName' は既に登録されています。更新する場合は先に停止して発行物を上書きし、再開してください（docs\batch-install.md）。"
}

# gMSA（末尾が $）はパスワード不要
$isGmsa = $ServiceAccount.EndsWith('$')
$plain = $null
if (-not $isGmsa) {
    if (-not $Password) { $Password = Read-Host 'サービスアカウントのパスワード' -AsSecureString }
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

$createArgs = @('create', $ServiceName, "binPath=", "`"$exe`"", 'start=', 'delayed-auto', 'obj=', $ServiceAccount,
    'DisplayName=', 'ShareSystemChecker Batch')
if ($plain) { $createArgs += @('password=', $plain) }
& sc.exe @createArgs
if ($LASTEXITCODE -ne 0) { throw 'sc.exe create に失敗しました' }
$plain = $null

& sc.exe description $ServiceName 'SQL Server のブロッキング・長時間実行クエリを監視し、メール通知する'

# 失敗時：1 回目 1 分後、2 回目 1 分後、3 回目以降 5 分後に再起動。24 時間で失敗回数をリセット
& sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/300000
& sc.exe failureflag $ServiceName 1

Write-Host ''
Write-Host "登録しました: $ServiceName"
Write-Host "次の手順: $PublishDir\appsettings.json を実値に書き換え、サービスを開始してください。"
Write-Host "  Start-Service $ServiceName"
