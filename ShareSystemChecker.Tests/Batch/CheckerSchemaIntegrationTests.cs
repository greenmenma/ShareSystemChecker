using Xunit;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Batch.Data;

namespace ShareSystemChecker.Tests.Batch;

public class CheckerSchemaIntegrationTests
{
    [Fact]
    public async Task EnsureAsync_creates_all_tables_and_is_idempotent()
    {
        var baseConn = Environment.GetEnvironmentVariable("SSC_TEST_SQL");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConn), "SSC_TEST_SQL が未設定のためスキップ");

        var dbName = "ssc_test_" + Guid.NewGuid().ToString("N");
        await using var master = new SqlConnection(baseConn);
        await master.OpenAsync(TestContext.Current.CancellationToken);
        await ExecAsync(master, $"CREATE DATABASE [{dbName}]");
        try
        {
            var builder = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = dbName };
            await using var conn = new SqlConnection(builder.ConnectionString);
            await conn.OpenAsync(TestContext.Current.CancellationToken);

            await CheckerSchema.EnsureAsync(conn, CancellationToken.None);
            await CheckerSchema.EnsureAsync(conn, CancellationToken.None);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = N'chk'";
            Assert.Equal(7, (int)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);

            // IncidentKey は終了していないものだけ一意
            cmd.CommandText = "SELECT COUNT(*) FROM sys.indexes WHERE name = N'UX_Incident_OpenKey' AND is_unique = 1 AND filter_definition IS NOT NULL";
            Assert.Equal(1, (int)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecAsync(master, $"ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]");
        }
    }

    private static async Task ExecAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
