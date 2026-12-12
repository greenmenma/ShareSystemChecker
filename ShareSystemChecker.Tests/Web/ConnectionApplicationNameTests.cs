using Microsoft.Data.SqlClient;
using ShareSystemChecker.Batch.Sql;
using ShareSystemChecker.Web.Server.Infrastructure;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

/// <summary>
/// 自分自身の接続を一覧・切断・長時間実行の検出の対象から外すため、Application Name は必ず
/// ShareSystemChecker.Web / ShareSystemChecker.Batch で上書きされる。
/// </summary>
public class ConnectionApplicationNameTests
{
    private const string Base = "Server=localhost;Database=x;Integrated Security=True";

    [Theory]
    [InlineData(Base)]
    [InlineData(Base + ";Application Name=OtherApp")]
    public void WebConnection_always_overrides_application_name(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(WebConnection.WithApplicationName(connectionString));
        Assert.Equal("ShareSystemChecker.Web", b.ApplicationName);
    }

    [Theory]
    [InlineData(Base)]
    [InlineData(Base + ";Application Name=OtherApp")]
    public void BatchConnection_always_overrides_application_name(string connectionString)
    {
        var b = new SqlConnectionStringBuilder(BatchConnection.WithApplicationName(connectionString));
        Assert.Equal("ShareSystemChecker.Batch", b.ApplicationName);
    }
}
