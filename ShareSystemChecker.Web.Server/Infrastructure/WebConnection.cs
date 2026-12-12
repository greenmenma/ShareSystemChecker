using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Web.Server.Infrastructure;

/// <summary>
/// Web の SQL 接続の補助。Application Name は必ず ShareSystemChecker.Web で上書きする
/// （セッション一覧・切断・Batch の長時間実行の検出は program_name LIKE 'ShareSystemChecker%' を除外するため、
/// 接続文字列に別の Application Name が書かれていても、自分自身の接続が対象に入らないようにする）。
/// </summary>
public static class WebConnection
{
    public const string ApplicationName = "ShareSystemChecker.Web";

    /// <summary>接続文字列の Application Name を ShareSystemChecker.Web にする（既存の値は上書き）。</summary>
    public static string WithApplicationName(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString) { ApplicationName = ApplicationName }.ConnectionString;

    public static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        var conn = new SqlConnection(connectionString);
        try
        {
            await conn.OpenAsync(ct);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    internal static DateTime? AsUtc(object v) =>
        v is DBNull ? null : DateTime.SpecifyKind((DateTime)v, DateTimeKind.Utc);

    internal static DateTime? AsLocal(object v) => v is DBNull ? null : (DateTime)v;

    internal static string? AsString(object v) => v is DBNull ? null : (string)v;

    internal static object Db(object? v) => v ?? DBNull.Value;
}

/// <summary>専用 DB のテーブルがまだ無い（Batch が一度も起動していない）。</summary>
public sealed class CheckerNotReadyException(Exception inner)
    : Exception("Batch がまだ起動していません（専用 DB に chk のテーブルがありません）。Batch サービスを起動してから、もう一度お試しください。", inner)
{
    /// <summary>テーブルが無いことを表すエラー番号（208：オブジェクト名が無効）。catch の when 句で使う。</summary>
    public const int InvalidObjectName = 208;
}

/// <summary>監視対象 DB（Monitor:DatabaseName）が未設定、または SQL Server 上に見つからない（API は 503）。</summary>
public sealed class TargetDbNotFoundException(string? databaseName)
    : Exception($"監視対象 DB（{(string.IsNullOrWhiteSpace(databaseName) ? "未設定" : databaseName)}）が見つかりません。appsettings.json の Monitor:DatabaseName と接続先を確認してください。")
{
    /// <summary>DB 名が空なら例外を投げる。</summary>
    public static void ThrowIfEmpty(string? databaseName)
    {
        if (string.IsNullOrWhiteSpace(databaseName)) throw new TargetDbNotFoundException(databaseName);
    }
}

/// <summary>画面にそのまま表示できる説明つきの失敗（監視設定の権限不足など）。</summary>
public sealed class UserFacingException(string message, Exception? inner = null) : Exception(message, inner);
