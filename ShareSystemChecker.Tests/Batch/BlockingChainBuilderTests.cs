using ShareSystemChecker.Batch.Detection;
using ShareSystemChecker.Batch.Incidents;
using Xunit;

namespace ShareSystemChecker.Tests.Batch;

public class BlockingChainBuilderTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 1, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int spid, string? mode = null, long wait = 0, string? sql = null) =>
        new(spid, "u" + spid, "h", "app", new DateTime(2026, 12, 11, 10, 0, spid % 60), null, mode, null, wait, sql, 5);

    private static BlockedProcessReport R(long loop, int blocked, int blocking, string? mode = null, long wait = 1000,
        string? blockedSql = null, string? blockingSql = null) =>
        new(T0.AddSeconds(blocked), 5, loop, P(blocked, mode, wait, blockedSql), P(blocking, null, 0, blockingSql), "<x/>");

    [Fact]
    public void Build_ddl_blocked_by_reader_and_readers_behind_ddl_is_one_chain()
    {
        var reports = new[]
        {
            R(1, 60, 54, "Sch-M", 9000, "DROP TABLE t", "SELECT heavy"),
            R(1, 61, 60, "Sch-S", 8000), R(1, 62, 60, "Sch-S", 7000), R(1, 63, 60, "Sch-S", 6000),
        };
        var chains = BlockingChainBuilder.Build(reports);
        var c = Assert.Single(chains);
        Assert.Equal(54, c.Head.Spid);
        Assert.Equal(4, c.BlockedCount);
        Assert.True(c.HasSchemaModWait);
        Assert.Equal(9000, c.MaxWaitMs);
        Assert.Equal(4, c.Reports.Count);
    }

    [Fact]
    public void Build_two_independent_heads_are_two_chains()
    {
        var reports = new[] { R(1, 60, 54), R(1, 70, 71), R(2, 80, 54) };
        var chains = BlockingChainBuilder.Build(reports);
        Assert.Equal(3, chains.Count); // 別 MonitorLoop は別グループ
        Assert.Equal(2, BlockingChainBuilder.Build(reports.Take(2).ToArray()).Count);
    }

    [Fact]
    public void Build_cycle_without_head_yields_no_chain()
    {
        Assert.Empty(BlockingChainBuilder.Build(new[] { R(1, 1, 2), R(1, 2, 1) }));
    }

    [Fact]
    public void FromChain_maps_fields_and_key()
    {
        var reports = new[]
        {
            R(1, 60, 54, "Sch-M", 9000, " DROP TABLE t ", " SELECT heavy "),
            R(1, 61, 60, "Sch-S", 8000, "SELECT x"),
        };
        var d = DetectionFactory.FromChain(BlockingChainBuilder.Build(reports).Single());
        Assert.Equal(IncidentKind.UpdateBlocked, d.Kind);
        Assert.Equal("B:54:2026-12-11T10:00:54.0000000", d.Key);
        Assert.Equal(9000, d.DurationMs);
        Assert.Equal(2, d.BlockedCount);
        Assert.Equal(54, d.Subject.Spid);
        Assert.Equal("SELECT heavy", d.Subject.SqlText);
        Assert.Equal("DROP TABLE t", d.BlockedSqlText);
        Assert.Equal(T0.AddSeconds(61), d.DetectedAtUtc);
    }

    [Fact]
    public void FromLongRunning_key_format()
    {
        var s = new SessionSnapshot(7, "u", "h", "app", new DateTime(2026, 1, 2, 3, 4, 5), null, "q");
        var d = DetectionFactory.FromLongRunning(s, 1000, T0);
        Assert.Equal("L:7:2026-01-02T03:04:05.0000000:", d.Key);
        Assert.Equal(IncidentKind.LongRunning, d.Kind);
    }

    [Fact]
    public void FromChain_null_LastBatchStarted_key_uses_stable_form()
    {
        var head = P(54) with { LastBatchStarted = null };
        var rep = new BlockedProcessReport(T0, 5, 1, P(60, "Sch-M", 1000), head, "<x/>");
        var d = DetectionFactory.FromChain(BlockingChainBuilder.Build(new[] { rep }).Single());
        Assert.Equal("B:54:-:u54:h", d.Key);
    }

    [Fact]
    public void FromChain_null_LastBatchStarted_key_is_stable_across_events()
    {
        var head = P(54) with { LastBatchStarted = null };
        DetectionKey(new BlockedProcessReport(T0, 5, 1, P(60, "Sch-M", 1000), head, "<x/>"));
        var k1 = DetectionKey(new BlockedProcessReport(T0, 5, 1, P(60, "Sch-M", 1000), head, "<x/>"));
        var k2 = DetectionKey(new BlockedProcessReport(T0.AddSeconds(10), 5, 2, P(60, "Sch-M", 11000), head, "<x/>"));
        Assert.Equal(k1, k2);
    }

    private static string DetectionKey(BlockedProcessReport r) =>
        DetectionFactory.FromChain(BlockingChainBuilder.Build(new[] { r }).Single()).Key;
}
