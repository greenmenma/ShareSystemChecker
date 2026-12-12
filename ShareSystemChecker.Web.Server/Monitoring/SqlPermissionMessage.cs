using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Web.Server.Monitoring;

/// <summary>権限不足の SqlException を「どの権限が足りないか」が分かる日本語に変換する。</summary>
public static class SqlPermissionMessage
{
    // 操作名（画面に表示する）。FromSqlException の operation に渡す
    public const string ThresholdChange = "blocked process threshold の変更";
    public const string EventSession = "拡張イベントのセッションの作成・開始・停止・削除";
    public const string SessionList = "セッション一覧の取得";
    public const string Kill = "セッションの切断（KILL）";

    private static readonly Dictionary<string, string> PermissionByOperation = new()
    {
        [ThresholdChange] = "ALTER SETTINGS",
        [EventSession] = "ALTER ANY EVENT SESSION",
        [SessionList] = "VIEW SERVER STATE",
        [Kill] = "ALTER ANY CONNECTION",
    };

    // 権限不足を表すエラー番号
    // 229/262：オブジェクト・文の権限なし、297：操作の権限なし、300：VIEW SERVER STATE 等の権限なし、
    // 6102：KILL の権限なし、15151：オブジェクトがない、または権限なし、15247：sp_configure 等の権限なし
    private static readonly HashSet<int> PermissionErrors = [229, 262, 297, 300, 6102, 15151, 15247];

    /// <summary>権限不足のエラーなら説明文、それ以外は null。</summary>
    public static string? FromSqlException(SqlException ex, string operation)
    {
        var isPermission = ex.Errors.Cast<SqlError>().Any(e => PermissionErrors.Contains(e.Number))
            || PermissionErrors.Contains(ex.Number);
        if (!isPermission) return null;

        if (!PermissionByOperation.TryGetValue(operation, out var permission))
            return $"監視用ログインに必要な権限がありません（{operation}）。DBA に権限の付与を依頼してください。";
        return $"監視用ログインに {permission} がありません（{operation}）。DBA に GRANT {permission} の付与を依頼してください。";
    }
}
