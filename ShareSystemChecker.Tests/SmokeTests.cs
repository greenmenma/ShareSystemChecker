using ShareSystemChecker.Web.Server.Infrastructure;
using Xunit;

namespace ShareSystemChecker.Tests;

/// <summary>プロジェクト参照とテスト実行基盤の疎通確認</summary>
public class SmokeTests
{
    [Fact]
    public void HostRedirectOptions_既定値は有効で443番()
    {
        var options = new HostRedirectOptions();
        Assert.True(options.Enabled);
        Assert.Equal(443, options.HttpsPort);
    }
}
