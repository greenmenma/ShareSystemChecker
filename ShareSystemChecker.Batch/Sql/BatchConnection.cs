using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Batch.Sql;

/// <summary>Batch の接続を開く補助。Application Name を付けて、監視クエリから自分自身を除外できるようにする。</summary>
public static class BatchConnection
{
    public const string ApplicationName = "ShareSystemChecker.Batch";

    /// <summary>接続文字列に Application Name=ShareSystemChecker.Batch を付ける。</summary>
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
