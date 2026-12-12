using ShareSystemChecker.Web.Server.Monitoring;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

public class SqlPermissionMessageTests
{
    [Fact]
    public void SqlPermissionMessage_maps_alter_settings_denied()
    {
        // 15247：sp_configure / RECONFIGURE の権限なし
        var ex = SqlExceptionFactory.Create(15247);

        var msg = SqlPermissionMessage.FromSqlException(ex, SqlPermissionMessage.ThresholdChange);

        Assert.NotNull(msg);
        Assert.Contains("監視用ログインに ALTER SETTINGS がありません", msg);
        Assert.Contains(SqlPermissionMessage.ThresholdChange, msg);
    }

    [Theory]
    [InlineData(6102, SqlPermissionMessage.Kill, "ALTER ANY CONNECTION")]
    [InlineData(300, SqlPermissionMessage.SessionList, "VIEW SERVER STATE")]
    [InlineData(15151, SqlPermissionMessage.EventSession, "ALTER ANY EVENT SESSION")]
    [InlineData(297, SqlPermissionMessage.EventSession, "ALTER ANY EVENT SESSION")]
    public void SqlPermissionMessage_maps_operation_to_permission(int number, string operation, string permission)
    {
        var msg = SqlPermissionMessage.FromSqlException(SqlExceptionFactory.Create(number), operation);
        Assert.NotNull(msg);
        Assert.Contains(permission, msg);
    }

    [Fact]
    public void SqlPermissionMessage_returns_null_for_other_errors()
    {
        // 1205：デッドロック（権限とは関係ない）
        Assert.Null(SqlPermissionMessage.FromSqlException(SqlExceptionFactory.Create(1205), SqlPermissionMessage.Kill));
    }
}
