using Xunit;

namespace ShareSystemChecker.Tests;

/// <summary>
/// サーバー全体の設定（blocked process threshold）や拡張イベントセッションを変更する統合テストの集まり。
/// 互いに設定を書き換えて結果を壊さないよう、並列実行しない。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ServerSettingsCollection
{
    public const string Name = "ServerSettings";
}
