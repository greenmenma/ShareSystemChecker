using ShareSystemChecker.Web.Server.Sessions;
using Xunit;

namespace ShareSystemChecker.Tests.Web;

public class SessionGraphTests
{
    internal static SessionRow Row(int spid, int? blockingSpid = null, long? elapsedMs = null) =>
        new(spid, "login", "host", "app", new DateTime(2026, 12, 12, 9, 0, 0), "running", null, elapsedMs,
            null, null, blockingSpid, 0, "TargetDb", false, false, "SELECT 1");

    [Fact]
    public void Annotate_marks_head_blocker_and_counts()
    {
        // 54 が 60 を待たせ、60 が 61・62 を待たせる
        var rows = new[] { Row(54), Row(60, 54), Row(61, 60), Row(62, 60), Row(70) };

        var result = SessionGraph.Annotate(rows, 10).ToDictionary(r => r.Spid);

        Assert.True(result[54].IsHeadBlocker);
        Assert.Equal(3, result[54].BlockedCount);
        Assert.False(result[60].IsHeadBlocker);
        Assert.Equal(2, result[60].BlockedCount);
        Assert.False(result[61].IsHeadBlocker);
        Assert.Equal(0, result[61].BlockedCount);
        // 誰も待たせていないセッションは head blocker ではない
        Assert.False(result[70].IsHeadBlocker);
        Assert.Equal(0, result[70].BlockedCount);
    }

    [Fact]
    public void Annotate_handles_cycles()
    {
        // 循環（54→60→54）と自分自身を待つ並列クエリ（80→80）でも無限ループしない
        var rows = new[] { Row(54, 60), Row(60, 54), Row(61, 60), Row(80, 80) };

        var result = SessionGraph.Annotate(rows, 10).ToDictionary(r => r.Spid);

        Assert.Equal(2, result[54].BlockedCount); // 60・61（自分自身は数えない）
        Assert.Equal(2, result[60].BlockedCount); // 54・61
        Assert.False(result[54].IsHeadBlocker);   // 自分も待たされている
        Assert.False(result[60].IsHeadBlocker);
        Assert.Equal(0, result[80].BlockedCount);
        Assert.False(result[80].IsHeadBlocker);
    }

    [Fact]
    public void Annotate_marks_over_long_running()
    {
        var rows = new[] { Row(54, elapsedMs: 10 * 60_000), Row(55, elapsedMs: 10 * 60_000 - 1), Row(56) };

        var result = SessionGraph.Annotate(rows, 10).ToDictionary(r => r.Spid);

        Assert.True(result[54].OverLongRunning);
        Assert.False(result[55].OverLongRunning);
        Assert.False(result[56].OverLongRunning);
    }
}
