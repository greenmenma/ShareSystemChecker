using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Web.Server.Infrastructure;

/// <summary>
/// Web の SQL 接続の補助。Application Name が無ければ ShareSystemChecker.Web を付ける
/// （Batch の長時間実行の検出は program_name LIKE 'ShareSystemChecker%' を除外するため、Web 自身の接続は検出されない）。
/// </summary>
public static class WebConnection
{
    public const string ApplicationName = "ShareSystemChecker.Web";

    /// <summary>接続文字列に Application Name が明示されていなければ ShareSystemChecker.Web を付ける。</summary>
    public static string WithApplicationName(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(connectionString);
        if (!b.ShouldSerialize("Application Name")) b.ApplicationName = ApplicationName;
        return b.ConnectionString;
    }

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

/// <summary>画面にそのまま表示できる説明つきの失敗（監視設定の権限不足など）。</summary>
public sealed class UserFacingException(string message, Exception? inner = null) : Exception(message, inner);
