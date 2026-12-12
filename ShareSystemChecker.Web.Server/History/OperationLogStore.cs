using System.Data;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Web.Server.Infrastructure;

namespace ShareSystemChecker.Web.Server.History;

/// <summary>chk.OperationLog に書く 1 行。Action は Kill / Enable / Disable。</summary>
public sealed record OperationLogEntry(string UserName, string Action, int? Spid, string? TargetLogin, string? TargetHost,
    string? TargetSql, string? Reason, bool Succeeded, string? Detail);

/// <summary>操作ログ（chk.OperationLog）の書き込み。</summary>
public sealed class OperationLogStore(string checkerConnectionString)
{
    private readonly string _connectionString = WebConnection.WithApplicationName(checkerConnectionString);

    public async Task WriteAsync(OperationLogEntry e, CancellationToken ct)
    {
        try
        {
            await using var conn = await WebConnection.OpenAsync(_connectionString, ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT chk.OperationLog (AtUtc, UserName, Action, Spid, TargetLogin, TargetHost, TargetSql, Reason, Succeeded, Detail)
                VALUES (SYSUTCDATETIME(), @UserName, @Action, @Spid, @TargetLogin, @TargetHost, @TargetSql, @Reason, @Succeeded, @Detail);
                """;
            cmd.Parameters.Add("@UserName", SqlDbType.NVarChar, 256).Value = Truncate(e.UserName, 256);
            cmd.Parameters.Add("@Action", SqlDbType.NVarChar, 50).Value = e.Action;
            cmd.Parameters.Add("@Spid", SqlDbType.Int).Value = WebConnection.Db(e.Spid);
            cmd.Parameters.Add("@TargetLogin", SqlDbType.NVarChar, 256).Value = WebConnection.Db(Truncate(e.TargetLogin, 256));
            cmd.Parameters.Add("@TargetHost", SqlDbType.NVarChar, 256).Value = WebConnection.Db(Truncate(e.TargetHost, 256));
            cmd.Parameters.Add("@TargetSql", SqlDbType.NVarChar, -1).Value = WebConnection.Db(e.TargetSql);
            cmd.Parameters.Add("@Reason", SqlDbType.NVarChar, 1000).Value = WebConnection.Db(Truncate(e.Reason, 1000));
            cmd.Parameters.Add("@Succeeded", SqlDbType.Bit).Value = e.Succeeded;
            cmd.Parameters.Add("@Detail", SqlDbType.NVarChar, -1).Value = WebConnection.Db(e.Detail);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException ex) when (ex.Number == CheckerNotReadyException.InvalidObjectName)
        {
            throw new CheckerNotReadyException(ex);
        }
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
