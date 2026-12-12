using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ShareSystemChecker.Batch;
using ShareSystemChecker.Batch.AutoKill;
using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using ShareSystemChecker.Batch.Options;
using ShareSystemChecker.Batch.Workers;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class BatchHostTests
{
    private static IHost BuildHost()
    {
        var builder = BatchHost.CreateBuilder([]);
        // 接続文字列はホストを組み立てるだけなので実在しなくてよい（接続しない）
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MonitoredDb"] = "Server=localhost,1;Database=x;User Id=u;Password=p;TrustServerCertificate=True",
            ["ConnectionStrings:CheckerDb"] = "Server=localhost,1;Database=y;User Id=u;Password=p;TrustServerCertificate=True",
        });
        return builder.Build();
    }

    [Fact]
    public void Host_builds_with_default_settings()
    {
        using var host = BuildHost();
        var sp = host.Services;

        var m = sp.GetRequiredService<IOptions<MonitorOptions>>().Value;
        Assert.Equal(15, m.XePollSeconds);
        Assert.Equal(60, m.LongRunningPollSeconds);
        Assert.Equal(10, m.LongRunningMinutes);
        Assert.Equal(5, m.IncidentCloseMinutes);
        Assert.Equal(10, m.BlockedProcessThresholdSeconds);

        Assert.Equal(30, sp.GetRequiredService<IOptions<MailOptions>>().Value.SuppressMinutes);

        var k = sp.GetRequiredService<IOptions<AutoKillOptions>>().Value;
        Assert.False(k.Enabled);
        Assert.Equal(60, k.MinBlockedSeconds);

        Assert.Equal(180, sp.GetRequiredService<IOptions<RetentionOptions>>().Value.Days);

        // ワーカーが依存関係を解決して生成できる
        var workers = sp.GetServices<IHostedService>().ToList();
        Assert.Contains(workers, w => w is BlockingWorker);
        Assert.Contains(workers, w => w is LongRunningWorker);
        Assert.Contains(workers, w => w is HousekeepingWorker);
    }

    [Fact]
    public void Heartbeat_settings_json_excludes_secrets_and_uses_camelCase()
    {
        var mail = new MailOptions { Host = "smtp.example.local", UserName = "u", Password = "secret-pw", From = "a@example.local", To = ["b@example.local"] };
        var json = HeartbeatSettings.ToJson(new MonitorOptions { DatabaseName = "データ公開" }, mail, new AutoKillOptions { Enabled = true });

        Assert.DoesNotContain("secret-pw", json);
        Assert.DoesNotContain("assword", json);
        Assert.DoesNotContain("userName", json);
        Assert.Contains("データ公開", json); // 日本語はエスケープしない

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(15, doc.RootElement.GetProperty("monitor").GetProperty("xePollSeconds").GetInt32());
        Assert.Equal("smtp.example.local", doc.RootElement.GetProperty("mail").GetProperty("host").GetString());
        Assert.True(doc.RootElement.GetProperty("autoKill").GetProperty("enabled").GetBoolean());
    }

    private static BlockedProcessReport Report(DateTime t, int dbId) =>
        new(t, dbId, 1, new ProcessInfo(60, null, null, null, null, null, null, null, 0, null, dbId),
            new ProcessInfo(55, null, null, null, null, null, null, null, 0, null, dbId), "<x/>");

    [Fact]
    public void SelectNew_skips_other_databases_and_already_processed_events()
    {
        var t0 = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
        var reports = new[] { Report(t0, 5), Report(t0.AddSeconds(10), 5), Report(t0.AddSeconds(20), 5), Report(t0.AddSeconds(30), 9) };

        var all = BlockingReportFilter.SelectNew(reports, 5, null);
        Assert.Equal(3, all.Count);

        var fresh = BlockingReportFilter.SelectNew(reports, 5, t0.AddSeconds(10));
        Assert.Single(fresh);
        Assert.Equal(t0.AddSeconds(20), fresh[0].EventTimeUtc);
    }

    [Fact]
    public void NotifyKinds_config_replaces_default()
    {
        IncidentKind[] Bind(Dictionary<string, string?> d)
        {
            var o = new MailOptions();
            new ConfigurationBuilder().AddInMemoryCollection(d).Build().Bind(o);
            return o.EffectiveNotifyKinds;
        }

        Assert.Equal([IncidentKind.UpdateBlocked], Bind(new() { ["NotifyKinds:0"] = "UpdateBlocked" }));
        Assert.Equal(3, Bind(new()).Length); // 設定がなければ 3 区分
        Assert.Equal(3, new MailOptions().EffectiveNotifyKinds.Length);

        var json = HeartbeatSettings.ToJson(new MonitorOptions(), new MailOptions { NotifyKinds = [IncidentKind.UpdateBlocked] }, new AutoKillOptions());
        using var doc = JsonDocument.Parse(json);
        Assert.Single(doc.RootElement.GetProperty("mail").GetProperty("notifyKinds").EnumerateArray());
    }

    [Fact]
    public void Worker_scopes_only_pass_own_kind_incidents()
    {
        var all = new[]
        {
            new Incident { Id = 1, Kind = IncidentKind.LongRunning },
            new Incident { Id = 2, Kind = IncidentKind.Blocking },
            new Incident { Id = 3, Kind = IncidentKind.UpdateBlocked },
        };
        Assert.Equal([1L], IncidentScope.ForLongRunning(all).Select(i => i.Id));
        Assert.Equal([2L, 3L], IncidentScope.ForBlocking(all).Select(i => i.Id));
    }
}
